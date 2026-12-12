using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Hubs;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Route("api/rooms/{roomId}/copilot")]
public sealed partial class CopilotController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RoomSyncService _roomSync;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly IntelligenceGrpc.IntelligenceGrpcClient _intelligence;
    private readonly KnowledgeGrpc.KnowledgeGrpcClient _knowledge;
    private readonly IHubContext<RoomHub> _hubContext;
    private readonly RoomConnectionTracker _tracker;
    private readonly ILogger<CopilotController> _logger;

    public CopilotController(
        RoomSyncService roomSync,
        WorkspaceContextService workspaceContext,
        IntelligenceGrpc.IntelligenceGrpcClient intelligence,
        KnowledgeGrpc.KnowledgeGrpcClient knowledge,
        IHubContext<RoomHub> hubContext,
        RoomConnectionTracker tracker,
        ILogger<CopilotController> logger)
    {
        _roomSync = roomSync;
        _workspaceContext = workspaceContext;
        _intelligence = intelligence;
        _knowledge = knowledge;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public sealed record CopilotChatPostRequest(
        string ClientId,
        string ClientToken,
        string Prompt,
        string? CopilotMode,
        string? ThreadVisibility,
        string? Language,
        string? Selection,
        string? LatestOutput,
        string? BaseRevision,
        bool UseDocs = false);

    public sealed record CopilotAssistPostRequest(
        string ClientId,
        string ClientToken,
        string AssistKind,
        string? Language,
        string? Code,
        int CursorLine,
        int CursorColumn,
        string? Prompt,
        string? Stderr);

    public sealed record ApplyProposalRequest(
        string ClientId,
        string ClientToken,
        string? ProposalId,
        string? Summary,
        List<EditHunk>? Hunks);

    [HttpGet("messages")]
    public async Task<IActionResult> ListMessages(
        string roomId,
        [FromQuery] string clientId,
        [FromQuery] string clientToken,
        CancellationToken cancellationToken)
    {
        try
        {
            var (_, client) = await _roomSync.AuthenticateRoomMemberAsync(roomId, clientId, clientToken, cancellationToken);
            var reply = await _intelligence.ListThreadMessagesAsync(
                new ThreadQueryRequest
                {
                    RoomId = roomId,
                    ClientId = client.ClientId,
                    CallerRole = client.Role,
                },
                cancellationToken: cancellationToken);

            return Ok(new
            {
                messages = reply.Messages.Select(m => new
                {
                    messageId = m.MessageId,
                    threadId = m.ThreadId,
                    visibility = m.Visibility,
                    senderRole = m.SenderRole,
                    authorName = m.AuthorName,
                    copilotMode = m.CopilotMode,
                    content = m.Content,
                    proposal = TryParseJsonElement(m.ProposalJson),
                    modelUsed = m.ModelUsed,
                    promptVersion = m.PromptVersion,
                    createdAt = m.CreatedAtUtc,
                }),
            });
        }
        catch (RoomSyncException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpPost("chat")]
    [EnableRateLimiting(ExecuteController.ExecuteRateLimitPolicy)]
    public async Task<IActionResult> Chat(
        string roomId,
        [FromBody] CopilotChatPostRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Prompt))
        {
            return BadRequest(new { message = "A prompt is required." });
        }

        try
        {
            var (room, client) = await _roomSync.AuthenticateRoomMemberAsync(
                roomId,
                request.ClientId,
                request.ClientToken,
                cancellationToken);

            var modeStr = request.CopilotMode?.Trim().ToLowerInvariant() ?? "ask";
            var mode = modeStr switch
            {
                "edit" => CopilotMode.Edit,
                "agent" => CopilotMode.Agent,
                _ => CopilotMode.Ask,
            };

            _ = RoomPolicies.TryParseRoomRole(client.Role, out var role);
            _ = RoomPolicies.TryParseAiPolicy(room.AiPolicy, out var aiPolicy);
            if (!RoomPolicies.CanUseCopilotMode(role, aiPolicy, mode))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = $"Room AI policy '{room.AiPolicy}' does not allow '{modeStr}' for role '{client.Role}'.",
                });
            }

            var docsRequested = request.UseDocs || request.Prompt.Contains("@docs", StringComparison.OrdinalIgnoreCase);
            var docsContextJson = string.Empty;
            if (docsRequested)
            {
                var docsQuery = request.Prompt
                    .Replace("@docs", string.Empty, StringComparison.OrdinalIgnoreCase)
                    .Trim();
                if (string.IsNullOrWhiteSpace(docsQuery))
                {
                    docsQuery = request.Selection ?? request.Language ?? room.Language;
                }

                try
                {
                    var searchReply = await _knowledge.SearchAsync(
                        new KnowledgeSearchRequest
                        {
                            WorkspaceId = room.WorkspaceId?.ToString() ?? string.Empty,
                            RoomId = roomId,
                            CallerRole = client.Role,
                            Query = docsQuery,
                            TopK = 5,
                        },
                        deadline: DateTime.UtcNow.AddSeconds(5),
                        cancellationToken: cancellationToken);

                    if (searchReply.Hits.Count > 0)
                    {
                        var compactHits = searchReply.Hits.Select(h => new
                        {
                            chunkId = h.ChunkId,
                            documentId = h.DocumentId,
                            title = h.Title,
                            headingPath = h.HeadingPath,
                            sourceType = h.SourceType,
                            rrfScore = h.RrfScore,
                            content = h.Content,
                        });
                        docsContextJson = JsonSerializer.Serialize(compactHits, JsonOptions);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    LogIntelligenceFailure(_logger, ex, "KnowledgeSearch", roomId);
                }
            }

            using var streamCall = _intelligence.Chat(
                new CopilotChatRequest
                {
                    RoomId = roomId,
                    WorkspaceId = room.WorkspaceId?.ToString() ?? string.Empty,
                    ClientId = client.ClientId,
                    CallerRole = client.Role,
                    RoomMode = room.Mode,
                    AiPolicy = room.AiPolicy,
                    CopilotMode = modeStr,
                    ThreadVisibility = request.ThreadVisibility ?? "private",
                    AuthorName = client.Username,
                    Prompt = request.Prompt.Trim(),
                    Language = request.Language ?? room.Language,
                    Code = room.Code,
                    BaseRevision = request.BaseRevision ?? room.Revision,
                    Selection = request.Selection ?? string.Empty,
                    LatestOutput = request.LatestOutput ?? string.Empty,
                    DocsRequested = docsRequested,
                    DocsContext = docsContextJson,
                },
                cancellationToken: cancellationToken);

            var content = new StringBuilder();
            var proposalJson = string.Empty;
            var citationsJson = string.Empty;
            var modelUsed = string.Empty;

            await foreach (var chunk in streamCall.ResponseStream.ReadAllAsync(cancellationToken))
            {
                if (chunk.Kind == "token")
                {
                    content.Append(chunk.Content);
                }
                else if (chunk.Kind == "proposal" && !string.IsNullOrWhiteSpace(chunk.ProposalJson))
                {
                    proposalJson = chunk.ProposalJson;
                }
                else if (chunk.Kind == "citation" && !string.IsNullOrWhiteSpace(chunk.ProposalJson))
                {
                    citationsJson = chunk.ProposalJson;
                }
                else if (chunk.Kind == "done")
                {
                    modelUsed = chunk.Content;
                    if (!string.IsNullOrWhiteSpace(chunk.ProposalJson))
                    {
                        proposalJson = chunk.ProposalJson;
                    }
                }
            }

            var payload = new
            {
                roomId,
                visibility = string.Equals(request.ThreadVisibility, "shared", StringComparison.OrdinalIgnoreCase)
                    ? "shared"
                    : "private",
                copilotMode = modeStr,
                content = content.ToString(),
                proposal = TryParseJsonElement(proposalJson),
                citations = TryParseJsonElement(citationsJson),
                modelUsed,
            };

            if (payload.visibility == "shared")
            {
                await _hubContext.Clients.Group($"room:{roomId}")
                    .SendAsync("copilot-update", payload, cancellationToken);
            }

            return Ok(payload);
        }
        catch (RoomSyncException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpPost("assist")]
    [EnableRateLimiting(ExecuteController.ExecuteRateLimitPolicy)]
    public async Task<IActionResult> Assist(
        string roomId,
        [FromBody] CopilotAssistPostRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new { message = "Assist payload is required." });
        }

        try
        {
            var (room, client) = await _roomSync.AuthenticateRoomMemberAsync(
                roomId,
                request.ClientId,
                request.ClientToken,
                cancellationToken);

            var kind = request.AssistKind?.Trim().ToLowerInvariant() ?? "explain";
            var requiredMode = kind is "inline-edit" or "fix-chip" ? CopilotMode.Edit : CopilotMode.Ask;
            _ = RoomPolicies.TryParseRoomRole(client.Role, out var role);
            _ = RoomPolicies.TryParseAiPolicy(room.AiPolicy, out var aiPolicy);
            if (!RoomPolicies.CanUseCopilotMode(role, aiPolicy, requiredMode))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = $"Room AI policy '{room.AiPolicy}' blocks '{kind}' for your role.",
                });
            }

            var reply = await _intelligence.AssistAsync(
                new EditorAssistRequest
                {
                    RoomId = roomId,
                    WorkspaceId = room.WorkspaceId?.ToString() ?? string.Empty,
                    ClientId = client.ClientId,
                    CallerRole = client.Role,
                    AssistKind = kind,
                    Language = request.Language ?? room.Language,
                    Code = request.Code ?? room.Code,
                    CursorLine = request.CursorLine,
                    CursorColumn = request.CursorColumn,
                    Prompt = request.Prompt ?? string.Empty,
                    Stderr = request.Stderr ?? string.Empty,
                },
                cancellationToken: cancellationToken);

            return Ok(new
            {
                assistKind = reply.AssistKind,
                content = reply.Content,
                proposal = TryParseJsonElement(reply.ProposalJson),
                modelUsed = reply.ModelUsed,
                fromCache = reply.FromCache,
            });
        }
        catch (RoomSyncException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpPost("apply")]
    public async Task<IActionResult> ApplyProposal(
        string roomId,
        [FromBody] ApplyProposalRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ProposalId))
        {
            return BadRequest(new { message = "A server-issued proposalId is required." });
        }

        var proposalId = request.ProposalId.Trim();
        ProposalDetailsResponse storedProposal;
        try
        {
            storedProposal = await _intelligence.GetProposalAsync(
                new GetProposalRequest
                {
                    ProposalId = proposalId,
                    RoomId = roomId,
                },
                cancellationToken: cancellationToken);
        }
        catch (RpcException ex)
        {
            LogIntelligenceFailure(_logger, ex, "GetProposal", roomId);
            return MapRpcError(ex);
        }

        if (!storedProposal.Found)
        {
            return NotFound(new { message = "AI proposal was not found for this room." });
        }

        if (!string.Equals(storedProposal.Status, "pending", StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new { message = $"Proposal cannot be applied because its status is '{storedProposal.Status}'." });
        }

        List<EditHunk>? storedHunks;
        try
        {
            storedHunks = JsonSerializer.Deserialize<List<EditHunk>>(storedProposal.HunksJson, JsonOptions);
        }
        catch (JsonException)
        {
            storedHunks = null;
        }

        if (storedHunks is null || storedHunks.Count == 0)
        {
            return BadRequest(new { message = "Stored proposal contains no valid hunks." });
        }

        try
        {
            var correlationId = Activity.Current?.TraceId.ToString() ?? HttpContext.TraceIdentifier;

            var (state, anchoredLine) = await _roomSync.ApplyAiPatchAsync(
                roomId,
                request.ClientId,
                request.ClientToken,
                proposalId,
                storedHunks,
                request.Summary,
                correlationId,
                cancellationToken);

            await TryUpdateProposalStatusAsync(proposalId, roomId, "applied", request.ClientId, cancellationToken);
            await _workspaceContext.RecordAuditAsync(
                "ai.patch_applied",
                request.ClientId,
                roomId,
                workspaceId: null,
                correlationId,
                $"Applied server proposal {proposalId} at line {anchoredLine}",
                cancellationToken);

            await _hubContext.Clients.Group($"room:{roomId}")
                .SendAsync("code-change", new { code = state.Code, revision = state.Revision, origin = "+ai-apply" }, cancellationToken);

            foreach (var member in _tracker.GetRoomConnections(roomId))
            {
                try
                {
                    var memberState = await _roomSync.GetRoomStateForMemberAsync(
                        member.RoomId,
                        member.ClientId,
                        cancellationToken);
                    await _hubContext.Clients.Client(member.ConnectionId).SendAsync("session-state", memberState, cancellationToken);
                }
                catch (RoomSyncException)
                {
                }
            }

            return Ok(new
            {
                applied = true,
                anchoredLine,
                revision = state.Revision,
                code = state.Code,
            });
        }
        catch (RoomSyncException ex)
        {
            if (ex.StatusCode == StatusCodes.Status409Conflict)
            {
                await TryUpdateProposalStatusAsync(proposalId, roomId, "stale", request.ClientId, cancellationToken);
            }

            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }

    private async Task TryUpdateProposalStatusAsync(
        string proposalId,
        string roomId,
        string status,
        string actorId,
        CancellationToken cancellationToken)
    {
        try
        {
            await _intelligence.UpdateProposalStatusAsync(
                new UpdateProposalStatusRequest
                {
                    ProposalId = proposalId,
                    RoomId = roomId,
                    Status = status,
                    ActorId = actorId,
                },
                deadline: DateTime.UtcNow.AddSeconds(2),
                cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogIntelligenceFailure(_logger, ex, "UpdateProposalStatus", roomId);
        }
    }

    [LoggerMessage(
        EventId = 4201,
        Level = LogLevel.Warning,
        Message = "Intelligence gRPC operation {Operation} failed for room {RoomId}")]
    private static partial void LogIntelligenceFailure(ILogger logger, Exception exception, string operation, string roomId);

    private ObjectResult MapRpcError(RpcException ex) => ex.StatusCode switch
    {
        Grpc.Core.StatusCode.PermissionDenied => StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Status.Detail }),
        Grpc.Core.StatusCode.ResourceExhausted => StatusCode(StatusCodes.Status429TooManyRequests, new { message = ex.Status.Detail }),
        Grpc.Core.StatusCode.FailedPrecondition or Grpc.Core.StatusCode.InvalidArgument => BadRequest(new { message = ex.Status.Detail }),
        _ => StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "SyncDev Intelligence service is temporarily unavailable." }),
    };

    private static JsonElement? TryParseJsonElement(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
