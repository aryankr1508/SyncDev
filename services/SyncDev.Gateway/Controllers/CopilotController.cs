using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data.Entities;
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
    private readonly ExecutionGrpc.ExecutionGrpcClient _execution;
    private readonly IHubContext<RoomHub> _hubContext;
    private readonly RoomConnectionTracker _tracker;
    private readonly ILogger<CopilotController> _logger;
    private readonly TimeSpan _llmDeadline;

    public CopilotController(
        RoomSyncService roomSync,
        WorkspaceContextService workspaceContext,
        IntelligenceGrpc.IntelligenceGrpcClient intelligence,
        KnowledgeGrpc.KnowledgeGrpcClient knowledge,
        ExecutionGrpc.ExecutionGrpcClient execution,
        IHubContext<RoomHub> hubContext,
        RoomConnectionTracker tracker,
        ILogger<CopilotController> logger,
        IConfiguration configuration)
    {
        _roomSync = roomSync;
        _workspaceContext = workspaceContext;
        _intelligence = intelligence;
        _knowledge = knowledge;
        _execution = execution;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
        _llmDeadline = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("AI:ChatDeadlineSeconds", 120), 15, 600));
    }

    /// <summary>Absolute gRPC deadline for calls that wait on an LLM (the shared HttpClient policy no longer bounds them).</summary>
    private DateTime LlmDeadline() => DateTime.UtcNow.Add(_llmDeadline);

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

    private sealed record PreparedChat(CopilotChatRequest Grpc, string Visibility, string Mode);

    /// <summary>
    /// Shared by the JSON and streaming chat endpoints: authenticates the room member, enforces the room's AI policy,
    /// resolves optional knowledge context and builds the gRPC request. Returns the HTTP error to send when refused.
    /// </summary>
    private async Task<(PreparedChat? Prepared, IActionResult? Error)> PrepareChatAsync(
        string roomId,
        CopilotChatPostRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Prompt))
        {
            return (null, BadRequest(new { message = "A prompt is required." }));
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
                return (null, StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = $"Room AI policy '{room.AiPolicy}' does not allow '{modeStr}' for role '{client.Role}'.",
                }));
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

            var grpcRequest = new CopilotChatRequest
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
            };

            var visibility = string.Equals(request.ThreadVisibility, "shared", StringComparison.OrdinalIgnoreCase)
                ? "shared"
                : "private";
            return (new PreparedChat(grpcRequest, visibility, modeStr), null);
        }
        catch (RoomSyncException ex)
        {
            return (null, StatusCode(ex.StatusCode, new { message = ex.Message }));
        }
    }

    [HttpPost("chat")]
    [EnableRateLimiting(ExecuteController.ExecuteRateLimitPolicy)]
    public async Task<IActionResult> Chat(
        string roomId,
        [FromBody] CopilotChatPostRequest request,
        CancellationToken cancellationToken)
    {
        var (prepared, error) = await PrepareChatAsync(roomId, request, cancellationToken);
        if (prepared is null)
        {
            return error!;
        }

        try
        {
            using var streamCall = _intelligence.Chat(
                prepared.Grpc,
                deadline: LlmDeadline(),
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
                visibility = prepared.Visibility,
                copilotMode = prepared.Mode,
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
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    /// <summary>
    /// Streaming variant of <see cref="Chat"/> (Server-Sent Events). Refusals made before streaming starts use normal
    /// HTTP status codes; once the stream is open, problems are reported as an <c>error</c> event.
    /// Events: <c>token</c> {text}, <c>citation</c> {citations}, <c>proposal</c> {proposal}, <c>done</c> {payload}, <c>error</c> {message, correlationId}.
    /// </summary>
    [HttpPost("chat/stream")]
    [EnableRateLimiting(ExecuteController.ExecuteRateLimitPolicy)]
    public async Task ChatStream(
        string roomId,
        [FromBody] CopilotChatPostRequest request,
        CancellationToken cancellationToken)
    {
        var (prepared, error) = await PrepareChatAsync(roomId, request, cancellationToken);
        if (prepared is null)
        {
            await error!.ExecuteResultAsync(ControllerContext);
            return;
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers["X-Accel-Buffering"] = "no";
        // An explicit identity encoding stops proxies (Caddy `encode gzip zstd`) from compressing, and so buffering, the stream.
        Response.Headers.ContentEncoding = "identity";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        async Task SendAsync(string eventName, object data)
        {
            await Response.WriteAsync(
                $"event: {eventName}\ndata: {JsonSerializer.Serialize(data, JsonOptions)}\n\n",
                cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }

        try
        {
            using var streamCall = _intelligence.Chat(
                prepared.Grpc,
                deadline: LlmDeadline(),
                cancellationToken: cancellationToken);

            var content = new StringBuilder();
            var proposalJson = string.Empty;
            var citationsJson = string.Empty;
            var modelUsed = string.Empty;
            var failed = false;

            await foreach (var chunk in streamCall.ResponseStream.ReadAllAsync(cancellationToken))
            {
                switch (chunk.Kind)
                {
                    case "token":
                        content.Append(chunk.Content);
                        await SendAsync("token", new { text = chunk.Content });
                        break;
                    case "citation" when !string.IsNullOrWhiteSpace(chunk.ProposalJson):
                        citationsJson = chunk.ProposalJson;
                        await SendAsync("citation", new { citations = TryParseJsonElement(citationsJson) });
                        break;
                    case "proposal" when !string.IsNullOrWhiteSpace(chunk.ProposalJson):
                        proposalJson = chunk.ProposalJson;
                        await SendAsync("proposal", new { proposal = TryParseJsonElement(proposalJson) });
                        break;
                    case "error":
                        failed = true;
                        await SendAsync("error", new { message = chunk.Content, correlationId = HttpContext.TraceIdentifier });
                        break;
                    case "done":
                        modelUsed = chunk.Content;
                        if (!string.IsNullOrWhiteSpace(chunk.ProposalJson))
                        {
                            proposalJson = chunk.ProposalJson;
                        }

                        break;
                }
            }

            var payload = new
            {
                roomId,
                visibility = prepared.Visibility,
                copilotMode = prepared.Mode,
                content = content.ToString(),
                proposal = TryParseJsonElement(proposalJson),
                citations = TryParseJsonElement(citationsJson),
                modelUsed,
            };

            if (!failed)
            {
                if (payload.visibility == "shared")
                {
                    await _hubContext.Clients.Group($"room:{roomId}")
                        .SendAsync("copilot-update", payload, cancellationToken);
                }

                await SendAsync("done", payload);
            }
        }
        catch (RpcException ex)
        {
            LogIntelligenceFailure(_logger, ex, "ChatStream", roomId);
            if (!cancellationToken.IsCancellationRequested)
            {
                var detail = ex.StatusCode is Grpc.Core.StatusCode.FailedPrecondition or Grpc.Core.StatusCode.InvalidArgument
                    or Grpc.Core.StatusCode.ResourceExhausted or Grpc.Core.StatusCode.PermissionDenied
                    ? ex.Status.Detail
                    : ex.StatusCode == Grpc.Core.StatusCode.DeadlineExceeded
                        ? "The AI model took too long to answer. Please try again."
                        : "SyncDev Intelligence service is temporarily unavailable.";
                await SendAsync("error", new { message = detail, correlationId = HttpContext.TraceIdentifier });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The browser closed the stream (Stop button / navigation). Nothing to report; the gRPC call is cancelled
            // through the same token and the Intelligence service keeps whatever was already generated.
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
                deadline: LlmDeadline(),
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

        // Accept both human-reviewed (pending) and agent-verified (verified) proposals
        var allowedStatuses = new[] { "pending", "verified" };
        if (!allowedStatuses.Contains(storedProposal.Status, StringComparer.OrdinalIgnoreCase))
        {
            return Conflict(new { message = $"Proposal cannot be applied because its status is '{storedProposal.Status}'. Only pending or verified proposals can be applied." });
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

        // For verified proposals, require a non-empty code_sha256
        if (string.Equals(storedProposal.Status, "verified", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(storedProposal.CodeSha256))
        {
            return BadRequest(new { message = "Verified proposal missing code_sha256; cannot apply." });
        }

        // For verified proposals, pass the stored code_sha256 to ApplyAiPatchAsync for validation
        string? expectedCodeSha256 = null;
        if (string.Equals(storedProposal.Status, "verified", StringComparison.OrdinalIgnoreCase))
        {
            expectedCodeSha256 = storedProposal.CodeSha256;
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
                cancellationToken,
                expectedCodeSha256);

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

    [HttpPost("verify")]
    public async Task<IActionResult> VerifyProposal(
        string roomId,
        [FromBody] VerifyProposalRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ProposalId))
        {
            return BadRequest(new { message = "A server-issued proposalId is required." });
        }

        try
        {
            var (room, client) = await _roomSync.AuthenticateRoomMemberAsync(
                roomId,
                request.ClientId,
                request.ClientToken,
                cancellationToken);

            if (!RoomSyncService.CanClientEdit(client.Role, room.EditPolicy))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Your role cannot trigger verification in this room." });
            }

            var proposalId = request.ProposalId.Trim();
            var storedProposal = await GetProposalOrThrow(proposalId, roomId, cancellationToken);

            if (!string.Equals(storedProposal.Status, "pending_verification", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(new { message = $"Proposal is not pending verification (status: {storedProposal.Status})." });
            }

            var baseCode = await GetCodeAtRevisionAsync(roomId, storedProposal.BaseRevision, cancellationToken);
            if (string.IsNullOrEmpty(baseCode)
                && string.Equals(room.Revision, storedProposal.BaseRevision, StringComparison.Ordinal)
                && !string.IsNullOrEmpty(room.Code))
            {
                baseCode = room.Code;
            }

            if (string.IsNullOrEmpty(baseCode))
            {
                return NotFound(new { message = "Base revision not found for proposal." });
            }

            var storedHunks = DeserializeHunks(storedProposal.HunksJson);
            if (storedHunks is null || storedHunks.Count == 0)
            {
                return BadRequest(new { message = "Stored proposal contains no valid hunks." });
            }

            var applyResult = SnippetAnchor.TryApplyHunks(baseCode, storedHunks);
            if (!applyResult.Applied)
            {
                await MarkProposalStaleAsync(proposalId, roomId, cancellationToken);
                return Conflict(new { message = "Proposal is stale and could not be anchored to base revision." });
            }

            var patchedCode = applyResult.UpdatedCode;
            var codeSha256 = ComputeSha256(patchedCode);

            var allTests = await _roomSync.GetAllTestsForVerificationAsync(roomId, cancellationToken);
            if (allTests.Count == 0)
            {
                await CompleteVerificationAsync(proposalId, roomId, false, string.Empty, codeSha256, "unverified – no test cases", cancellationToken);
                return Ok(new { verified = false, reason = "no test cases", codeSha256 });
            }

            var evalResponse = await RunEvaluationAsync(roomId, storedProposal, patchedCode, allTests, cancellationToken);
            if (evalResponse is null)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Execution service is temporarily unavailable." });
            }

            var passed = evalResponse.Verified && evalResponse.PassedCount == evalResponse.TotalCount;
            var summary = passed
                ? $"Verified: {evalResponse.PassedCount}/{evalResponse.TotalCount} tests passed"
                : $"Failed: {evalResponse.PassedCount}/{evalResponse.TotalCount} tests passed";

            await CompleteVerificationAsync(proposalId, roomId, passed, evalResponse.EvaluationId, codeSha256, summary, cancellationToken);

            return Ok(new
            {
                verified = passed,
                evaluationId = evalResponse.EvaluationId,
                codeSha256,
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

    public sealed record VerifyProposalRequest(
        string ClientId,
        string ClientToken,
        string ProposalId);

    private async Task<ProposalDetailsResponse> GetProposalOrThrow(string proposalId, string roomId, CancellationToken ct)
    {
        var proposal = await _intelligence.GetProposalAsync(new GetProposalRequest { ProposalId = proposalId, RoomId = roomId }, cancellationToken: ct);
        if (!proposal.Found) throw new RoomSyncException(StatusCodes.Status404NotFound, "AI proposal was not found for this room.");
        return proposal;
    }

    private async Task<string?> GetCodeAtRevisionAsync(string roomId, string revision, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(revision)) return null;
        return await _roomSync.GetCodeAtRevisionAsync(roomId, revision, cancellationToken);
    }

    private static List<EditHunk>? DeserializeHunks(string json)
    {
        try { return JsonSerializer.Deserialize<List<EditHunk>>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    private static string ComputeSha256(string input)
    {
        var bytes = Encoding.UTF8.GetBytes(input);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task MarkProposalStaleAsync(string proposalId, string roomId, CancellationToken ct)
    {
        await _intelligence.UpdateProposalStatusAsync(new UpdateProposalStatusRequest { ProposalId = proposalId, RoomId = roomId, Status = "stale", ActorId = "system" }, cancellationToken: ct);
    }

    private async Task<EvaluateCodeResponse?> RunEvaluationAsync(string roomId, ProposalDetailsResponse proposal, string source, List<RoomTestEntity> tests, CancellationToken ct)
    {
        var evalRequest = new EvaluateCodeRequest
        {
            RoomId = roomId,
            Revision = proposal.BaseRevision,
            Language = proposal.Language,
            Source = source,
            TimeoutMs = 30000,
        };
        evalRequest.TestCases.AddRange(tests.Select(t => new EvaluationTestCase
        {
            TestId = t.TestId,
            Label = t.Label,
            Stdin = t.Stdin,
            ExpectedOutput = t.ExpectedOutput,
            IsHidden = t.IsHidden,
        }));

        try { return await _execution.EvaluateAsync(evalRequest, cancellationToken: ct); }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.DeadlineExceeded) { return null; }
        catch (RpcException) { return null; }
    }

    private async Task CompleteVerificationAsync(string proposalId, string roomId, bool passed, string evaluationId, string codeSha256, string summary, CancellationToken ct)
    {
        await _intelligence.CompleteVerificationAsync(new CompleteVerificationRequest
        {
            ProposalId = proposalId,
            RoomId = roomId,
            Passed = passed,
            EvaluationId = evaluationId,
            CodeSha256 = codeSha256,
            VerificationSummary = summary,
        }, cancellationToken: ct);
    }

    public sealed record StartAgentRunPostRequest(
        string ClientId,
        string ClientToken,
        string Workflow,
        string? Prompt = null,
        string? Language = null,
        string? Stderr = null);

    public sealed record CancelAgentRunPostRequest(
        string ClientId,
        string ClientToken);

    [HttpPost("runs")]
    [EnableRateLimiting("copilot-run")]
    public async Task<IActionResult> StartAgentRun(
        string roomId,
        [FromBody] StartAgentRunPostRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Workflow))
        {
            return BadRequest(new { message = "Workflow name is required." });
        }

        try
        {
            var (room, client) = await _roomSync.AuthenticateRoomMemberAsync(
                roomId,
                request.ClientId,
                request.ClientToken,
                cancellationToken);

            _ = RoomPolicies.TryParseRoomRole(client.Role, out var role);
            _ = RoomPolicies.TryParseAiPolicy(room.AiPolicy, out var aiPolicy);
            var workflow = request.Workflow.Trim().ToLowerInvariant();

            // Define allowlist of valid workflows
            var validWorkflows = new[]
            {
                "copilot-agent",
                "fix-verify",
                "evidence-panel",
                "interviewer-copilot",
                "replay-chapters",
                "tutor",
                "incident-writer",
            };

            if (!validWorkflows.Contains(workflow))
            {
                return BadRequest(new { message = $"Invalid workflow: {workflow}. Valid: {string.Join(", ", validWorkflows)}" });
            }

            // Workflow authorization
            if (workflow is "evidence-panel" or "interviewer-copilot")
            {
                if (role != RoomRole.Host)
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = $"Workflow '{workflow}' is restricted to room hosts." });
                }
            }
            else if (workflow is "copilot-agent" or "fix-verify")
            {
                if (!RoomPolicies.CanUseCopilotMode(role, aiPolicy, CopilotMode.Agent)
                    || !RoomSyncService.CanClientEdit(client.Role, room.EditPolicy))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new
                    {
                        message = $"Room AI/edit policy blocks workflow '{workflow}' for role '{client.Role}'.",
                    });
                }
            }
            else
            {
                // For all other workflows (replay-chapters, tutor, incident-writer, etc.):
                // - Observers and AiPolicy.Off are always blocked
                // - Non-hosts are blocked unless AiPolicy allows full copilot (Copilot or Agent)
                if (role == RoomRole.Observer || aiPolicy == AiPolicy.Off)
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = $"Workflow '{workflow}' is not permitted in this room." });
                }
                if (role != RoomRole.Host && !RoomPolicies.CanUseCopilotMode(role, aiPolicy, CopilotMode.Edit))
                {
                    // HintsOnly only allows Ask mode; Edit/Agent modes require Copilot or Agent policy
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = $"Room AI policy '{room.AiPolicy}' does not allow workflow '{workflow}' for role '{client.Role}'." });
                }
            }

            var state = await _roomSync.GetRoomStateForMemberAsync(roomId, client.ClientId, cancellationToken);
            var recentEvents = state.Events
                .TakeLast(15)
                .Select(e => new
                {
                    revision = e.Revision,
                    eventType = e.Type,
                    actorName = e.ActorName,
                    createdAt = e.CreatedAt,
                })
                .ToList();
            var eventsSummary = string.Join(
                "\n",
                recentEvents.Select(e => $"- [{e.createdAt}] {e.eventType} by {e.actorName} (rev {e.revision})"));

            // Count only visible (non-hidden) tests for verification summary
            var visibleTestCount = state.Tests.Count(t => !t.Hidden);
            var verificationSummary = visibleTestCount > 0
                ? $"{visibleTestCount} room test case(s) configured"
                : "No room tests";

            var inputJson = JsonSerializer.Serialize(new
            {
                prompt = request.Prompt?.Trim() ?? string.Empty,
                language = request.Language ?? room.Language,
                code = room.Code,
                revision = room.Revision,
                stderr = request.Stderr ?? string.Empty,
                eventsSummary,
                events = recentEvents,
                verificationSummary,
            }, JsonOptions);

            var reply = await _intelligence.StartRunAsync(
                new StartAiRunRequest
                {
                    RoomId = roomId,
                    WorkspaceId = room.WorkspaceId?.ToString() ?? "anonymous",
                    Workflow = workflow,
                    CallerClientId = client.ClientId,
                    CallerRole = client.Role,
                    Revision = room.Revision,
                    InputJson = inputJson,
                },
                cancellationToken: cancellationToken);

            await _workspaceContext.RecordAuditAsync(
                "copilot.run_started",
                client.ClientId,
                roomId,
                room.WorkspaceId,
                HttpContext.TraceIdentifier,
                $"workflow={workflow} runId={reply.AiRunId}",
                cancellationToken);

            return Accepted(new
            {
                aiRunId = reply.AiRunId,
                status = reply.Status,
                workflow,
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

    [HttpGet("runs/{runId}")]
    public async Task<IActionResult> GetAgentRun(
        string roomId,
        string runId,
        [FromQuery] string clientId,
        [FromQuery] string clientToken,
        CancellationToken cancellationToken)
    {
        try
        {
            var (_, client) = await _roomSync.AuthenticateRoomMemberAsync(roomId, clientId, clientToken, cancellationToken);
            var reply = await _intelligence.GetRunAsync(
                new GetAiRunRequest { AiRunId = runId, RoomId = roomId },
                cancellationToken: cancellationToken);

            if (!reply.Found)
            {
                return NotFound(new { message = "AI run not found." });
            }

            if ((reply.Workflow is "evidence-panel" or "interviewer-copilot")
                && !string.Equals(client.Role, "host", StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Host-only AI run results cannot be viewed by participants." });
            }

            return Ok(new
            {
                aiRunId = reply.AiRunId,
                workflow = reply.Workflow,
                status = reply.Status,
                modelUsed = reply.ModelUsed,
                properties = TryParseJsonElement(reply.PropertiesJson),
                steps = reply.Steps.Select(s => new
                {
                    stepId = s.StepId,
                    stepOrder = s.StepOrder,
                    kind = s.Kind,
                    summary = s.Summary,
                    payload = TryParseJsonElement(s.PayloadJson),
                    createdAtUtc = s.CreatedAtUtc,
                }),
                proposalId = reply.ProposalId,
                proposalStatus = reply.ProposalStatus,
                proposalVerified = reply.ProposalVerified,
                verificationSummary = reply.VerificationSummary,
                codeSha256 = reply.CodeSha256,
                proposal = TryParseJsonElement(reply.ProposalJson),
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

    [HttpPost("runs/{runId}/cancel")]
    public async Task<IActionResult> CancelAgentRun(
        string roomId,
        string runId,
        [FromBody] CancelAgentRunPostRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new { message = "Credentials are required." });
        }

        try
        {
            var (_, client) = await _roomSync.AuthenticateRoomMemberAsync(
                roomId,
                request.ClientId,
                request.ClientToken,
                cancellationToken);

            var reply = await _intelligence.CancelRunAsync(
                new CancelAiRunRequest
                {
                    AiRunId = runId,
                    RoomId = roomId,
                    CallerClientId = client.ClientId,
                    CallerRole = client.Role,
                },
                cancellationToken: cancellationToken);

            return reply.Ok
                ? Ok(new { ok = true, message = reply.Message })
                : BadRequest(new { ok = false, message = reply.Message });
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
        Grpc.Core.StatusCode.DeadlineExceeded => StatusCode(StatusCodes.Status504GatewayTimeout, new
        {
            message = "The AI model took too long to answer. Please try again.",
            correlationId = HttpContext.TraceIdentifier,
        }),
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
