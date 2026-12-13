using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;

namespace SyncDev.Intelligence.Services;

public sealed class AiRunWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AiRunWorker> _logger;
    private readonly TimeProvider _timeProvider;

    private static readonly ActivitySource RunActivitySource = new("SyncDev.Intelligence");

    private const int LeaseSeconds = 30;
    private const int LeaseRenewalIntervalSeconds = 10; // Renew lease every 10s (well before 30s expiry)
    private const int MaxResumeAttempts = 2;
    private const int PollIntervalSeconds = 5;

    // LoggerMessage delegates for structured logging (CA1848)
    private static readonly Action<ILogger, Guid, string, string, Exception?> LogStartingRun =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Information,
            new EventId(1, "StartingRun"),
            "Starting run {RunId} for room {RoomId}, workflow {Workflow}");

    private static readonly Action<ILogger, Guid, int, Exception?> LogRecoveredRun =
        LoggerMessage.Define<Guid, int>(
            LogLevel.Information,
            new EventId(2, "RecoveredRun"),
            "Run {RunId} recovered, attempt {Attempt}");

    private static readonly Action<ILogger, Guid, Exception?> LogRunFailedMaxResumes =
        LoggerMessage.Define<Guid>(
            LogLevel.Warning,
            new EventId(3, "RunFailedMaxResumes"),
            "Run {RunId} exceeded max resume attempts, marked failed");

    private static readonly Action<ILogger, Guid, Exception?> LogRunCancelled =
        LoggerMessage.Define<Guid>(
            LogLevel.Information,
            new EventId(4, "RunCancelled"),
            "Run {RunId} was cancelled, stopping execution");

    private static readonly Action<ILogger, Guid, string, Exception?> LogRunCompleted =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(5, "RunCompleted"),
            "Run {RunId} completed with status {Status}");

    private static readonly Action<ILogger, string, Exception?> LogNoWorkflowImplementation =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(6, "NoWorkflowImplementation"),
            "No workflow implementation registered for '{Workflow}', marking run failed");

    private static readonly Action<ILogger, Exception?> LogProcessingError =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(7, "ProcessingError"),
            "Error processing AI runs");

    private static readonly Action<ILogger, Guid, Exception?> LogRunExecutionError =
        LoggerMessage.Define<Guid>(
            LogLevel.Error,
            new EventId(8, "RunExecutionError"),
            "Error executing run {RunId}");

    private static readonly Action<ILogger, Guid, Exception?> LogLeaseRenewed =
        LoggerMessage.Define<Guid>(
            LogLevel.Debug,
            new EventId(9, "LeaseRenewed"),
            "Renewed lease for run {RunId}");

    private static readonly Action<ILogger, Guid, Exception?> LogCancellationDetected =
        LoggerMessage.Define<Guid>(
            LogLevel.Information,
            new EventId(10, "CancellationDetected"),
            "Run {RunId} was cancelled externally, aborting workflow");

    private static readonly Action<ILogger, Guid, Exception?> LogLeaseRenewalError =
        LoggerMessage.Define<Guid>(
            LogLevel.Error,
            new EventId(11, "LeaseRenewalError"),
            "Error renewing lease for run {RunId}");

    private static readonly Action<ILogger, Guid, Exception?> LogCancellationCheckError =
        LoggerMessage.Define<Guid>(
            LogLevel.Error,
            new EventId(12, "CancellationCheckError"),
            "Error checking cancellation for run {RunId}");

    public AiRunWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<AiRunWorker> logger,
        TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessQueuedRunsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                LogProcessingError(_logger, ex);
            }

            await Task.Delay(TimeSpan.FromSeconds(PollIntervalSeconds), stoppingToken);
        }
    }

    public Task ProcessNextRunAsync(CancellationToken ct) => ProcessQueuedRunsAsync(ct);

    private async Task ProcessQueuedRunsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();

        // 1. Recover runs with expired leases on EVERY poll (not just startup)
        await RecoverExpiredLeasesAsync(db, ct);

        // 2. Atomically claim one queued run using UPDATE ... FOR UPDATE SKIP LOCKED RETURNING
        var claimedRunId = await ClaimNextQueuedRunAsync(db, ct);
        if (claimedRunId == Guid.Empty)
        {
            return; // No queued runs
        }

        // 3. Load the claimed run (now tracked by EF)
        var run = await db.AiRuns.FirstAsync(r => r.AiRunId == claimedRunId, ct);

        LogStartingRun(_logger, run.AiRunId, run.RoomId, run.Workflow, null);

        // 4. Check if run was cancelled before we start
        if (run.Status == "cancelled")
        {
            LogRunCancelled(_logger, run.AiRunId, null);
            return;
        }

        // 5. Resolve workflow implementation by name
        IEnumerable<IAiRunWorkflow> workflows;
        try
        {
            workflows = scope.ServiceProvider.GetServices<IAiRunWorkflow>();
        }
        catch (Exception ex)
        {
            LogProcessingError(_logger, ex);
            await MarkRunFailedAsync(db, run, "Workflow resolution error", ct);
            return;
        }

        var workflow = workflows.FirstOrDefault(w => string.Equals(w.Name, run.Workflow, StringComparison.OrdinalIgnoreCase));
        if (workflow is null)
        {
            LogNoWorkflowImplementation(_logger, run.Workflow, null);
            await MarkRunFailedAsync(db, run, $"Workflow '{run.Workflow}' not implemented", ct);
            return;
        }

        // 6. Execute workflow with OTel span, independent scoped lease renewal and cancellation checking
        using var activity = RunActivitySource.StartActivity($"ai.run.{run.Workflow}");
        activity?.SetTag("gen_ai.operation.name", "agent_workflow");
        activity?.SetTag("gen_ai.workflow", run.Workflow);
        activity?.SetTag("gen_ai.run.id", run.AiRunId.ToString());
        activity?.SetTag("gen_ai.room.id", run.RoomId);

        using var workflowCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var leaseRenewalTask = RunLeaseRenewalAsync(run.AiRunId, workflowCts.Token);
        var cancellationCheckTask = RunCancellationCheckAsync(run.AiRunId, workflowCts, workflowCts.Token);

        try
        {
            await workflow.ExecuteAsync(run, workflowCts.Token);

            // 7. Reload run to check for external cancellation during execution
            await db.Entry(run).ReloadAsync(ct);
            if (run.Status == "cancelled")
            {
                activity?.SetTag("gen_ai.run.status", "cancelled");
                LogRunCancelled(_logger, run.AiRunId, null);
                return;
            }

            // 8. If workflow didn't set a terminal status, mark completed
            if (run.Status == "running")
            {
                run.Status = "completed";
                run.CompletedAt = _timeProvider.GetUtcNow();
                run.LeaseExpiresAt = null;
                await db.SaveChangesAsync(ct);
            }

            activity?.SetTag("gen_ai.request.model", run.ModelUsed);
            activity?.SetTag("gen_ai.usage.input_tokens", run.PromptTokens);
            activity?.SetTag("gen_ai.usage.output_tokens", run.CompletionTokens);
            activity?.SetTag("gen_ai.run.status", run.Status);
            LogRunCompleted(_logger, run.AiRunId, run.Status, null);
        }
        catch (OperationCanceledException) when (workflowCts.Token.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Workflow was cancelled due to external cancellation or lease expiry - already handled
            LogRunCancelled(_logger, run.AiRunId, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host shutdown, don't mark as failed
            throw;
        }
        catch (Exception ex)
        {
            LogRunExecutionError(_logger, run.AiRunId, ex);
            await MarkRunFailedAsync(db, run, ex.Message, ct);
        }
        finally
        {
            // Stop background tasks
            workflowCts.Cancel();
            try
            {
                await Task.WhenAll(leaseRenewalTask, cancellationCheckTask);
            }
            catch (OperationCanceledException)
            {
                // Expected when we cancel the token
            }
        }
    }

    internal async Task<Guid> ClaimNextQueuedRunAsync(IntelligenceDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
        {
            var next = await db.AiRuns
                .Where(r => r.Status == "queued")
                .OrderBy(r => r.CreatedAt)
                .FirstOrDefaultAsync(ct);
            if (next is null)
            {
                return Guid.Empty;
            }

            next.Status = "running";
            next.LeaseExpiresAt = _timeProvider.GetUtcNow().AddSeconds(LeaseSeconds);
            // Do not reset ResumeAttempts here - only brand-new runs start at 0 (default)
            await db.SaveChangesAsync(ct);
            return next.AiRunId;
        }

        // Atomic claim: UPDATE ... FOR UPDATE SKIP LOCKED RETURNING ai_run_id wrapped in EF execution strategy.
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var leaseExpires = _timeProvider.GetUtcNow().AddSeconds(LeaseSeconds);
            const string sql = """
                UPDATE "ai"."ai_runs"
                SET "status" = 'running',
                    "lease_expires_at" = @leaseExpires
                WHERE "ai_run_id" = (
                    SELECT "ai_run_id"
                    FROM "ai"."ai_runs"
                    WHERE "status" = 'queued'
                    ORDER BY "created_at"
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED
                )
                RETURNING "ai_run_id";
                """;

            // Use a new raw ADO.NET connection to avoid EF Core ambient transaction conflicts and connection sharing
            var connectionString = db.Database.GetConnectionString();
            await using var conn = new Npgsql.NpgsqlConnection(connectionString);
            await conn.OpenAsync(ct);

            try
            {
                await using var transaction = await conn.BeginTransactionAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = transaction;
                cmd.CommandText = sql;
                var p = cmd.CreateParameter();
                p.ParameterName = "leaseExpires";
                p.Value = leaseExpires;
                cmd.Parameters.Add(p);

                var result = await cmd.ExecuteScalarAsync(ct);
                await transaction.CommitAsync(ct);

                return result is Guid guid ? guid : Guid.Empty;
            }
            catch
            {
                // Transaction will be rolled back on disposal
                throw;
            }
        });
    }

    private async Task RunLeaseRenewalAsync(Guid runId, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(LeaseRenewalIntervalSeconds), ct);

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
                var run = await db.AiRuns.FirstOrDefaultAsync(r => r.AiRunId == runId, ct);
                if (run is null || run.Status != "running")
                {
                    return;
                }

                run.LeaseExpiresAt = _timeProvider.GetUtcNow().AddSeconds(LeaseSeconds);
                await db.SaveChangesAsync(ct);
                LogLeaseRenewed(_logger, runId, null);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when cancelled
        }
        catch (Exception ex)
        {
            LogLeaseRenewalError(_logger, runId, ex);
        }
    }

    private async Task RunCancellationCheckAsync(Guid runId, CancellationTokenSource workflowCts, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(LeaseRenewalIntervalSeconds), ct);

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
                var status = await db.AiRuns
                    .AsNoTracking()
                    .Where(r => r.AiRunId == runId)
                    .Select(r => r.Status)
                    .FirstOrDefaultAsync(ct);

                if (status == "cancelled")
                {
                    LogCancellationDetected(_logger, runId, null);
                    workflowCts.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when cancelled
        }
        catch (Exception ex)
        {
            LogCancellationCheckError(_logger, runId, ex);
        }
    }

    internal async Task RecoverExpiredLeasesAsync(IntelligenceDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
        {
            await RecoverExpiredLeasesCoreAsync(db, ct);
            return;
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await RecoverExpiredLeasesCoreAsync(db, ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });
    }

    private async Task RecoverExpiredLeasesCoreAsync(IntelligenceDbContext db, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var expiredRuns = await db.AiRuns
            .Where(r => r.Status == "running" && r.LeaseExpiresAt != null && r.LeaseExpiresAt < now)
            .ToListAsync(ct);

        foreach (var run in expiredRuns)
        {
            if (run.ResumeAttempts >= MaxResumeAttempts)
            {
                run.Status = "failed";
                run.CompletedAt = now;
                run.LeaseExpiresAt = null;
                LogRunFailedMaxResumes(_logger, run.AiRunId, null);
            }
            else
            {
                run.Status = "queued";
                run.ResumeAttempts++;
                run.LeaseExpiresAt = null;
                LogRecoveredRun(_logger, run.AiRunId, run.ResumeAttempts, null);
            }
        }

        if (expiredRuns.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    internal async Task MarkRunFailedAsync(IntelligenceDbContext db, AiRunEntity run, string error, CancellationToken ct)
    {
        // Reload to avoid overwriting a concurrent cancellation
        await db.Entry(run).ReloadAsync(ct);
        if (run.Status == "cancelled")
        {
            LogRunCancelled(_logger, run.AiRunId, null);
            return;
        }

        run.Status = "failed";
        run.CompletedAt = _timeProvider.GetUtcNow();
        run.LeaseExpiresAt = null;
        // Optionally record error in a step or properties
        await db.SaveChangesAsync(ct);
        LogRunCompleted(_logger, run.AiRunId, "failed", null);
    }
}