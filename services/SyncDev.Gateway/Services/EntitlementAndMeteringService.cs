using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;

namespace SyncDev.Gateway.Services;

public sealed record EntitlementCheckResult(bool Allowed, string? Reason, PlanQuota Quota);

public interface IEntitlementService
{
    Task<EntitlementCheckResult> CheckExecutionAllowedAsync(Guid workspaceId, CancellationToken ct);
    IDisposable? TryAcquireExecutionSlot(Guid workspaceId, PlanQuota quota);
    Task<EntitlementCheckResult> CheckAiRunAllowedAsync(Guid workspaceId, CancellationToken ct);
    Task RecordExecutionUsageAsync(Guid workspaceId, long durationMs, bool isEvaluation, CancellationToken ct);
    Task RecordAiRunUsageAsync(Guid workspaceId, CancellationToken ct);
}

public sealed class PlanCatalogEntitlementService : IEntitlementService
{
    private static readonly ConcurrentDictionary<Guid, int> ActiveExecutions = new();

    private readonly CoreDbContext _db;
    private readonly TimeProvider _time;

    public PlanCatalogEntitlementService(CoreDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    public async Task<EntitlementCheckResult> CheckExecutionAllowedAsync(Guid workspaceId, CancellationToken ct)
    {
        var ws = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.WorkspaceId == workspaceId, ct);
        var quota = PlanCatalog.GetQuota(ws?.Plan);
        var today = _time.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var meter = await _db.UsageMeters.AsNoTracking().FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.DateUtc == today, ct);
        if (meter is not null && meter.ExecutionDurationMs >= quota.MaxDailyExecutionSeconds * 1000L)
        {
            return new EntitlementCheckResult(false, $"Daily execution quota exceeded for {quota.PlanName} plan.", quota);
        }

        return new EntitlementCheckResult(true, null, quota);
    }

    public IDisposable? TryAcquireExecutionSlot(Guid workspaceId, PlanQuota quota)
    {
        var next = ActiveExecutions.AddOrUpdate(workspaceId, 1, (_, cur) => cur + 1);
        if (next > quota.MaxConcurrentExecutions)
        {
            ActiveExecutions.AddOrUpdate(workspaceId, 0, (_, cur) => Math.Max(0, cur - 1));
            return null;
        }

        return new ExecutionSlotLease(workspaceId);
    }

    public async Task<EntitlementCheckResult> CheckAiRunAllowedAsync(Guid workspaceId, CancellationToken ct)
    {
        var ws = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.WorkspaceId == workspaceId, ct);
        var quota = PlanCatalog.GetQuota(ws?.Plan);
        var today = _time.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var meter = await _db.UsageMeters.AsNoTracking().FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.DateUtc == today, ct);
        if (meter is not null && meter.AiRunCount >= quota.MaxDailyAiRuns)
        {
            return new EntitlementCheckResult(false, $"Daily AI run quota ({quota.MaxDailyAiRuns}) exceeded for {quota.PlanName} plan.", quota);
        }

        return new EntitlementCheckResult(true, null, quota);
    }

    public async Task RecordExecutionUsageAsync(Guid workspaceId, long durationMs, bool isEvaluation, CancellationToken ct)
    {
        var meter = await GetOrCreateTodayMeterAsync(workspaceId, ct);
        meter.ExecutionCount++;
        meter.ExecutionDurationMs += Math.Max(0, durationMs);
        if (isEvaluation) meter.EvaluationCount++;
        meter.UpdatedAt = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct);
    }

    public async Task RecordAiRunUsageAsync(Guid workspaceId, CancellationToken ct)
    {
        var meter = await GetOrCreateTodayMeterAsync(workspaceId, ct);
        meter.AiRunCount++;
        meter.UpdatedAt = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct);
    }

    private async Task<UsageMeterEntity> GetOrCreateTodayMeterAsync(Guid workspaceId, CancellationToken ct)
    {
        var today = _time.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var meter = await _db.UsageMeters.FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.DateUtc == today, ct);
        if (meter is null)
        {
            meter = new UsageMeterEntity
            {
                UsageMeterId = Guid.NewGuid(),
                WorkspaceId = workspaceId,
                DateUtc = today,
                UpdatedAt = _time.GetUtcNow(),
            };
            _db.UsageMeters.Add(meter);
        }
        return meter;
    }

    private sealed class ExecutionSlotLease(Guid workspaceId) : IDisposable
    {
        public void Dispose() =>
            ActiveExecutions.AddOrUpdate(workspaceId, 0, (_, cur) => Math.Max(0, cur - 1));
    }
}
