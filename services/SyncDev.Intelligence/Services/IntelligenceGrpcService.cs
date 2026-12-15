using System.Security.Cryptography;
using System.Text.Json;
using Grpc.Core;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;
using SyncDev.Intelligence.Security;
using SyncDev.ServiceDefaults;

namespace SyncDev.Intelligence.Services;

public sealed partial class IntelligenceGrpcService : IntelligenceGrpc.IntelligenceGrpcBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly IProviderAdapter _adapter;
    private readonly ApiKeyProtector _protector;
    private readonly SsrfUrlGuard _ssrfGuard;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<IntelligenceGrpcService> _logger;
    private readonly PatTokenService? _pats;
    private readonly McpClientService? _mcpClient;

    public IntelligenceGrpcService(
        IntelligenceDbContext db,
        ModelRouterService router,
        IProviderAdapter adapter,
        ApiKeyProtector protector,
        SsrfUrlGuard ssrfGuard,
        TimeProvider timeProvider,
        ILogger<IntelligenceGrpcService> logger,
        PatTokenService? pats = null,
        McpClientService? mcpClient = null)
    {
        _db = db;
        _router = router;
        _adapter = adapter;
        _protector = protector;
        _ssrfGuard = ssrfGuard;
        _timeProvider = timeProvider;
        _logger = logger;
        _pats = pats;
        _mcpClient = mcpClient;
    }

    private static bool TryValidateGatewayServiceToken(HttpContext? httpContext, ILogger logger, out string? error)
    {
        error = null;
        var authHeader = httpContext?.Request.Headers.Authorization.ToString();
        var bearer = authHeader?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true
            ? authHeader["Bearer ".Length..].Trim()
            : null;

        if (string.IsNullOrWhiteSpace(bearer))
        {
            error = "Missing service token.";
            return false;
        }

        var tokens = httpContext?.RequestServices.GetRequiredService<SyncDev.ServiceDefaults.ServiceTokenService>();
        if (tokens is null || !tokens.TryValidateToken(bearer, "syncdev-intelligence", out error))
        {
            error ??= "Invalid service token.";
            return false;
        }

        // Check subject claim is "gateway"
        var parts = bearer.Split('.');
        if (parts.Length != 3)
        {
            error = "Malformed service token.";
            return false;
        }
        try
        {
            var payloadBytes = Microsoft.AspNetCore.WebUtilities.Base64UrlTextEncoder.Decode(parts[1]);
            using var doc = JsonDocument.Parse(payloadBytes);
            var sub = doc.RootElement.TryGetProperty("sub", out var s) ? s.GetString() : null;
            if (!string.Equals(sub, "gateway", StringComparison.Ordinal))
            {
                error = "Service token subject must be 'gateway'.";
                return false;
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            error = "Unreadable token payload.";
            return false;
        }

        return true;
    }

    private static string ComputeIdempotencyKey(string roomId, string workflow, string revision, string callerClientId, string inputJson)
    {
        var raw = $"{roomId}|{workflow}|{revision}|{callerClientId}|{inputJson}";
        var bytes = System.Text.Encoding.UTF8.GetBytes(raw);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public override async Task Chat(
        CopilotChatRequest request,
        IServerStreamWriter<CopilotChatChunk> responseStream,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!RoomPolicies.TryParseRoomRole(request.CallerRole, out var role))
        {
            role = RoomRole.Participant;
        }

        if (!RoomPolicies.TryParseAiPolicy(request.AiPolicy, out var aiPolicy))
        {
            aiPolicy = AiPolicy.HintsOnly;
        }

        var copilotMode = ParseCopilotMode(request.CopilotMode);
        if (!RoomPolicies.CanUseCopilotMode(role, aiPolicy, copilotMode))
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                $"Room AI policy '{aiPolicy.ToProtocolString()}' does not allow '{request.CopilotMode}' for role '{role.ToProtocolString()}'."));
        }

        var visibility = string.Equals(request.ThreadVisibility, "shared", StringComparison.OrdinalIgnoreCase)
            ? "shared"
            : "private";
        var threadId = !string.IsNullOrWhiteSpace(request.ThreadId)
            ? request.ThreadId.Trim()
            : visibility == "shared"
                ? $"shared:{request.RoomId}"
                : $"priv:{request.RoomId}:{request.ClientId}";

        var now = _timeProvider.GetUtcNow();
        var thread = await _db.CopilotThreads.FirstOrDefaultAsync(t => t.ThreadId == threadId, ct);
        if (thread is null)
        {
            thread = new CopilotThreadEntity
            {
                ThreadId = threadId,
                RoomId = request.RoomId,
                Visibility = visibility,
                OwnerClientId = request.ClientId,
                CreatedAt = now,
            };
            _db.CopilotThreads.Add(thread);
            await _db.SaveChangesAsync(ct);
        }

        _db.CopilotMessages.Add(new CopilotMessageEntity
        {
            MessageId = $"msg-{Guid.NewGuid():N}",
            ThreadId = threadId,
            RoomId = request.RoomId,
            SenderRole = "user",
            AuthorName = string.IsNullOrWhiteSpace(request.AuthorName) ? role.ToProtocolString() : request.AuthorName,
            CopilotMode = request.CopilotMode,
            Content = request.Prompt,
            CreatedAt = now,
        });
        await _db.SaveChangesAsync(ct);

        var parsedDocs = ParseDocsContext(request.DocsContext);
        if (request.DocsRequested && parsedDocs.Count == 0)
        {
            const string notFoundMessage = "Not found in knowledge base — no matching authorized documentation was found for that query.";
            _db.CopilotMessages.Add(new CopilotMessageEntity
            {
                MessageId = $"msg-{Guid.NewGuid():N}",
                ThreadId = threadId,
                RoomId = request.RoomId,
                SenderRole = "assistant",
                AuthorName = "SyncDev Copilot",
                CopilotMode = request.CopilotMode,
                Content = notFoundMessage,
                ProposalJson = string.Empty,
                ModelUsed = "knowledge/grounded-check",
                PromptVersion = "rag-not-found.v1",
                CreatedAt = _timeProvider.GetUtcNow(),
            });
            await _db.SaveChangesAsync(ct);

            await responseStream.WriteAsync(new CopilotChatChunk
            {
                ChunkId = $"chk-{Guid.NewGuid():N}",
                Kind = "token",
                Content = notFoundMessage,
                IsFinal = false,
            }, ct);

            await responseStream.WriteAsync(new CopilotChatChunk
            {
                ChunkId = $"chk-{Guid.NewGuid():N}",
                Kind = "done",
                Content = "knowledge/grounded-check",
                IsFinal = true,
            }, ct);
            return;
        }

        var promptName = (role != RoomRole.Host && aiPolicy == AiPolicy.HintsOnly)
            ? "copilot-hints-only.v1"
            : copilotMode == CopilotMode.Edit
                ? "copilot-edit.v1"
                : "copilot-ask.v1";
        var promptDef = PromptCatalog.Load(promptName);
        var docsBlock = parsedDocs.Count > 0
            ? string.Join("\n\n", parsedDocs.Select((d, idx) =>
                $"[{idx + 1}] Title: {d.Title} | Section: {(string.IsNullOrEmpty(d.HeadingPath) ? "General" : d.HeadingPath)} | Source: {d.SourceType}\n{d.Content}"))
            : null;

        var userPrompt = PromptCatalog.BuildUserPrompt(
            request.Prompt,
            request.Language,
            request.Code,
            request.Selection,
            request.LatestOutput,
            docsBlock);

        // Edit mode returns structured JSON that is only meaningful once complete, so it stays request/response.
        // Every other mode streams tokens to the caller as the model produces them.
        if (copilotMode != CopilotMode.Edit)
        {
            await StreamAnswerAsync(request, responseStream, threadId, role, promptDef, userPrompt, parsedDocs, ct);
            return;
        }

        ModelCompletionResult completion;
        try
        {
            var taskRoute = copilotMode == CopilotMode.Edit ? "edit" : "chat";
            (completion, _) = await _router.RouteAndCompleteAsync(
                request.WorkspaceId,
                request.RoomId,
                taskRoute,
                $"copilot-{request.CopilotMode}",
                role.ToProtocolString(),
                promptDef.Version,
                promptDef.SystemPrompt,
                userPrompt,
                ct);
        }
        catch (BudgetExceededException ex)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, ex.Message));
        }

        var proposalJson = string.Empty;
        var displayContent = completion.Content;

        if (parsedDocs.Count > 0)
        {
            var citationSummary = parsedDocs
                .Select(d => new
                {
                    d.ChunkId,
                    d.DocumentId,
                    d.Title,
                    d.HeadingPath,
                    d.SourceType,
                    d.RrfScore,
                })
                .ToList();

            await responseStream.WriteAsync(new CopilotChatChunk
            {
                ChunkId = $"chk-{Guid.NewGuid():N}",
                Kind = "citation",
                Content = $"Cited {citationSummary.Count} knowledge source(s)",
                ProposalJson = JsonSerializer.Serialize(citationSummary, JsonOptions),
                IsFinal = false,
            }, ct);

            if (copilotMode != CopilotMode.Edit)
            {
                var sourceLabels = parsedDocs
                    .Select(d => string.IsNullOrEmpty(d.HeadingPath) ? d.Title : $"{d.Title} ({d.HeadingPath})")
                    .Distinct(StringComparer.Ordinal);
                displayContent = $"{displayContent.TrimEnd()}\n\nSources: {string.Join(" · ", sourceLabels)}";
            }
        }

        if (copilotMode == CopilotMode.Edit)
        {
            var proposalId = $"prop-{Guid.NewGuid():N}";
            var parsed = TryNormalizeProposal(
                proposalId,
                request.BaseRevision,
                request.Language,
                request.Code,
                completion.Content);
            if (parsed is not null)
            {
                displayContent = parsed.Plan;
                proposalJson = JsonSerializer.Serialize(parsed, JsonOptions);

                _db.AiProposals.Add(new AiProposalEntity
                {
                    ProposalId = proposalId,
                    RoomId = request.RoomId,
                    ThreadId = threadId,
                    BaseRevision = request.BaseRevision,
                    Language = request.Language,
                    HunksJson = JsonSerializer.Serialize(parsed.Hunks, JsonOptions),
                    Status = "pending",
                    CreatedAt = _timeProvider.GetUtcNow(),
                });

                await responseStream.WriteAsync(new CopilotChatChunk
                {
                    ChunkId = $"chk-{Guid.NewGuid():N}",
                    Kind = "proposal",
                    Content = parsed.Plan,
                    ProposalJson = proposalJson,
                    IsFinal = false,
                }, ct);
            }
        }

        _db.CopilotMessages.Add(new CopilotMessageEntity
        {
            MessageId = $"msg-{Guid.NewGuid():N}",
            ThreadId = threadId,
            RoomId = request.RoomId,
            SenderRole = "assistant",
            AuthorName = "SyncDev Copilot",
            CopilotMode = request.CopilotMode,
            Content = displayContent,
            ProposalJson = proposalJson,
            ModelUsed = $"{completion.ProviderType}/{completion.ModelUsed}",
            PromptVersion = promptDef.Version,
            CreatedAt = _timeProvider.GetUtcNow(),
        });
        await _db.SaveChangesAsync(ct);

        await responseStream.WriteAsync(new CopilotChatChunk
        {
            ChunkId = $"chk-{Guid.NewGuid():N}",
            Kind = "token",
            Content = displayContent,
            IsFinal = false,
        }, ct);

        await responseStream.WriteAsync(new CopilotChatChunk
        {
            ChunkId = $"chk-{Guid.NewGuid():N}",
            Kind = "done",
            Content = $"{completion.ProviderType}/{completion.ModelUsed}",
            ProposalJson = proposalJson,
            IsFinal = true,
        }, ct);
    }

    private async Task StreamAnswerAsync(
        CopilotChatRequest request,
        IServerStreamWriter<CopilotChatChunk> responseStream,
        string threadId,
        RoomRole role,
        LoadedPrompt promptDef,
        string userPrompt,
        List<ParsedDocChunk> parsedDocs,
        CancellationToken ct)
    {
        Task WriteChunkAsync(string kind, string content, string proposalJson, bool isFinal, CancellationToken token) =>
            responseStream.WriteAsync(
                new CopilotChatChunk
                {
                    ChunkId = $"chk-{Guid.NewGuid():N}",
                    Kind = kind,
                    Content = content,
                    ProposalJson = proposalJson,
                    IsFinal = isFinal,
                },
                token);

        if (parsedDocs.Count > 0)
        {
            var citationSummary = parsedDocs
                .Select(d => new { d.ChunkId, d.DocumentId, d.Title, d.HeadingPath, d.SourceType, d.RrfScore })
                .ToList();
            await WriteChunkAsync(
                "citation",
                $"Cited {citationSummary.Count} knowledge source(s)",
                JsonSerializer.Serialize(citationSummary, JsonOptions),
                false,
                ct);
        }

        var streamed = new System.Text.StringBuilder();
        ModelCompletionResult completion;
        try
        {
            (completion, _) = await _router.RouteAndStreamAsync(
                request.WorkspaceId,
                request.RoomId,
                "chat",
                $"copilot-{request.CopilotMode}",
                role.ToProtocolString(),
                promptDef.Version,
                promptDef.SystemPrompt,
                userPrompt,
                async (delta, token) =>
                {
                    streamed.Append(delta);
                    await WriteChunkAsync("token", delta, string.Empty, false, token);
                },
                ct);
        }
        catch (BudgetExceededException ex)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, ex.Message));
        }
        catch (InvalidOperationException ex) when (streamed.Length == 0)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, ex.Message));
        }
        catch (Exception ex) when (streamed.Length > 0)
        {
            // The user already saw part of the answer. Keep it in the thread so a reload shows what they saw, and
            // (unless they pressed Stop) tell the client why it ended early.
            LogStreamInterrupted(_logger, ex, request.RoomId);
            await SaveAssistantMessageAsync(
                threadId, request, streamed.ToString(), "partial", promptDef.Version, CancellationToken.None);
            if (!ct.IsCancellationRequested)
            {
                await WriteChunkAsync(
                    "error",
                    $"The AI response was interrupted ({ModelRouterService.ClassifyFailure(ex)}).",
                    string.Empty,
                    true,
                    ct);
            }

            return;
        }

        var displayContent = completion.Content;
        if (parsedDocs.Count > 0)
        {
            var sourceLabels = parsedDocs
                .Select(d => string.IsNullOrEmpty(d.HeadingPath) ? d.Title : $"{d.Title} ({d.HeadingPath})")
                .Distinct(StringComparer.Ordinal);
            var suffix = $"\n\nSources: {string.Join(" · ", sourceLabels)}";
            displayContent = $"{displayContent.TrimEnd()}{suffix}";
            await WriteChunkAsync("token", suffix, string.Empty, false, ct);
        }

        await SaveAssistantMessageAsync(
            threadId,
            request,
            displayContent,
            $"{completion.ProviderType}/{completion.ModelUsed}",
            promptDef.Version,
            ct);

        await WriteChunkAsync("done", $"{completion.ProviderType}/{completion.ModelUsed}", string.Empty, true, ct);
    }

    private async Task SaveAssistantMessageAsync(
        string threadId,
        CopilotChatRequest request,
        string content,
        string modelUsed,
        string promptVersion,
        CancellationToken ct)
    {
        _db.CopilotMessages.Add(new CopilotMessageEntity
        {
            MessageId = $"msg-{Guid.NewGuid():N}",
            ThreadId = threadId,
            RoomId = request.RoomId,
            SenderRole = "assistant",
            AuthorName = "SyncDev Copilot",
            CopilotMode = request.CopilotMode,
            Content = content,
            ProposalJson = string.Empty,
            ModelUsed = modelUsed,
            PromptVersion = promptVersion,
            CreatedAt = _timeProvider.GetUtcNow(),
        });
        await _db.SaveChangesAsync(ct);
    }

    [LoggerMessage(
        EventId = 5120,
        Level = LogLevel.Warning,
        Message = "Streamed Copilot answer for room {RoomId} ended early.")]
    private static partial void LogStreamInterrupted(ILogger logger, Exception exception, string roomId);

    public override async Task<EditorAssistResponse> Assist(EditorAssistRequest request, ServerCallContext context)
    {
        var kind = request.AssistKind?.Trim().ToLowerInvariant() ?? "explain";
        var taskRoute = kind switch
        {
            "completion" => "completion",
            "inline-edit" or "fix-chip" => "edit",
            _ => "chat",
        };
        var promptDef = PromptCatalog.Load(kind switch
        {
            "completion" => "assist-completion.v1",
            "inline-edit" or "fix-chip" => "copilot-edit.v1",
            _ => "copilot-ask.v1",
        });

        var effectivePrompt = kind == "fix-chip"
            ? $"Fix the error shown in stderr. {request.Prompt}"
            : string.IsNullOrWhiteSpace(request.Prompt)
                ? $"Provide {kind} assistance near line {request.CursorLine}."
                : request.Prompt;

        var userPrompt = PromptCatalog.BuildUserPrompt(
            effectivePrompt,
            request.Language,
            request.Code,
            string.Empty,
            request.Stderr);

        try
        {
            var (completion, _) = await _router.RouteAndCompleteAsync(
                request.WorkspaceId,
                request.RoomId,
                taskRoute,
                $"assist-{kind}",
                request.CallerRole,
                promptDef.Version,
                promptDef.SystemPrompt,
                userPrompt,
                context.CancellationToken);

            var proposalJson = string.Empty;
            var content = completion.Content;
            if (kind is "inline-edit" or "fix-chip")
            {
                var proposalId = $"prop-{Guid.NewGuid():N}";
                var proposal = TryNormalizeProposal(
                    proposalId,
                    string.Empty,
                    request.Language,
                    request.Code,
                    completion.Content);
                if (proposal is not null)
                {
                    content = proposal.Plan;
                    proposalJson = JsonSerializer.Serialize(proposal, JsonOptions);

                    _db.AiProposals.Add(new AiProposalEntity
                    {
                        ProposalId = proposalId,
                        RoomId = request.RoomId,
                        ThreadId = $"assist:{request.RoomId}:{request.ClientId}",
                        BaseRevision = string.Empty,
                        Language = request.Language,
                        HunksJson = JsonSerializer.Serialize(proposal.Hunks, JsonOptions),
                        Status = "pending",
                        CreatedAt = _timeProvider.GetUtcNow(),
                    });
                    await _db.SaveChangesAsync(context.CancellationToken);
                }
            }

            return new EditorAssistResponse
            {
                AssistKind = kind,
                Content = content,
                ProposalJson = proposalJson,
                ModelUsed = $"{completion.ProviderType}/{completion.ModelUsed}",
                FromCache = false,
            };
        }
        catch (BudgetExceededException ex)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, ex.Message));
        }
    }

    public override async Task<StartAiRunResponse> StartRun(StartAiRunRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;

        // Authorization: only Gateway service JWT (sub=gateway, aud=syncdev-intelligence) can call this
        var httpContext = context.GetHttpContext();
        if (!TryValidateGatewayServiceToken(httpContext, _logger, out var authError))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, authError ?? "Unauthenticated."));
        }

        // Validate workflow
        var validWorkflows = new[]
        {
            "copilot-agent",
            "fix-verify",
            "evidence-panel",
            "interviewer-copilot",
            "replay-chapters",
            "tutor",
            "incident-writer",
            "problem-generator",
        };
        var workflow = request.Workflow?.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(workflow) || !validWorkflows.Contains(workflow))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"Invalid workflow: {request.Workflow}. Valid: copilot-agent, fix-verify"));
        }

        // Require WorkspaceId
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "WorkspaceId is required."));
        }

        // Generate idempotency key with revision
        var keyHash = ComputeIdempotencyKey(request.RoomId, workflow, request.Revision ?? "", request.CallerClientId ?? "", request.InputJson ?? "{}");

        // Check for existing run with same idempotency key
        var existing = await _db.AiRuns
            .FirstOrDefaultAsync(r => r.IdempotencyKey == keyHash, ct);
        if (existing is not null)
        {
            return new StartAiRunResponse { AiRunId = existing.AiRunId.ToString(), Status = existing.Status };
        }

        // Enforce max ONE active (queued/running) run per room with a different idempotency key
        var activeRun = await _db.AiRuns
            .Where(r => r.RoomId == request.RoomId && (r.Status == "queued" || r.Status == "running"))
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);
        if (activeRun is not null)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "A run is already in progress for this room."));
        }

        // Create new run
        var runId = Guid.NewGuid();
        var now = _timeProvider.GetUtcNow();
        var run = new AiRunEntity
        {
            AiRunId = runId,
            RoomId = request.RoomId,
            WorkspaceId = request.WorkspaceId,
            Workflow = workflow,
            CallerRole = request.CallerRole,
            CallerClientId = request.CallerClientId ?? "",
            Status = "queued",
            InputJson = request.InputJson ?? "{}",
            ModelUsed = "",
            PromptVersion = "",
            PromptTokens = 0,
            CompletionTokens = 0,
            CreatedAt = now,
            IdempotencyKey = keyHash,
            ResumeAttempts = 0,
            PropertiesJson = "{}"
        };

        _db.AiRuns.Add(run);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException pgEx)
        {
            if (string.Equals(pgEx.ConstraintName, "ai_runs_idempotency_idx", StringComparison.Ordinal))
            {
                var race = await _db.AiRuns.AsNoTracking().FirstOrDefaultAsync(r => r.IdempotencyKey == keyHash, ct);
                if (race is not null)
                {
                    return new StartAiRunResponse { AiRunId = race.AiRunId.ToString(), Status = race.Status };
                }
            }

            if (string.Equals(pgEx.ConstraintName, "ai_runs_one_active_per_room_idx", StringComparison.Ordinal))
            {
                throw new RpcException(new Status(StatusCode.ResourceExhausted, "A run is already in progress for this room."));
            }

            throw new RpcException(new Status(StatusCode.ResourceExhausted, "A run is already in progress for this room."));
        }

        return new StartAiRunResponse { AiRunId = runId.ToString(), Status = "queued" };
    }

    public override async Task<OperationAck> CancelRun(CancelAiRunRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;

        // Authorization: only Gateway service JWT (sub=gateway, aud=syncdev-intelligence) can call this
        var httpContext = context.GetHttpContext();
        if (!TryValidateGatewayServiceToken(httpContext, _logger, out var authError))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, authError ?? "Unauthenticated."));
        }

        if (!Guid.TryParse(request.AiRunId, out var runId))
        {
            return new OperationAck { Ok = false, Message = "Invalid run ID." };
        }

        var run = await _db.AiRuns
            .FirstOrDefaultAsync(r => r.AiRunId == runId && r.RoomId == request.RoomId, ct);
        if (run is null)
        {
            return new OperationAck { Ok = false, Message = "Run not found." };
        }

        // Check authorization: caller must be owner or host
        if (!string.Equals(run.CallerClientId, request.CallerClientId, StringComparison.Ordinal)
            && !string.Equals(request.CallerRole, "host", StringComparison.OrdinalIgnoreCase))
        {
            return new OperationAck { Ok = false, Message = "Not authorized to cancel this run." };
        }

        if (run.Status == "completed" || run.Status == "failed" || run.Status == "cancelled")
        {
            return new OperationAck { Ok = false, Message = $"Run is already {run.Status}." };
        }

        run.Status = "cancelled";
        run.CompletedAt = _timeProvider.GetUtcNow();
        await _db.SaveChangesAsync(ct);

        return new OperationAck { Ok = true, Message = "Run cancelled." };
    }

    public override async Task<AiRunStatusResponse> GetRun(GetAiRunRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!Guid.TryParse(request.AiRunId, out var runId))
        {
            return new AiRunStatusResponse { Found = false };
        }

        var run = await _db.AiRuns
            .AsNoTracking()
            .Include(r => r.Steps)
            .FirstOrDefaultAsync(r => r.AiRunId == runId && r.RoomId == request.RoomId, ct);
        if (run is null)
        {
            return new AiRunStatusResponse { Found = false };
        }

        var response = new AiRunStatusResponse
        {
            Found = true,
            AiRunId = run.AiRunId.ToString(),
            Workflow = run.Workflow,
            Status = run.Status,
            ModelUsed = run.ModelUsed,
            PropertiesJson = run.PropertiesJson ?? "{}",
        };

        foreach (var step in run.Steps.OrderBy(s => s.StepOrder))
        {
            response.Steps.Add(new AiRunStepDto
            {
                StepId = step.StepId.ToString(),
                StepOrder = step.StepOrder,
                Kind = step.Kind,
                Summary = step.Summary,
                PayloadJson = "{}",
                CreatedAtUtc = step.CreatedAt.ToString("O"),
            });
        }

        if (!string.IsNullOrWhiteSpace(run.PropertiesJson))
        {
            try
            {
                using var propsDoc = JsonDocument.Parse(run.PropertiesJson);
                if (propsDoc.RootElement.TryGetProperty("proposalId", out var pidEl)
                    && pidEl.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(pidEl.GetString()))
                {
                    var pid = pidEl.GetString()!;
                    var prop = await _db.AiProposals
                        .AsNoTracking()
                        .FirstOrDefaultAsync(p => p.ProposalId == pid && p.RoomId == request.RoomId, ct);
                    if (prop is not null)
                    {
                        response.ProposalId = prop.ProposalId;
                        response.ProposalStatus = prop.Status;
                        response.ProposalVerified = prop.Verified;
                        response.VerificationSummary = prop.VerificationSummary ?? string.Empty;
                        response.CodeSha256 = prop.CodeSha256 ?? string.Empty;
                        response.ProposalJson = JsonSerializer.Serialize(new
                        {
                            proposalId = prop.ProposalId,
                            baseRevision = prop.BaseRevision,
                            language = prop.Language,
                            status = prop.Status,
                            verified = prop.Verified,
                            verificationSummary = prop.VerificationSummary,
                            codeSha256 = prop.CodeSha256,
                            hunks = JsonSerializer.Deserialize<object>(prop.HunksJson, JsonOptions),
                        }, JsonOptions);
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed PropertiesJson when surfacing run status.
            }
        }

        return response;
    }

    public override async Task<ModelHubConfigResponse> ListModelHub(WorkspaceScopeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var ws = request.WorkspaceId;

        var providers = await _db.ProviderConnections
            .AsNoTracking()
            .Where(p => p.WorkspaceId == ws && (p.Scope == "workspace" || p.OwnerUserId == request.OwnerUserId))
            .OrderByDescending(p => p.UpdatedAt)
            .ToListAsync(ct);

        var routes = await _db.ModelRoutes
            .AsNoTracking()
            .Where(r => r.WorkspaceId == ws)
            .OrderBy(r => r.TaskRoute)
            .ThenBy(r => r.FallbackOrder)
            .ToListAsync(ct);

        var budget = await _db.Budgets
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.WorkspaceId == ws, ct);

        var now = _timeProvider.GetUtcNow();
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var monthlyUsed = await _db.UsageLedger
            .Where(u => u.WorkspaceId == ws && u.CreatedAt >= monthStart)
            .SumAsync(u => (long)u.PromptTokens + u.CompletionTokens, ct);

        var resp = new ModelHubConfigResponse
        {
            Budget = new AiBudgetDto
            {
                MonthlyTokenCap = budget?.MonthlyTokenCap ?? 2_000_000,
                RoomTokenCap = budget?.RoomTokenCap ?? 150_000,
                MonthlyTokensUsed = monthlyUsed,
                EnforceHardStop = budget?.EnforceHardStop ?? true,
                LocalModelsOnly = budget?.LocalModelsOnly ?? false,
            },
        };

        resp.Providers.AddRange(providers.Select(p => new ProviderSummary
        {
            ProviderConnectionId = p.ProviderConnectionId.ToString(),
            WorkspaceId = p.WorkspaceId,
            ProviderType = p.ProviderType,
            DisplayName = p.DisplayName,
            BaseUrl = p.BaseUrl,
            MaskedKey = p.MaskedKey,
            IsLocal = p.IsLocal,
            Enabled = p.Enabled,
            Scope = p.Scope,
        }));

        resp.Routes.AddRange(routes.Select(r => new ModelRouteDto
        {
            TaskRoute = r.TaskRoute,
            ProviderConnectionId = r.ProviderConnectionId.ToString(),
            ModelId = r.ModelId,
            FallbackOrder = r.FallbackOrder,
        }));

        return resp;
    }

    public override async Task<ProviderSummary> SaveProvider(SaveProviderRequest request, ServerCallContext context)
    {
        var providerType = NormalizeProviderType(request.ProviderType);
        var baseUrl = string.IsNullOrWhiteSpace(request.BaseUrl)
            ? DefaultBaseUrlFor(providerType)
            : request.BaseUrl.Trim();

        var ssrfCheck = await _ssrfGuard.ValidateAsync(baseUrl, false, context.CancellationToken);
        if (!ssrfCheck.Allowed)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ssrfCheck.Error ?? "Invalid provider URL."));
        }

        var isLocal = _ssrfGuard.IsAllowlistedLocalHost(ssrfCheck.ValidatedUri!.DnsSafeHost);

        var entity = new ProviderConnectionEntity
        {
            ProviderConnectionId = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            OwnerUserId = request.OwnerUserId,
            Scope = string.Equals(request.Scope, "personal", StringComparison.OrdinalIgnoreCase) ? "personal" : "workspace",
            ProviderType = providerType,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? providerType : request.DisplayName.Trim(),
            BaseUrl = ssrfCheck.ValidatedUri!.ToString().TrimEnd('/'),
            EncryptedApiKey = _protector.Protect(request.ApiKey),
            MaskedKey = ApiKeyProtector.MaskKey(request.ApiKey),
            IsLocal = isLocal,
            Enabled = request.Enabled,
            UpdatedAt = _timeProvider.GetUtcNow(),
        };

        _db.ProviderConnections.Add(entity);
        await _db.SaveChangesAsync(context.CancellationToken);

        return new ProviderSummary
        {
            ProviderConnectionId = entity.ProviderConnectionId.ToString(),
            WorkspaceId = entity.WorkspaceId,
            ProviderType = entity.ProviderType,
            DisplayName = entity.DisplayName,
            BaseUrl = entity.BaseUrl,
            MaskedKey = entity.MaskedKey,
            IsLocal = entity.IsLocal,
            Enabled = entity.Enabled,
            Scope = entity.Scope,
        };
    }

    public override async Task<OperationAck> DeleteProvider(DeleteProviderRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.ProviderConnectionId, out var id))
        {
            return new OperationAck { Ok = false, Message = "Invalid provider id." };
        }

        var existing = await _db.ProviderConnections
            .FirstOrDefaultAsync(p => p.ProviderConnectionId == id && p.WorkspaceId == request.WorkspaceId, context.CancellationToken);
        if (existing is null)
        {
            return new OperationAck { Ok = false, Message = "Provider not found." };
        }

        _db.ProviderConnections.Remove(existing);
        await _db.SaveChangesAsync(context.CancellationToken);
        return new OperationAck { Ok = true, Message = "Deleted." };
    }

    public override async Task<TestProviderResponse> TestProvider(TestProviderRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var providerType = NormalizeProviderType(request.ProviderType);
        var baseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? DefaultBaseUrlFor(providerType) : request.BaseUrl.Trim();
        var apiKey = request.ApiKey;

        if (string.IsNullOrWhiteSpace(apiKey) && Guid.TryParse(request.ProviderConnectionId, out var existingId))
        {
            var stored = await _db.ProviderConnections
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.ProviderConnectionId == existingId && p.WorkspaceId == request.WorkspaceId, ct);
            if (stored is not null)
            {
                providerType = stored.ProviderType;
                baseUrl = stored.BaseUrl;
                apiKey = _protector.Unprotect(stored.EncryptedApiKey);
            }
        }

        var ssrfCheck = await _ssrfGuard.ValidateAsync(baseUrl, false, ct);
        if (!ssrfCheck.Allowed)
        {
            return new TestProviderResponse { Ok = false, Message = ssrfCheck.Error ?? "Blocked URL." };
        }

        var isLocal = _ssrfGuard.IsAllowlistedLocalHost(ssrfCheck.ValidatedUri!.DnsSafeHost);
        var target = new ProviderTarget(
            request.ProviderConnectionId,
            providerType,
            ssrfCheck.ValidatedUri.ToString().TrimEnd('/'),
            apiKey,
            ModelRouterService.DefaultModelFor(providerType, "chat"),
            isLocal);

        var (ok, message, models) = await _adapter.TestConnectionAsync(target, ct);
        var resp = new TestProviderResponse { Ok = ok, Message = message };
        resp.Models.AddRange(models);
        return resp;
    }

    public override async Task<OperationAck> SaveModelRoute(SaveModelRouteRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.ProviderConnectionId, out var connId))
        {
            return new OperationAck { Ok = false, Message = "Invalid provider connection id." };
        }

        var taskRoute = request.TaskRoute?.Trim().ToLowerInvariant() switch
        {
            "completion" => "completion",
            "edit" => "edit",
            "agent" => "agent",
            _ => "chat",
        };

        var existing = await _db.ModelRoutes
            .FirstOrDefaultAsync(
                r => r.WorkspaceId == request.WorkspaceId
                    && r.TaskRoute == taskRoute
                    && r.FallbackOrder == request.FallbackOrder,
                context.CancellationToken);

        if (existing is null)
        {
            _db.ModelRoutes.Add(new ModelRouteEntity
            {
                ModelRouteId = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                TaskRoute = taskRoute,
                ProviderConnectionId = connId,
                ModelId = request.ModelId.Trim(),
                FallbackOrder = Math.Clamp(request.FallbackOrder, 0, 10),
                UpdatedAt = _timeProvider.GetUtcNow(),
            });
        }
        else
        {
            existing.ProviderConnectionId = connId;
            existing.ModelId = request.ModelId.Trim();
            existing.UpdatedAt = _timeProvider.GetUtcNow();
        }

        await _db.SaveChangesAsync(context.CancellationToken);
        return new OperationAck { Ok = true, Message = "Route saved." };
    }

    public override async Task<OperationAck> SaveBudget(SaveBudgetRequest request, ServerCallContext context)
    {
        var existing = await _db.Budgets.FirstOrDefaultAsync(b => b.WorkspaceId == request.WorkspaceId, context.CancellationToken);
        if (existing is null)
        {
            existing = new AiBudgetEntity { WorkspaceId = request.WorkspaceId };
            _db.Budgets.Add(existing);
        }

        existing.MonthlyTokenCap = Math.Max(1_000, request.MonthlyTokenCap);
        existing.RoomTokenCap = Math.Max(500, request.RoomTokenCap);
        existing.EnforceHardStop = request.EnforceHardStop;
        existing.LocalModelsOnly = request.LocalModelsOnly;
        existing.UpdatedAt = _timeProvider.GetUtcNow();
        await _db.SaveChangesAsync(context.CancellationToken);
        return new OperationAck { Ok = true, Message = "Budget updated." };
    }

    public override async Task<ThreadMessagesResponse> ListThreadMessages(ThreadQueryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var privateThreadId = $"priv:{request.RoomId}:{request.ClientId}";
        var sharedThreadId = $"shared:{request.RoomId}";

        var messages = await _db.CopilotMessages
            .AsNoTracking()
            .Include(m => m.Thread)
            .Where(m => m.RoomId == request.RoomId
                && (m.ThreadId == sharedThreadId || m.ThreadId == privateThreadId))
            .OrderBy(m => m.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        var resp = new ThreadMessagesResponse();
        resp.Messages.AddRange(messages.Select(m => new CopilotMessageDto
        {
            MessageId = m.MessageId,
            ThreadId = m.ThreadId,
            Visibility = m.Thread.Visibility,
            SenderRole = m.SenderRole,
            AuthorName = m.AuthorName,
            CopilotMode = m.CopilotMode,
            Content = m.Content,
            ProposalJson = m.ProposalJson,
            ModelUsed = m.ModelUsed,
            PromptVersion = m.PromptVersion,
            CreatedAtUtc = m.CreatedAt.ToString("O"),
        }));
        return resp;
    }

    public override async Task<ProposalDetailsResponse> GetProposal(GetProposalRequest request, ServerCallContext context)
    {
        var proposal = await _db.AiProposals
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProposalId == request.ProposalId && p.RoomId == request.RoomId, context.CancellationToken);

        if (proposal is null)
        {
            return new ProposalDetailsResponse { Found = false };
        }

        return new ProposalDetailsResponse
        {
            Found = true,
            ProposalId = proposal.ProposalId,
            RoomId = proposal.RoomId,
            Status = proposal.Status,
            BaseRevision = proposal.BaseRevision,
            Language = proposal.Language,
            HunksJson = proposal.HunksJson,
            CodeSha256 = proposal.CodeSha256 ?? string.Empty,
        };
    }

    public override async Task<OperationAck> UpdateProposalStatus(UpdateProposalStatusRequest request, ServerCallContext context)
    {
        var proposal = await _db.AiProposals
            .FirstOrDefaultAsync(p => p.ProposalId == request.ProposalId && p.RoomId == request.RoomId, context.CancellationToken);
        if (proposal is null)
        {
            return new OperationAck { Ok = false, Message = "Proposal not found." };
        }

        proposal.Status = request.Status switch
        {
            "applied" => "applied",
            "rejected" => "rejected",
            "stale" => "stale",
            _ => proposal.Status,
        };
        proposal.ResolvedAt = _timeProvider.GetUtcNow();
        await _db.SaveChangesAsync(context.CancellationToken);
        return new OperationAck { Ok = true, Message = "Updated." };
    }

    public override async Task<OperationAck> CompleteVerification(CompleteVerificationRequest request, ServerCallContext context)
    {
        // Authorization: only Gateway service JWT (sub=gateway, aud=syncdev-intelligence) can call this
        var httpContext = context.GetHttpContext();
        if (!TryValidateGatewayServiceToken(httpContext, _logger, out var authError))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, authError ?? "Unauthenticated."));
        }

        var proposal = await _db.AiProposals
            .FirstOrDefaultAsync(p => p.ProposalId == request.ProposalId && p.RoomId == request.RoomId, context.CancellationToken);
        if (proposal is null)
        {
            return new OperationAck { Ok = false, Message = "Proposal not found." };
        }

        if (!string.Equals(proposal.Status, "pending_verification", StringComparison.OrdinalIgnoreCase))
        {
            return new OperationAck { Ok = false, Message = $"Proposal is not pending verification (status: {proposal.Status})." };
        }

        if (request.Passed)
        {
            proposal.Status = "verified";
            proposal.Verified = true;
            proposal.EvaluationId = request.EvaluationId ?? string.Empty;
            proposal.CodeSha256 = request.CodeSha256 ?? string.Empty;
            proposal.VerificationSummary = request.VerificationSummary ?? "Verified by server evaluation.";
        }
        else
        {
            proposal.Status = "failed";
            proposal.Verified = false;
            proposal.VerificationSummary = request.VerificationSummary ?? "No verified fix found.";
        }

        proposal.ResolvedAt = _timeProvider.GetUtcNow();
        await _db.SaveChangesAsync(context.CancellationToken);
        return new OperationAck { Ok = true, Message = "Verification completed." };
    }

    private static CopilotMode ParseCopilotMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "edit" => CopilotMode.Edit,
        "agent" => CopilotMode.Agent,
        _ => CopilotMode.Ask,
    };

    private static string NormalizeProviderType(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "openai" => "openai",
        "anthropic" => "anthropic",
        "gemini" => "gemini",
        "groq" => "groq",
        "azure-openai" => "azure-openai",
        "openai-compatible" => "openai-compatible",
        _ => "ollama",
    };

    private static string DefaultBaseUrlFor(string providerType) => providerType switch
    {
        "openai" => "https://api.openai.com/v1",
        "anthropic" => "https://api.anthropic.com/v1",
        "groq" => "https://api.groq.com/openai/v1",
        "gemini" => "https://generativelanguage.googleapis.com/v1beta/openai",
        _ => "http://localhost:11434",
    };

    private sealed record ParsedProposalDto(
        string ProposalId,
        string BaseRevision,
        string Language,
        string Plan,
        bool Stale,
        List<EditHunk> Hunks);

    private static ParsedProposalDto? TryNormalizeProposal(
        string proposalId,
        string baseRevision,
        string language,
        string currentCode,
        string rawModelResponse)
    {
        var trimmed = rawModelResponse.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstBrace = trimmed.IndexOf('{', StringComparison.Ordinal);
            var lastBrace = trimmed.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                trimmed = trimmed[firstBrace..(lastBrace + 1)];
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            var plan = root.TryGetProperty("plan", out var p) ? p.GetString() ?? "Proposed code edit" : "Proposed code edit";
            var hunks = new List<EditHunk>();
            if (root.TryGetProperty("hunks", out var hArr) && hArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var h in hArr.EnumerateArray())
                {
                    var orig = h.TryGetProperty("originalSnippet", out var o) ? o.GetString() ?? string.Empty : string.Empty;
                    var repl = h.TryGetProperty("replacementSnippet", out var r) ? r.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrEmpty(orig))
                    {
                        continue;
                    }

                    hunks.Add(new EditHunk(
                        h.TryGetProperty("filePath", out var fp) ? fp.GetString() ?? "main" : "main",
                        h.TryGetProperty("startLine", out var sl) ? sl.GetInt32() : 1,
                        h.TryGetProperty("endLine", out var el) ? el.GetInt32() : 1,
                        orig,
                        repl,
                        h.TryGetProperty("reason", out var rs) ? rs.GetString() ?? string.Empty : string.Empty));
                }
            }

            if (hunks.Count == 0)
            {
                return null;
            }

            var dryRun = SnippetAnchor.TryApplyHunks(currentCode, hunks);
            return new ParsedProposalDto(proposalId, baseRevision, language, plan, dryRun.IsStale, hunks);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ParsedDocChunk(
        string ChunkId,
        string DocumentId,
        string Title,
        string HeadingPath,
        string SourceType,
        double RrfScore,
        string Content);

    private static List<ParsedDocChunk> ParseDocsContext(string? rawDocsJson)
    {
        var list = new List<ParsedDocChunk>();
        if (string.IsNullOrWhiteSpace(rawDocsJson))
        {
            return list;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawDocsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var content = item.TryGetProperty("content", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                list.Add(new ParsedDocChunk(
                    item.TryGetProperty("chunkId", out var cid) ? cid.GetString() ?? string.Empty : string.Empty,
                    item.TryGetProperty("documentId", out var did) ? did.GetString() ?? string.Empty : string.Empty,
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "Knowledge Doc" : "Knowledge Doc",
                    item.TryGetProperty("headingPath", out var hp) ? hp.GetString() ?? string.Empty : string.Empty,
                    item.TryGetProperty("sourceType", out var st) ? st.GetString() ?? "docs" : "docs",
                    item.TryGetProperty("rrfScore", out var sc) && sc.TryGetDouble(out var score) ? score : 0.0,
                    content));
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return list;
    }

    public override async Task<CreatePatResponse> CreatePat(CreatePatRequest request, ServerCallContext context)
    {
        var pats = _pats ?? new PatTokenService(_db, _timeProvider);
        try
        {
            var days = request.LifetimeDays <= 0 ? 30 : request.LifetimeDays;
            var created = await pats.CreateAsync(
                request.WorkspaceId,
                request.OwnerUserId,
                request.Name,
                request.Scopes,
                TimeSpan.FromDays(days),
                context.CancellationToken);
            return new CreatePatResponse
            {
                PatId = created.PatId.ToString(),
                Token = created.Token,
                TokenPrefix = created.TokenPrefix,
                ExpiresAtUtc = created.ExpiresAt.ToString("O"),
            };
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    public override async Task<ListPatsResponse> ListPats(WorkspaceScopeRequest request, ServerCallContext context)
    {
        var rows = await _db.PatTokens
            .AsNoTracking()
            .Where(x => x.WorkspaceId == request.WorkspaceId)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(context.CancellationToken);
        var resp = new ListPatsResponse();
        foreach (var row in rows)
        {
            var summary = new PatSummary
            {
                PatId = row.PatId.ToString(),
                Name = row.Name,
                TokenPrefix = row.TokenPrefix,
                ExpiresAtUtc = row.ExpiresAt.ToString("O"),
                LastUsedAtUtc = row.LastUsedAt?.ToString("O") ?? string.Empty,
                Revoked = row.RevokedAt.HasValue,
                CreatedAtUtc = row.CreatedAt.ToString("O"),
            };
            try
            {
                var scopes = JsonSerializer.Deserialize<List<string>>(row.ScopesJson) ?? [];
                summary.Scopes.AddRange(scopes);
            }
            catch (JsonException)
            {
            }
            resp.Tokens.Add(summary);
        }

        return resp;
    }

    public override async Task<OperationAck> RevokePat(RevokePatRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.PatId, out var patId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid pat_id."));
        }

        var pats = _pats ?? new PatTokenService(_db, _timeProvider);
        var ok = await pats.RevokeAsync(patId, request.WorkspaceId, context.CancellationToken);
        return new OperationAck { Ok = ok, Message = ok ? "Revoked" : "Not found" };
    }

    public override async Task<ListMcpAllowlistResponse> ListMcpAllowlist(WorkspaceScopeRequest request, ServerCallContext context)
    {
        var rows = await _db.McpServers
            .AsNoTracking()
            .Where(x => x.WorkspaceId == request.WorkspaceId)
            .OrderBy(x => x.Name)
            .ToListAsync(context.CancellationToken);
        var resp = new ListMcpAllowlistResponse();
        foreach (var r in rows)
        {
            resp.Servers.Add(new McpAllowlistSummary
            {
                ServerId = r.McpServerId.ToString(),
                Name = r.Name,
                BaseUrl = r.BaseUrl,
                AuthMode = r.ApprovedBy,
                Enabled = true,
                CreatedAtUtc = r.CreatedAt.ToString("O"),
            });
        }
        return resp;
    }

    public override async Task<McpAllowlistSummary> UpsertMcpAllowlist(UpsertMcpAllowlistRequest request, ServerCallContext context)
    {
        if (_mcpClient is null)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "McpClientService is not configured."));
        }

        try
        {
            var row = await _mcpClient.UpsertAllowlistAsync(
                request.WorkspaceId,
                request.Name,
                request.BaseUrl,
                request.AuthMode,
                context.CancellationToken);
            return new McpAllowlistSummary
            {
                ServerId = row.McpServerId.ToString(),
                Name = row.Name,
                BaseUrl = row.BaseUrl,
                AuthMode = row.ApprovedBy,
                Enabled = true,
                CreatedAtUtc = row.CreatedAt.ToString("O"),
            };
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    public override async Task<OperationAck> DeleteMcpAllowlist(DeleteMcpAllowlistRequest request, ServerCallContext context)
    {
        if (_mcpClient is null || !Guid.TryParse(request.ServerId, out var sid))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid server_id."));
        }

        var ok = await _mcpClient.DeleteAllowlistAsync(request.WorkspaceId, sid, context.CancellationToken);
        return new OperationAck { Ok = ok, Message = ok ? "Deleted" : "Not found" };
    }

    public override async Task<InvokeRemoteMcpToolResponse> InvokeRemoteMcpTool(InvokeRemoteMcpToolRequest request, ServerCallContext context)
    {
        if (_mcpClient is null)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "McpClientService is not configured."));
        }

        var (ok, resultJson, error) = await _mcpClient.InvokeRemoteAsync(
            request.WorkspaceId,
            request.ServerNameOrId,
            request.Method,
            request.ToolName,
            request.ArgumentsJson,
            request.Approved,
            context.CancellationToken);
        return new InvokeRemoteMcpToolResponse
        {
            Ok = ok,
            ResultJson = resultJson,
            Error = error ?? string.Empty,
        };
    }
}
