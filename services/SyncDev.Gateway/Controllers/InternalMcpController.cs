using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.ServiceDefaults;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Route("api/internal/mcp")]
public sealed class InternalMcpController : ControllerBase
{
    private readonly CoreDbContext _db;
    private readonly ServiceTokenService _tokens;
    private readonly ExecutionGrpc.ExecutionGrpcClient _execution;
    private readonly TimeProvider _time;

    public InternalMcpController(
        CoreDbContext db,
        ServiceTokenService tokens,
        ExecutionGrpc.ExecutionGrpcClient execution,
        TimeProvider time)
    {
        _db = db;
        _tokens = tokens;
        _execution = execution;
        _time = time;
    }

    public sealed record McpRunRequest(string WorkspaceId, string? Language, string? Source, string? Stdin);
    public sealed record McpProposeRequest(string WorkspaceId, string? Path, string? Replacement, string? Rationale);
    public sealed record McpCheckpointRequest(string WorkspaceId, string? Label);

    [HttpGet("rooms/{roomId}")]
    public async Task<IActionResult> GetRoomState(string roomId, [FromQuery] string workspaceId, CancellationToken ct)
    {
        if (!IsAuthorizedServiceCall()) return Unauthorized();
        var room = await FindScopedRoomAsync(roomId, workspaceId, ct);
        if (room is null) return NotFound();

        return Ok(new
        {
            roomId = room.RoomId,
            workspaceId = room.WorkspaceId,
            mode = room.Mode,
            editPolicy = room.EditPolicy,
            aiPolicy = room.AiPolicy,
            language = room.Language,
            revision = room.Revision,
            code = room.Code,
            updatedAt = room.UpdatedAt,
        });
    }

    [HttpGet("rooms/{roomId}/problem")]
    public async Task<IActionResult> GetProblem(string roomId, [FromQuery] string workspaceId, CancellationToken ct)
    {
        if (!IsAuthorizedServiceCall()) return Unauthorized();
        var room = await FindScopedRoomAsync(roomId, workspaceId, ct);
        if (room is null) return NotFound();

        if (!room.ProblemId.HasValue || !Guid.TryParse(workspaceId, out var wsGuid))
        {
            return Ok(new { assigned = false });
        }

        var problem = await _db.Problems.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProblemId == room.ProblemId.Value && p.WorkspaceId == wsGuid, ct);
        if (problem is null)
        {
            return Ok(new { assigned = false });
        }

        var visibleTests = await _db.ProblemTests.AsNoTracking()
            .Where(t => t.ProblemId == problem.ProblemId && !t.IsHidden)
            .OrderBy(t => t.SortOrder)
            .Select(t => new { t.Label, t.Stdin, t.ExpectedOutput })
            .ToListAsync(ct);

        return Ok(new
        {
            assigned = true,
            problemId = problem.ProblemId,
            title = problem.Title,
            descriptionMd = problem.DescriptionMd,
            difficulty = problem.Difficulty,
            defaultLanguage = problem.DefaultLanguage,
            visibleTests,
        });
    }

    [HttpGet("rooms/{roomId}/checkpoints")]
    public async Task<IActionResult> ListCheckpoints(string roomId, [FromQuery] string workspaceId, CancellationToken ct)
    {
        if (!IsAuthorizedServiceCall()) return Unauthorized();
        var room = await FindScopedRoomAsync(roomId, workspaceId, ct);
        if (room is null) return NotFound();

        var events = await _db.RoomEvents.AsNoTracking()
            .Where(e => e.RoomId == roomId && (e.EventType == "checkpoint" || e.EventType == "ai-patch" || e.EventType == "run"))
            .OrderByDescending(e => e.CreatedAt)
            .Take(25)
            .Select(e => new
            {
                e.EventId,
                e.EventType,
                e.Revision,
                e.ActorName,
                e.MetadataJson,
                e.CreatedAt,
            })
            .ToListAsync(ct);

        return Ok(new { checkpoints = events });
    }

    [HttpPost("rooms/{roomId}/run")]
    public async Task<IActionResult> RunCode(string roomId, [FromBody] McpRunRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedServiceCall()) return Unauthorized();
        var room = await FindScopedRoomAsync(roomId, request.WorkspaceId, ct);
        if (room is null) return NotFound();

        var metadata = new Grpc.Core.Metadata
        {
            { "authorization", $"Bearer {_tokens.IssueToken("syncdev-execution")}" },
        };
        var result = await _execution.RunAsync(new RunCodeRequest
        {
            RoomId = roomId,
            Language = string.IsNullOrWhiteSpace(request.Language) ? room.Language : request.Language,
            Source = string.IsNullOrWhiteSpace(request.Source) ? room.Code : request.Source,
            Stdin = request.Stdin ?? string.Empty,
        }, metadata, cancellationToken: ct);

        return Ok(new
        {
            status = result.Status,
            exitCode = result.ExitCode,
            stdout = result.Stdout,
            stderr = result.Stderr,
            timedOut = string.Equals(result.Status, "timeout", StringComparison.OrdinalIgnoreCase),
            durationMs = result.DurationMs,
        });
    }

    [HttpPost("rooms/{roomId}/run-visible-tests")]
    public async Task<IActionResult> RunVisibleTests(string roomId, [FromBody] McpRunRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedServiceCall()) return Unauthorized();
        var room = await FindScopedRoomAsync(roomId, request.WorkspaceId, ct);
        if (room is null) return NotFound();

        var visibleTests = await _db.RoomTests.AsNoTracking()
            .Where(t => t.RoomId == roomId && !t.IsHidden)
            .OrderBy(t => t.TestId)
            .ToListAsync(ct);

        var metadata = new Grpc.Core.Metadata
        {
            { "authorization", $"Bearer {_tokens.IssueToken("syncdev-execution")}" },
        };
        var evalReq = new EvaluateCodeRequest
        {
            RoomId = roomId,
            Language = string.IsNullOrWhiteSpace(request.Language) ? room.Language : request.Language,
            Source = string.IsNullOrWhiteSpace(request.Source) ? room.Code : request.Source,
            Revision = room.Revision,
        };
        foreach (var t in visibleTests)
        {
            evalReq.TestCases.Add(new EvaluationTestCase
            {
                TestId = t.TestId,
                Label = t.Label,
                Stdin = t.Stdin,
                ExpectedOutput = t.ExpectedOutput,
                IsHidden = false,
            });
        }

        var eval = await _execution.EvaluateAsync(evalReq, metadata, cancellationToken: ct);
        return Ok(new
        {
            evaluationId = eval.EvaluationId,
            passed = eval.PassedCount,
            total = eval.TotalCount,
            cases = eval.Results.Select(r => new { r.Label, r.Passed, r.ActualOutputRedacted, r.StderrRedacted }),
        });
    }

    [HttpPost("rooms/{roomId}/propose-edit")]
    public async Task<IActionResult> ProposeEdit(string roomId, [FromBody] McpProposeRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedServiceCall()) return Unauthorized();
        var room = await FindScopedRoomAsync(roomId, request.WorkspaceId, ct);
        if (room is null) return NotFound();

        var proposalId = $"mcp-prop-{Guid.NewGuid():N}";
        _db.RoomEvents.Add(new RoomEventEntity
        {
            RoomId = roomId,
            EventId = $"mcp-{Guid.NewGuid():N}",
            EventType = "mcp-proposal",
            ActorId = "mcp-client",
            ActorName = "MCP Client",
            Revision = room.Revision,
            Code = string.Empty,
            MetadataJson = JsonSerializer.Serialize(new
            {
                proposalId,
                path = request.Path,
                rationale = request.Rationale,
            }),
            CreatedAt = _time.GetUtcNow(),
        });
        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            proposed = true,
            proposalId,
            applied = false,
            baseRevision = room.Revision,
            path = request.Path,
            rationale = request.Rationale,
        });
    }

    [HttpPost("rooms/{roomId}/checkpoints")]
    public async Task<IActionResult> CreateCheckpoint(string roomId, [FromBody] McpCheckpointRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedServiceCall()) return Unauthorized();
        var room = await FindScopedRoomAsync(roomId, request.WorkspaceId, ct);
        if (room is null) return NotFound();

        var eventId = $"mcp-chk-{Guid.NewGuid():N}";
        _db.RoomEvents.Add(new RoomEventEntity
        {
            RoomId = roomId,
            EventId = eventId,
            EventType = "checkpoint",
            ActorId = "mcp-client",
            ActorName = "MCP Client",
            Revision = room.Revision,
            Code = room.Code.Length <= SessionLimits.EventCodeSnapshotMaxLength
                ? room.Code
                : room.Code[..SessionLimits.EventCodeSnapshotMaxLength],
            MetadataJson = JsonSerializer.Serialize(new
            {
                summary = string.IsNullOrWhiteSpace(request.Label) ? "MCP checkpoint" : request.Label.Trim(),
                language = room.Language,
            }),
            CreatedAt = _time.GetUtcNow(),
        });
        await _db.SaveChangesAsync(ct);

        return Ok(new { created = true, eventId, revision = room.Revision });
    }

    private bool IsAuthorizedServiceCall()
    {
        var auth = Request.Headers.Authorization.ToString();
        var bearer = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? auth["Bearer ".Length..].Trim()
            : null;
        return _tokens.TryValidateToken(bearer, "syncdev-gateway", out _, out _);
    }

    private Task<RoomEntity?> FindScopedRoomAsync(string roomId, string workspaceId, CancellationToken ct) =>
        Guid.TryParse(workspaceId, out var wsGuid)
            ? _db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.RoomId == roomId && r.WorkspaceId == wsGuid, ct)
            : Task.FromResult<RoomEntity?>(null);
}
