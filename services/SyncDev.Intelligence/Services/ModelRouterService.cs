using System.ClientModel;
using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;
using SyncDev.Intelligence.Security;

namespace SyncDev.Intelligence.Services;

public sealed class BudgetExceededException : Exception
{
    public BudgetExceededException(string message)
        : base(message)
    {
    }
}

public sealed partial class ModelRouterService
{
    public static readonly ActivitySource ActivitySource = new("SyncDev.Intelligence");

    private readonly IntelligenceDbContext _db;
    private readonly IProviderAdapter _adapter;
    private readonly ApiKeyProtector _protector;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ModelRouterService> _logger;

    public ModelRouterService(
        IntelligenceDbContext db,
        IProviderAdapter adapter,
        ApiKeyProtector protector,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<ModelRouterService> logger)
    {
        _db = db;
        _adapter = adapter;
        _protector = protector;
        _configuration = configuration;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private sealed record RoutePlan(string WorkspaceId, DateTimeOffset Now, List<ProviderTarget> Targets);

    /// <summary>Enforces budgets and builds the ordered provider fallback chain shared by both completion paths.</summary>
    private async Task<RoutePlan> PlanRouteAsync(
        string workspaceId,
        string roomId,
        string taskRoute,
        CancellationToken cancellationToken)
    {
        var effectiveWorkspace = string.IsNullOrWhiteSpace(workspaceId) ? "anonymous" : workspaceId.Trim();
        var now = _timeProvider.GetUtcNow();

        var budget = await _db.Budgets
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.WorkspaceId == effectiveWorkspace, cancellationToken);

        if (budget is { EnforceHardStop: true })
        {
            var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
            var monthlyUsed = await _db.UsageLedger
                .Where(u => u.WorkspaceId == effectiveWorkspace && u.CreatedAt >= monthStart)
                .SumAsync(u => (long)u.PromptTokens + u.CompletionTokens, cancellationToken);

            if (monthlyUsed >= budget.MonthlyTokenCap)
            {
                throw new BudgetExceededException($"Workspace monthly AI token cap ({budget.MonthlyTokenCap}) reached.");
            }

            if (!string.IsNullOrWhiteSpace(roomId))
            {
                var roomUsed = await _db.UsageLedger
                    .Where(u => u.RoomId == roomId)
                    .SumAsync(u => (long)u.PromptTokens + u.CompletionTokens, cancellationToken);

                if (roomUsed >= budget.RoomTokenCap)
                {
                    throw new BudgetExceededException($"Room AI token cap ({budget.RoomTokenCap}) reached.");
                }
            }
        }

        var localOnly = budget?.LocalModelsOnly == true;
        var routes = await _db.ModelRoutes
            .AsNoTracking()
            .Where(r => r.WorkspaceId == effectiveWorkspace && r.TaskRoute == taskRoute)
            .Include(r => r.ProviderConnection)
            .OrderBy(r => r.FallbackOrder)
            .ToListAsync(cancellationToken);

        var targets = new List<ProviderTarget>();
        foreach (var route in routes)
        {
            var conn = route.ProviderConnection;
            if (!conn.Enabled)
            {
                continue;
            }

            if (localOnly && !conn.IsLocal)
            {
                continue;
            }

            targets.Add(new ProviderTarget(
                conn.ProviderConnectionId.ToString(),
                conn.ProviderType,
                conn.BaseUrl,
                _protector.Unprotect(conn.EncryptedApiKey),
                route.ModelId,
                conn.IsLocal));
        }

        if (targets.Count == 0 && !localOnly)
        {
            var anyProvider = await _db.ProviderConnections
                .AsNoTracking()
                .Where(p => p.WorkspaceId == effectiveWorkspace && p.Enabled)
                .OrderByDescending(p => p.UpdatedAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (anyProvider is not null)
            {
                targets.Add(new ProviderTarget(
                    anyProvider.ProviderConnectionId.ToString(),
                    anyProvider.ProviderType,
                    anyProvider.BaseUrl,
                    _protector.Unprotect(anyProvider.EncryptedApiKey),
                    DefaultModelFor(anyProvider.ProviderType, taskRoute),
                    anyProvider.IsLocal));
            }
        }

        if (!localOnly)
        {
            var fallbackKey = _configuration["AI:FallbackApiKey"];
            var fallbackBaseUrl = _configuration["AI:FallbackBaseUrl"];
            var fallbackModel = _configuration["AI:FallbackModel"];
            if (!string.IsNullOrWhiteSpace(fallbackKey)
                && !string.IsNullOrWhiteSpace(fallbackBaseUrl)
                && !string.IsNullOrWhiteSpace(fallbackModel))
            {
                targets.Add(new ProviderTarget(
                    "builtin-cloud-fallback",
                    _configuration["AI:FallbackProviderType"] ?? "openai",
                    fallbackBaseUrl,
                    fallbackKey,
                    fallbackModel,
                    false));
            }
        }

        var defaultOllamaUrl = _configuration["AI:OllamaUrl"];
        if (!string.IsNullOrWhiteSpace(defaultOllamaUrl))
        {
            // Lets low-RAM machines run a smaller chat model than the 7B default (see AppHost:PullLargeModels).
            var ollamaModel = taskRoute != "completion" && !string.IsNullOrWhiteSpace(_configuration["AI:OllamaChatModel"])
                ? _configuration["AI:OllamaChatModel"]!.Trim()
                : DefaultModelFor("ollama", taskRoute);
            targets.Add(new ProviderTarget(
                "builtin-ollama",
                "ollama",
                defaultOllamaUrl,
                string.Empty,
                ollamaModel,
                true));

            // While the preferred model is still downloading (the 7B is ~4.7 GB), let a smaller auto-pulled model
            // answer instead. A missing model fails fast with "model not found", so this costs little.
            if (taskRoute != "completion")
            {
                var extraModels = (_configuration.GetSection("AI:OllamaAutoPullModels").Get<string[]>() ?? [])
                    .Select(m => m.Trim())
                    .Where(m => m.Length > 0
                        && !string.Equals(m, ollamaModel, StringComparison.OrdinalIgnoreCase)
                        && !m.Contains("embed", StringComparison.OrdinalIgnoreCase)) // embedding models cannot chat
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (var model in extraModels)
                {
                    targets.Add(new ProviderTarget("builtin-ollama", "ollama", defaultOllamaUrl, string.Empty, model, true));
                }
            }
        }

        if (targets.Count == 0)
        {
            if (localOnly)
            {
                throw new InvalidOperationException("Local-models-only policy is active, and no local Ollama provider is available.");
            }

            throw new InvalidOperationException(
                "No AI provider is configured. Add one in Model Hub, or set NVIDIA_API_KEY in .env.local and restart.");
        }

        return new RoutePlan(effectiveWorkspace, now, targets);
    }

    private TimeSpan ProviderTimeout() =>
        TimeSpan.FromSeconds(Math.Clamp(_configuration.GetValue("AI:ProviderTimeoutSeconds", 60), 5, 300));

    public async Task<(ModelCompletionResult Result, Guid AiRunId)> RouteAndCompleteAsync(
        string workspaceId,
        string roomId,
        string taskRoute,
        string workflow,
        string callerRole,
        string promptVersion,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken)
    {
        var plan = await PlanRouteAsync(workspaceId, roomId, taskRoute, cancellationToken);
        var targets = plan.Targets;
        var providerTimeout = ProviderTimeout();
        var failures = new List<string>();
        Exception? lastError = null;
        foreach (var target in targets)
        {
            using var activity = ActivitySource.StartActivity($"ai.{workflow}", ActivityKind.Client);
            activity?.SetTag("gen_ai.system", target.ProviderType);
            activity?.SetTag("gen_ai.request.model", target.ModelId);
            activity?.SetTag("syncdev.room_id", roomId);
            activity?.SetTag("syncdev.ai.prompt_version", promptVersion);

            ModelCompletionResult completion;
            try
            {
                // Each provider gets its own time budget so one slow or hung provider cannot starve the fallbacks.
                using var providerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                providerCts.CancelAfter(providerTimeout);
                completion = await _adapter.CompleteAsync(target, systemPrompt, userPrompt, providerCts.Token);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // The caller did not cancel, so a cancellation here is the provider timeout: treat it like any
                // other provider failure and fall through to the next route.
                lastError = ex;
                var reason = ClassifyFailure(ex);
                failures.Add($"{DescribeTarget(target)} {reason}");
                activity?.SetStatus(ActivityStatusCode.Error, reason);
                LogRouteFailed(_logger, target.ProviderType, target.ModelId, reason);
                continue;
            }

            activity?.SetTag("gen_ai.usage.input_tokens", completion.PromptTokens);
            activity?.SetTag("gen_ai.usage.output_tokens", completion.CompletionTokens);

            var aiRunId = await PersistRunAsync(plan, roomId, workflow, callerRole, promptVersion, completion, cancellationToken);
            return (completion, aiRunId);
        }

        throw new InvalidOperationException(
            $"AI providers unavailable: {string.Join("; ", failures)}.",
            lastError);
    }

    /// <summary>
    /// Streaming variant of <see cref="RouteAndCompleteAsync"/>: <paramref name="onDelta"/> receives each piece of text
    /// as the provider produces it. A provider that fails (or goes idle for the provider timeout) <b>before</b> its
    /// first token is skipped in favour of the next route; once text has been delivered the failure is thrown to the
    /// caller, because a different model cannot continue a half-written answer.
    /// </summary>
    public async Task<(ModelCompletionResult Result, Guid AiRunId)> RouteAndStreamAsync(
        string workspaceId,
        string roomId,
        string taskRoute,
        string workflow,
        string callerRole,
        string promptVersion,
        string systemPrompt,
        string userPrompt,
        Func<string, CancellationToken, Task> onDelta,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onDelta);

        var plan = await PlanRouteAsync(workspaceId, roomId, taskRoute, cancellationToken);
        var providerTimeout = ProviderTimeout();
        var failures = new List<string>();
        Exception? lastError = null;

        foreach (var target in plan.Targets)
        {
            using var activity = ActivitySource.StartActivity($"ai.{workflow}", ActivityKind.Client);
            activity?.SetTag("gen_ai.system", target.ProviderType);
            activity?.SetTag("gen_ai.request.model", target.ModelId);
            activity?.SetTag("syncdev.room_id", roomId);
            activity?.SetTag("syncdev.ai.prompt_version", promptVersion);

            var text = new System.Text.StringBuilder();
            int? promptTokens = null;
            int? completionTokens = null;
            try
            {
                using var providerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                providerCts.CancelAfter(providerTimeout);
                await foreach (var update in _adapter.CompleteStreamingAsync(target, systemPrompt, userPrompt, providerCts.Token))
                {
                    // Idle timeout: a provider that keeps producing text is never cut off mid-answer.
                    providerCts.CancelAfter(providerTimeout);
                    promptTokens = update.PromptTokens ?? promptTokens;
                    completionTokens = update.CompletionTokens ?? completionTokens;
                    if (update.Delta.Length > 0)
                    {
                        text.Append(update.Delta);
                        await onDelta(update.Delta, cancellationToken);
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && text.Length == 0)
            {
                lastError = ex;
                var reason = ClassifyFailure(ex);
                failures.Add($"{DescribeTarget(target)} {reason}");
                activity?.SetStatus(ActivityStatusCode.Error, reason);
                LogRouteFailed(_logger, target.ProviderType, target.ModelId, reason);
                continue;
            }

            var completion = new ModelCompletionResult(
                text.ToString(),
                target.ModelId,
                target.ProviderType,
                promptTokens ?? EstimateTokens(systemPrompt.Length + userPrompt.Length),
                completionTokens ?? EstimateTokens(text.Length));
            activity?.SetTag("gen_ai.usage.input_tokens", completion.PromptTokens);
            activity?.SetTag("gen_ai.usage.output_tokens", completion.CompletionTokens);

            var aiRunId = await PersistRunAsync(plan, roomId, workflow, callerRole, promptVersion, completion, cancellationToken);
            return (completion, aiRunId);
        }

        throw new InvalidOperationException(
            $"AI providers unavailable: {string.Join("; ", failures)}.",
            lastError);
    }

    private static int EstimateTokens(int characters) => Math.Max(1, characters / 4);

    private async Task<Guid> PersistRunAsync(
        RoutePlan plan,
        string roomId,
        string workflow,
        string callerRole,
        string promptVersion,
        ModelCompletionResult completion,
        CancellationToken cancellationToken)
    {
        var aiRunId = Guid.NewGuid();
        var run = new AiRunEntity
        {
            AiRunId = aiRunId,
            // ai_runs.idempotency_key is unique. Interactive calls are not deduplicated, so each one gets its own key;
            // leaving it empty made every call after the first fail with a duplicate-key error.
            IdempotencyKey = $"interactive-{aiRunId:N}",
            RoomId = roomId,
            WorkspaceId = plan.WorkspaceId,
            Workflow = workflow,
            CallerRole = callerRole,
            ModelUsed = $"{completion.ProviderType}/{completion.ModelUsed}",
            PromptVersion = promptVersion,
            Status = "completed",
            PromptTokens = completion.PromptTokens,
            CompletionTokens = completion.CompletionTokens,
            CreatedAt = plan.Now,
            CompletedAt = _timeProvider.GetUtcNow(),
        };
        _db.AiRuns.Add(run);

        var usage = new UsageLedgerEntity
        {
            UsageId = Guid.NewGuid(),
            WorkspaceId = plan.WorkspaceId,
            RoomId = roomId,
            AiRunId = aiRunId,
            ProviderType = completion.ProviderType,
            ModelId = completion.ModelUsed,
            PromptTokens = completion.PromptTokens,
            CompletionTokens = completion.CompletionTokens,
            EstimatedUsd = EstimateUsd(completion.ProviderType, completion.PromptTokens, completion.CompletionTokens),
            CreatedAt = _timeProvider.GetUtcNow(),
        };
        _db.UsageLedger.Add(usage);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Do not leave the rejected rows tracked: the caller's next SaveChanges (e.g. storing the assistant
            // message) would otherwise retry them and fail with the same error.
            _db.Entry(usage).State = EntityState.Detached;
            _db.Entry(run).State = EntityState.Detached;
            throw;
        }

        return aiRunId;
    }

    /// <summary>Human-readable, secret-free label for a provider target (never includes URLs or keys).</summary>
    internal static string DescribeTarget(ProviderTarget target) => target.ProviderConnectionId switch
    {
        "builtin-cloud-fallback" => $"cloud fallback ({target.ModelId})",
        "builtin-ollama" => $"local Ollama ({target.ModelId})",
        _ => $"{target.ProviderType} ({target.ModelId})",
    };

    /// <summary>Maps a provider exception to a short reason the user can act on. Exception text is never echoed.</summary>
    public static string ClassifyFailure(Exception exception)
    {
        // A cancelled request wraps the aborted socket read (SocketException), so check for the timeout first;
        // otherwise a slow provider would be reported as "unreachable".
        if (exception is OperationCanceledException)
        {
            return "timed out";
        }

        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case ClientResultException clientResult when FromHttpStatus(clientResult.Status) is { } byStatus:
                    return byStatus;
                case HttpRequestException { StatusCode: { } statusCode } when FromHttpStatus((int)statusCode) is { } byHttp:
                    return byHttp;
                case SocketException:
                    return "is unreachable";
                case TimeoutException:
                    return "timed out";
            }
        }

        if (exception.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return "model not found (has it been pulled?)";
        }

        return exception is HttpRequestException ? "is unreachable" : "failed";
    }

    private static string? FromHttpStatus(int status) => status switch
    {
        429 => "is rate limited",
        401 or 403 => "rejected the API key",
        404 => "model not found",
        >= 500 => "has a server error",
        >= 400 => $"rejected the request (HTTP {status})",
        _ => null,
    };

    public static string DefaultModelFor(string providerType, string taskRoute)
    {
        var normalized = providerType.Trim().ToLowerInvariant();
        return normalized switch
        {
            "ollama" => taskRoute == "completion" ? "qwen2.5-coder:1.5b" : "qwen2.5-coder:7b",
            "anthropic" => "claude-sonnet-4-20250514",
            "groq" => "llama-3.3-70b-versatile",
            "gemini" => "gemini-2.5-flash",
            _ => "gpt-4o-mini",
        };
    }

    private static decimal EstimateUsd(string providerType, int promptTokens, int completionTokens)
    {
        if (string.Equals(providerType, "ollama", StringComparison.OrdinalIgnoreCase))
        {
            return 0m;
        }

        return Math.Round((promptTokens * 0.0000005m) + (completionTokens * 0.0000015m), 6);
    }

    [LoggerMessage(
        EventId = 5102,
        Level = LogLevel.Warning,
        Message = "AI route {ProviderType}/{ModelId} failed ({Reason}); trying fallback if available.")]
    private static partial void LogRouteFailed(ILogger logger, string providerType, string modelId, string reason);
}
