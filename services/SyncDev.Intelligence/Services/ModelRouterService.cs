using System.Diagnostics;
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
            targets.Add(new ProviderTarget(
                "builtin-ollama",
                "ollama",
                defaultOllamaUrl,
                string.Empty,
                DefaultModelFor("ollama", taskRoute),
                true));
        }

        if (targets.Count == 0)
        {
            if (localOnly)
            {
                throw new InvalidOperationException("Local-models-only policy is active, and no local Ollama provider is available.");
            }

            throw new InvalidOperationException("No AI provider route is configured for this workspace.");
        }

        Exception? lastError = null;
        foreach (var target in targets)
        {
            using var activity = ActivitySource.StartActivity($"ai.{workflow}", ActivityKind.Client);
            activity?.SetTag("gen_ai.system", target.ProviderType);
            activity?.SetTag("gen_ai.request.model", target.ModelId);
            activity?.SetTag("syncdev.room_id", roomId);
            activity?.SetTag("syncdev.ai.prompt_version", promptVersion);

            try
            {
                var completion = await _adapter.CompleteAsync(target, systemPrompt, userPrompt, cancellationToken);
                activity?.SetTag("gen_ai.usage.input_tokens", completion.PromptTokens);
                activity?.SetTag("gen_ai.usage.output_tokens", completion.CompletionTokens);

                var aiRunId = Guid.NewGuid();
                _db.AiRuns.Add(new AiRunEntity
                {
                    AiRunId = aiRunId,
                    RoomId = roomId,
                    WorkspaceId = effectiveWorkspace,
                    Workflow = workflow,
                    CallerRole = callerRole,
                    ModelUsed = $"{completion.ProviderType}/{completion.ModelUsed}",
                    PromptVersion = promptVersion,
                    Status = "completed",
                    PromptTokens = completion.PromptTokens,
                    CompletionTokens = completion.CompletionTokens,
                    CreatedAt = now,
                    CompletedAt = _timeProvider.GetUtcNow(),
                });

                _db.UsageLedger.Add(new UsageLedgerEntity
                {
                    UsageId = Guid.NewGuid(),
                    WorkspaceId = effectiveWorkspace,
                    RoomId = roomId,
                    AiRunId = aiRunId,
                    ProviderType = completion.ProviderType,
                    ModelId = completion.ModelUsed,
                    PromptTokens = completion.PromptTokens,
                    CompletionTokens = completion.CompletionTokens,
                    EstimatedUsd = EstimateUsd(completion.ProviderType, completion.PromptTokens, completion.CompletionTokens),
                    CreatedAt = _timeProvider.GetUtcNow(),
                });

                await _db.SaveChangesAsync(cancellationToken);
                return (completion, aiRunId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                LogRouteFailed(_logger, target.ProviderType, target.ModelId, ex.GetType().Name);
            }
        }

        throw new InvalidOperationException(
            $"All configured AI routes failed ({lastError?.GetType().Name ?? "Unknown"}).",
            lastError);
    }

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
        Message = "AI route {ProviderType}/{ModelId} failed ({ExceptionType}); trying fallback if available.")]
    private static partial void LogRouteFailed(ILogger logger, string providerType, string modelId, string exceptionType);
}
