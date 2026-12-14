using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
public sealed class GrowthAndOpsController : ControllerBase
{
    private readonly CoreDbContext _db;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly TimeProvider _time;
    private readonly IConfiguration _config;

    public GrowthAndOpsController(
        CoreDbContext db,
        WorkspaceContextService workspaceContext,
        TimeProvider time,
        IConfiguration config)
    {
        _db = db;
        _workspaceContext = workspaceContext;
        _time = time;
        _config = config;
    }

    public sealed record CreateTrainingPathRequest(string Title, string? Description, List<Guid>? ProblemIds);

    [HttpGet("/status")]
    [AllowAnonymous]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var dbOk = await _db.Database.CanConnectAsync(ct);
        var maintenance = _config.GetValue<bool>("Maintenance:ReadOnly");
        return Ok(new
        {
            service = "SyncDev.Gateway",
            status = dbOk ? (maintenance ? "maintenance" : "operational") : "degraded",
            readOnlyMaintenance = maintenance,
            timestampUtc = _time.GetUtcNow(),
        });
    }

    [HttpGet("api/workspaces/{workspaceId}/training-paths")]
    [Authorize]
    public async Task<IActionResult> ListTrainingPaths(Guid workspaceId, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();
        var access = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, ct);
        if (access is null) return Forbid();

        var paths = await _db.TrainingPaths.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(ct);
        return Ok(new { trainingPaths = paths });
    }

    [HttpPost("api/workspaces/{workspaceId}/training-paths")]
    [Authorize]
    public async Task<IActionResult> CreateTrainingPath(Guid workspaceId, [FromBody] CreateTrainingPathRequest request, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();
        var access = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, ct);
        if (access is null) return Forbid();

        var title = (request.Title ?? string.Empty).Trim();
        if (title.Length is < 2 or > 120)
        {
            return BadRequest(new { message = "Title must be 2-120 characters." });
        }

        var entity = new TrainingPathEntity
        {
            TrainingPathId = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Title = title,
            Description = (request.Description ?? string.Empty).Trim(),
            ProblemIdsJson = JsonSerializer.Serialize(request.ProblemIds ?? []),
            CreatedByUserId = userId.Value,
            CreatedAt = _time.GetUtcNow(),
        };
        _db.TrainingPaths.Add(entity);
        await _db.SaveChangesAsync(ct);
        return Ok(entity);
    }

    [HttpGet("api/workspaces/{workspaceId}/analytics")]
    [Authorize]
    public async Task<IActionResult> GetWorkspaceAnalytics(Guid workspaceId, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();
        var access = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, ct);
        if (access is null) return Forbid();

        var rooms = await _db.Rooms.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId)
            .Select(r => new { r.RoomId, r.Mode, r.Language })
            .ToListAsync(ct);
        var roomIds = rooms.Select(r => r.RoomId).ToList();
        var scorecards = await _db.Scorecards.AsNoTracking()
            .Where(s => roomIds.Contains(s.RoomId))
            .Select(s => s.Recommendation)
            .ToListAsync(ct);
        var meters = await _db.UsageMeters.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId)
            .OrderByDescending(m => m.DateUtc)
            .Take(30)
            .ToListAsync(ct);

        return Ok(new
        {
            workspaceId,
            plan = access.Value.Workspace.Plan,
            totalRooms = rooms.Count,
            roomsByMode = rooms.GroupBy(r => r.Mode).ToDictionary(g => g.Key, g => g.Count()),
            scorecardsCount = scorecards.Count,
            recommendations = scorecards.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count()),
            usage30Days = new
            {
                executions = meters.Sum(m => m.ExecutionCount),
                executionDurationMs = meters.Sum(m => m.ExecutionDurationMs),
                aiRuns = meters.Sum(m => m.AiRunCount),
                evaluations = meters.Sum(m => m.EvaluationCount),
            },
        });
    }

    [HttpGet("api/workspaces/{workspaceId}/admin/overview")]
    [Authorize]
    public async Task<IActionResult> GetAdminOverview(Guid workspaceId, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();
        var access = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, ct);
        if (access is null || access.Value.Membership.Role is not ("owner" or "admin"))
        {
            return Forbid();
        }

        var meters = await _db.UsageMeters.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId)
            .OrderByDescending(m => m.DateUtc)
            .Take(30)
            .ToListAsync(ct);

        var outboxPending = await _db.OutboxMessages.AsNoTracking().CountAsync(o => o.ProcessedAtUtc == null, ct);
        var aiRunCostUsd = meters.Sum(m => m.AiRunCount) * _config.GetValue("AI:CostPerRunFallbackUsd", 0.002m);
        var sandboxCostUsd = meters.Sum(m => m.ExecutionDurationMs) / 1000m * _config.GetValue("Sandbox:CostPerSecondUsd", 0.0001m);

        return Ok(new
        {
            workspaceId,
            plan = access.Value.Workspace.Plan,
            outboxPendingCount = outboxPending,
            meters,
            estimatedCostUsd = new
            {
                aiRuns = aiRunCostUsd,
                sandbox = sandboxCostUsd,
                total = aiRunCostUsd + sandboxCostUsd,
            },
        });
    }

    [HttpGet("api/users/me/portfolio")]
    [Authorize]
    public async Task<IActionResult> GetMyPortfolio(CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();

        var memberships = await _db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == userId.Value)
            .Select(m => m.WorkspaceId)
            .ToListAsync(ct);
        var problemsCount = await _db.Problems.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(p => memberships.Contains(p.WorkspaceId), ct);
        var pathsCount = await _db.TrainingPaths.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(p => memberships.Contains(p.WorkspaceId), ct);

        return Ok(new
        {
            userId = userId.Value,
            workspacesCount = memberships.Count,
            problemsAvailable = problemsCount,
            trainingPathsAvailable = pathsCount,
        });
    }

    [HttpGet("api/workspaces/{workspaceId}/export")]
    [Authorize]
    public async Task<IActionResult> ExportWorkspace(Guid workspaceId, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();
        var access = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, ct);
        if (access is null || access.Value.Membership.Role is not ("owner" or "admin"))
        {
            return Forbid();
        }

        var problems = await _db.Problems.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId)
            .Select(p => new { p.ProblemId, p.Title, p.Mode, p.Difficulty, p.DefaultLanguage, p.UpdatedAt })
            .ToListAsync(ct);
        var rooms = await _db.Rooms.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId)
            .Select(r => new { r.RoomId, r.Mode, r.Language, r.CreatedAt, r.UpdatedAt })
            .ToListAsync(ct);
        var paths = await _db.TrainingPaths.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId)
            .ToListAsync(ct);

        return Ok(new
        {
            exportedAtUtc = _time.GetUtcNow(),
            workspace = new { access.Value.Workspace.WorkspaceId, access.Value.Workspace.Name, access.Value.Workspace.Plan },
            problems,
            rooms,
            trainingPaths = paths,
        });
    }

    [HttpDelete("api/workspaces/{workspaceId}")]
    [Authorize]
    public async Task<IActionResult> DeleteWorkspace(Guid workspaceId, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();
        var access = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, ct);
        if (access is null || !string.Equals(access.Value.Membership.Role, "owner", StringComparison.OrdinalIgnoreCase))
        {
            return Forbid();
        }

        _db.Workspaces.Remove(access.Value.Workspace);
        await _db.SaveChangesAsync(ct);
        return Ok(new { deleted = true, workspaceId });
    }
}
