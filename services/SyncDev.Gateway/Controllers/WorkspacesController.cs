using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Authorize]
[Route("api/workspaces")]
public sealed class WorkspacesController : ControllerBase
{
    private readonly CoreDbContext _db;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly TimeProvider _timeProvider;

    public WorkspacesController(
        CoreDbContext db,
        WorkspaceContextService workspaceContext,
        TimeProvider timeProvider)
    {
        _db = db;
        _workspaceContext = workspaceContext;
        _timeProvider = timeProvider;
    }

    public sealed record CreateWorkspaceRequest(string Name);

    [HttpGet]
    public async Task<IActionResult> ListWorkspaces(CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var now = _timeProvider.GetUtcNow();
        var memberships = await _db.WorkspaceMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId.Value)
            .Include(m => m.Workspace)
            .OrderBy(m => m.Workspace.CreatedAt)
            .ToListAsync(cancellationToken);

        var items = new List<object>(memberships.Count);
        foreach (var m in memberships)
        {
            var activeRooms = await _db.Rooms
                .AsNoTracking()
                .CountAsync(r => r.WorkspaceId == m.WorkspaceId && r.ExpiresAt > now, cancellationToken);
            var problemCount = await _db.Problems
                .IgnoreQueryFilters()
                .AsNoTracking()
                .CountAsync(p => p.WorkspaceId == m.WorkspaceId, cancellationToken);

            items.Add(new
            {
                workspaceId = m.WorkspaceId,
                slug = m.Workspace.Slug,
                name = m.Workspace.Name,
                plan = m.Workspace.Plan,
                role = m.Role,
                quota = PlanCatalog.GetQuota(m.Workspace.Plan),
                usage = new { activeRooms, problemCount },
                createdAt = m.Workspace.CreatedAt,
            });
        }

        return Ok(new { workspaces = items });
    }

    [HttpPost]
    public async Task<IActionResult> CreateWorkspace([FromBody] CreateWorkspaceRequest request, CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return BadRequest(new { message = "Workspace name is required." });
        }

        var workspace = await _workspaceContext.CreateWorkspaceAsync(userId.Value, request.Name, "free", cancellationToken);
        await _workspaceContext.RecordAuditAsync(
            "workspace.created",
            userId.Value.ToString(),
            roomId: null,
            workspace.WorkspaceId,
            HttpContext.TraceIdentifier,
            $"Created workspace '{workspace.Slug}'",
            cancellationToken);
        return Created(
            $"/api/workspaces/{workspace.WorkspaceId}",
            new
            {
                workspaceId = workspace.WorkspaceId,
                slug = workspace.Slug,
                name = workspace.Name,
                plan = workspace.Plan,
                role = "owner",
                quota = PlanCatalog.GetQuota(workspace.Plan),
            });
    }

    [HttpGet("{workspaceId:guid}")]
    public async Task<IActionResult> GetWorkspace(Guid workspaceId, CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null)
        {
            return Forbid();
        }

        var (membership, workspace) = auth.Value;
        var now = _timeProvider.GetUtcNow();
        var activeRooms = await _db.Rooms
            .AsNoTracking()
            .CountAsync(r => r.WorkspaceId == workspaceId && r.ExpiresAt > now, cancellationToken);
        var recentRooms = await _db.Rooms
            .AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.ExpiresAt > now)
            .OrderByDescending(r => r.UpdatedAt)
            .Take(20)
            .Select(r => new
            {
                roomId = r.RoomId,
                mode = r.Mode,
                language = r.Language,
                problemId = r.ProblemId,
                updatedAt = r.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        return Ok(new
        {
            workspaceId = workspace.WorkspaceId,
            slug = workspace.Slug,
            name = workspace.Name,
            plan = workspace.Plan,
            role = membership.Role,
            quota = PlanCatalog.GetQuota(workspace.Plan),
            activeRooms,
            recentRooms,
        });
    }
}
