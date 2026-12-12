using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Authorize]
[Route("api/problems")]
public sealed class ProblemsController : ControllerBase
{
    private readonly CoreDbContext _db;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly TimeProvider _timeProvider;

    public ProblemsController(
        CoreDbContext db,
        WorkspaceContextService workspaceContext,
        TimeProvider timeProvider)
    {
        _db = db;
        _workspaceContext = workspaceContext;
        _timeProvider = timeProvider;
    }

    public sealed record ProblemTestDto(string Label, string? Stdin, string? ExpectedOutput, bool IsHidden);

    public sealed record CreateProblemRequest(
        string Title,
        string? DescriptionMd,
        string? Mode,
        string? DefaultLanguage,
        string? Difficulty,
        string? StarterCode,
        List<ProblemTestDto>? Tests);

    public sealed record LaunchRoomRequest(string? HostName, string? EditPolicy, string? AiPolicy);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid workspaceId, CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        if (workspaceId == Guid.Empty)
        {
            return BadRequest(new { message = "workspaceId query parameter is required." });
        }

        if (await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken) is null)
        {
            return Forbid();
        }

        // Global EF query filter automatically restricts Problems & ProblemTests to _tenantAccessor.CurrentWorkspaceId.
        var problems = await _db.Problems
            .AsNoTracking()
            .OrderByDescending(p => p.UpdatedAt)
            .Select(p => new
            {
                problemId = p.ProblemId,
                workspaceId = p.WorkspaceId,
                slug = p.Slug,
                title = p.Title,
                descriptionMd = p.DescriptionMd,
                mode = p.Mode,
                defaultLanguage = p.DefaultLanguage,
                difficulty = p.Difficulty,
                starterCode = p.StarterCode,
                visibleTestCount = p.Tests.Count(t => !t.IsHidden),
                hiddenTestCount = p.Tests.Count(t => t.IsHidden),
                updatedAt = p.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        return Ok(new { problems });
    }

    [HttpGet("{problemId:guid}")]
    public async Task<IActionResult> GetById(Guid problemId, [FromQuery] Guid workspaceId, CancellationToken cancellationToken)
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

        var canAuthor = PlanCatalog.CanAuthorProblems(auth.Value.Membership.Role);

        var problem = await _db.Problems
            .AsNoTracking()
            .Include(p => p.Tests.OrderBy(t => t.SortOrder))
            .Include(p => p.Files.OrderBy(f => f.SortOrder))
            .FirstOrDefaultAsync(p => p.ProblemId == problemId, cancellationToken);

        if (problem is null)
        {
            return NotFound();
        }

        // Redact hidden test inputs and expected outputs for non-author viewers.
        var tests = problem.Tests
            .Where(t => canAuthor || !t.IsHidden)
            .Select(t => new
            {
                problemTestId = t.ProblemTestId,
                label = t.Label,
                stdin = t.Stdin,
                expectedOutput = t.ExpectedOutput,
                isHidden = t.IsHidden,
            });

        return Ok(new
        {
            problemId = problem.ProblemId,
            workspaceId = problem.WorkspaceId,
            slug = problem.Slug,
            title = problem.Title,
            descriptionMd = problem.DescriptionMd,
            mode = problem.Mode,
            defaultLanguage = problem.DefaultLanguage,
            difficulty = problem.Difficulty,
            starterCode = problem.StarterCode,
            hiddenTestCount = problem.Tests.Count(t => t.IsHidden),
            tests,
            updatedAt = problem.UpdatedAt,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromQuery] Guid workspaceId,
        [FromBody] CreateProblemRequest request,
        CancellationToken cancellationToken)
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
        if (!PlanCatalog.CanAuthorProblems(membership.Role))
        {
            return Forbid();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Title))
        {
            return BadRequest(new { message = "Problem title is required." });
        }

        var quota = PlanCatalog.GetQuota(workspace.Plan);
        var existingCount = await _db.Problems.CountAsync(cancellationToken);
        if (existingCount >= quota.MaxProblems)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = $"Workspace plan '{quota.PlanName}' allows up to {quota.MaxProblems} problems.",
            });
        }

        var incomingTests = request.Tests ?? [];
        if (incomingTests.Count > quota.MaxTestsPerRoom)
        {
            return BadRequest(new { message = $"A problem may define at most {quota.MaxTestsPerRoom} test cases." });
        }

        var mode = RoomPolicies.TryParseRoomMode(request.Mode, out var parsedMode)
            ? parsedMode.ToProtocolString()
            : RoomMode.Interview.ToProtocolString();
        var difficulty = request.Difficulty?.Trim().ToLowerInvariant() switch
        {
            "easy" => "easy",
            "hard" => "hard",
            _ => "medium",
        };
        var language = string.IsNullOrWhiteSpace(request.DefaultLanguage)
            ? "javascript"
            : request.DefaultLanguage.Trim().ToLowerInvariant();
        var starterCode = request.StarterCode ?? string.Empty;
        if (starterCode.Length > SessionLimits.CodeMaxLength)
        {
            return BadRequest(new { message = $"Starter code cannot exceed {SessionLimits.CodeMaxLength} characters." });
        }

        var baseSlug = WorkspaceContextService.Slugify(request.Title);
        var slug = baseSlug;
        var suffix = 1;
        while (await _db.Problems.AnyAsync(p => p.Slug == slug, cancellationToken))
        {
            suffix++;
            slug = $"{baseSlug}-{suffix}";
        }

        var now = _timeProvider.GetUtcNow();
        var problem = new ProblemEntity
        {
            ProblemId = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Slug = slug,
            Title = request.Title.Trim()[..Math.Min(request.Title.Trim().Length, 160)],
            DescriptionMd = request.DescriptionMd?.Trim() ?? string.Empty,
            Mode = mode,
            DefaultLanguage = language.Length > 40 ? language[..40] : language,
            Difficulty = difficulty,
            StarterCode = starterCode,
            CreatedByUserId = userId.Value,
            UpdatedAt = now,
        };

        for (var i = 0; i < incomingTests.Count; i++)
        {
            var test = incomingTests[i];
            if (string.IsNullOrWhiteSpace(test.Label))
            {
                continue;
            }

            var label = test.Label.Trim();
            problem.Tests.Add(new ProblemTestEntity
            {
                ProblemTestId = Guid.NewGuid(),
                ProblemId = problem.ProblemId,
                Label = label.Length > SessionLimits.TestLabelMaxLength ? label[..SessionLimits.TestLabelMaxLength] : label,
                Stdin = (test.Stdin ?? string.Empty).Length > SessionLimits.TestStdinMaxLength
                    ? test.Stdin![..SessionLimits.TestStdinMaxLength]
                    : test.Stdin ?? string.Empty,
                ExpectedOutput = (test.ExpectedOutput ?? string.Empty).Length > SessionLimits.TestExpectedOutputMaxLength
                    ? test.ExpectedOutput![..SessionLimits.TestExpectedOutputMaxLength]
                    : test.ExpectedOutput ?? string.Empty,
                IsHidden = test.IsHidden,
                SortOrder = i,
            });
        }

        _db.Problems.Add(problem);
        await _db.SaveChangesAsync(cancellationToken);

        return Created(
            $"/api/problems/{problem.ProblemId}?workspaceId={workspaceId}",
            new
            {
                problemId = problem.ProblemId,
                workspaceId = problem.WorkspaceId,
                slug = problem.Slug,
                title = problem.Title,
                mode = problem.Mode,
                defaultLanguage = problem.DefaultLanguage,
                difficulty = problem.Difficulty,
                visibleTestCount = problem.Tests.Count(t => !t.IsHidden),
                hiddenTestCount = problem.Tests.Count(t => t.IsHidden),
            });
    }

    [HttpDelete("{problemId:guid}")]
    public async Task<IActionResult> Delete(Guid problemId, [FromQuery] Guid workspaceId, CancellationToken cancellationToken)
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

        if (!PlanCatalog.CanAuthorProblems(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        var problem = await _db.Problems.FirstOrDefaultAsync(p => p.ProblemId == problemId, cancellationToken);
        if (problem is null)
        {
            return NotFound();
        }

        _db.Problems.Remove(problem);
        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("{problemId:guid}/launch-room")]
    public async Task<IActionResult> LaunchRoom(
        Guid problemId,
        [FromQuery] Guid workspaceId,
        [FromBody] LaunchRoomRequest? request,
        CancellationToken cancellationToken)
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
        if (!PlanCatalog.CanAuthorProblems(membership.Role))
        {
            return Forbid();
        }

        var problem = await _db.Problems
            .AsNoTracking()
            .Include(p => p.Tests.OrderBy(t => t.SortOrder))
            .FirstOrDefaultAsync(p => p.ProblemId == problemId, cancellationToken);

        if (problem is null)
        {
            return NotFound(new { message = "Problem not found in workspace." });
        }

        var now = _timeProvider.GetUtcNow();
        var quota = PlanCatalog.GetQuota(workspace.Plan);
        var activeRooms = await _db.Rooms
            .CountAsync(r => r.WorkspaceId == workspaceId && r.ExpiresAt > now, cancellationToken);

        if (activeRooms >= quota.MaxActiveRooms)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = $"Workspace plan '{quota.PlanName}' allows up to {quota.MaxActiveRooms} active rooms.",
            });
        }

        var hostName = string.IsNullOrWhiteSpace(request?.HostName)
            ? User.Identity?.Name ?? "Host"
            : request.HostName.Trim();
        if (hostName.Length > SessionLimits.UsernameMaxLength)
        {
            hostName = hostName[..SessionLimits.UsernameMaxLength];
        }

        var roomId = $"{problem.Slug[..Math.Min(problem.Slug.Length, 32)]}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}";
        var hostKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var clientId = $"host-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}";
        var clientToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        _ = RoomPolicies.TryParseRoomMode(problem.Mode, out var mode);
        _ = RoomPolicies.TryParseEditPolicy(request?.EditPolicy, out var editPolicy);
        var aiPolicy = RoomPolicies.TryParseAiPolicy(request?.AiPolicy, out var parsedAi)
            ? parsedAi
            : RoomPolicies.DefaultAiPolicyForMode(mode);
        var revision = $"seed-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

        var room = new RoomEntity
        {
            RoomId = roomId,
            WorkspaceId = workspaceId,
            ProblemId = problem.ProblemId,
            CreatedByUserId = userId.Value,
            Code = problem.StarterCode,
            Revision = string.IsNullOrEmpty(problem.StarterCode) ? string.Empty : revision,
            AuthorId = clientId,
            HostKeyHash = SecretHasher.Hash(hostKey),
            Mode = mode.ToProtocolString(),
            EditPolicy = editPolicy.ToProtocolString(),
            AiPolicy = aiPolicy.ToProtocolString(),
            Language = problem.DefaultLanguage,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now.AddDays(SessionLimits.RoomRetentionDays),
        };

        var hostClient = new RoomClientEntity
        {
            RoomId = roomId,
            ClientId = clientId,
            Username = hostName,
            Role = "host",
            TokenHash = SecretHasher.Hash(clientToken),
            SeenAt = now,
        };

        _db.Rooms.Add(room);
        _db.RoomClients.Add(hostClient);

        foreach (var test in problem.Tests.Take(quota.MaxTestsPerRoom))
        {
            _db.RoomTests.Add(new RoomTestEntity
            {
                RoomId = roomId,
                TestId = $"pt-{test.ProblemTestId:N}"[..32],
                Label = test.Label,
                Stdin = test.Stdin,
                ExpectedOutput = test.ExpectedOutput,
                IsHidden = test.IsHidden,
                CreatedBy = clientId,
                CreatedAt = now,
            });
        }

        if (!string.IsNullOrEmpty(problem.StarterCode))
        {
            var snapshot = problem.StarterCode.Length > SessionLimits.EventCodeSnapshotMaxLength
                ? problem.StarterCode[..SessionLimits.EventCodeSnapshotMaxLength]
                : problem.StarterCode;

            _db.RoomEvents.Add(new RoomEventEntity
            {
                EventId = revision,
                RoomId = roomId,
                EventType = "checkpoint",
                Revision = revision,
                ActorId = clientId,
                ActorName = hostName,
                Code = snapshot,
                MetadataJson = JsonSerializer.Serialize(new
                {
                    label = $"Problem: {problem.Title}"[..Math.Min($"Problem: {problem.Title}".Length, 80)],
                    summary = "Seeded starter code and evaluation suite from problem library.",
                }),
                CreatedAt = now,
            });
        }

        await _db.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            roomId,
            hostKey,
            clientId,
            clientToken,
            username = hostName,
            mode = room.Mode,
            language = room.Language,
            problemId = problem.ProblemId,
            problemTitle = problem.Title,
            workspaceId,
        });
    }
}
