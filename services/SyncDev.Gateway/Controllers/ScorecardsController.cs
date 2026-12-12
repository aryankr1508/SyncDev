using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Route("api/rooms/{roomId}")]
public sealed class ScorecardsController : ControllerBase
{
    private readonly CoreDbContext _db;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly TimeProvider _timeProvider;

    public ScorecardsController(
        CoreDbContext db,
        WorkspaceContextService workspaceContext,
        TimeProvider timeProvider)
    {
        _db = db;
        _workspaceContext = workspaceContext;
        _timeProvider = timeProvider;
    }

    public sealed record UpsertScorecardRequest(
        string? HostKey,
        string? AuthorName,
        string? Recommendation,
        int CorrectnessScore,
        int ProblemSolvingScore,
        int CommunicationScore,
        int CodeQualityScore,
        string? Summary,
        List<string>? CitedEventIds,
        bool SignedOff);

    public sealed record CreateReportShareRequest(string? HostKey, int? TtlHours);

    private string? ResolveHostKey(string? bodyHostKey)
    {
        if (!string.IsNullOrWhiteSpace(bodyHostKey))
        {
            return bodyHostKey.Trim();
        }

        if (Request.Headers.TryGetValue("x-syncdev-host-key", out var headerVal)
            && !string.IsNullOrWhiteSpace(headerVal.ToString()))
        {
            return headerVal.ToString().Trim();
        }

        // Never read hostKey from URL query strings to prevent exposure in access logs and Referer headers.
        return null;
    }

    [HttpGet("scorecard")]
    public async Task<IActionResult> GetScorecard(
        string roomId,
        CancellationToken cancellationToken)
    {
        var room = await _db.Rooms
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RoomId == roomId, cancellationToken);
        if (room is null)
        {
            return NotFound(new { message = "Room not found." });
        }

        var userId = WorkspaceContextService.TryGetUserId(User);
        if (!await _workspaceContext.IsRoomHostAsync(room, ResolveHostKey(null), userId, cancellationToken))
        {
            return Unauthorized(new { message = "Host key or workspace host sign-in required." });
        }

        var scorecard = await _db.Scorecards
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.RoomId == roomId, cancellationToken);

        return Ok(new { scorecard = scorecard is null ? null : MapScorecard(scorecard) });
    }

    [HttpPut("scorecard")]
    public async Task<IActionResult> UpsertScorecard(
        string roomId,
        [FromBody] UpsertScorecardRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new { message = "Scorecard payload is required." });
        }

        var room = await _db.Rooms
            .FirstOrDefaultAsync(r => r.RoomId == roomId, cancellationToken);
        if (room is null)
        {
            return NotFound(new { message = "Room not found." });
        }

        var userId = WorkspaceContextService.TryGetUserId(User);
        if (!await _workspaceContext.IsRoomHostAsync(room, ResolveHostKey(request.HostKey), userId, cancellationToken))
        {
            return Unauthorized(new { message = "Host key or workspace host sign-in required." });
        }

        var now = _timeProvider.GetUtcNow();
        var recommendation = request.Recommendation?.Trim().ToLowerInvariant() switch
        {
            "strong-yes" => "strong-yes",
            "yes" => "yes",
            "mixed" => "mixed",
            "no" => "no",
            _ => "yes",
        };

        var citedIds = (request.CitedEventIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(25)
            .ToList();

        var authorName = string.IsNullOrWhiteSpace(request.AuthorName)
            ? User.Identity?.Name ?? "Host"
            : request.AuthorName.Trim();
        if (authorName.Length > 64)
        {
            authorName = authorName[..64];
        }

        var summary = request.Summary?.Trim() ?? string.Empty;
        if (summary.Length > 20_000)
        {
            summary = summary[..20_000];
        }

        var scorecard = await _db.Scorecards.FirstOrDefaultAsync(s => s.RoomId == roomId, cancellationToken);
        if (scorecard is null)
        {
            scorecard = new ScorecardEntity
            {
                ScorecardId = Guid.NewGuid(),
                RoomId = roomId,
                WorkspaceId = room.WorkspaceId,
            };
            _db.Scorecards.Add(scorecard);
        }

        scorecard.AuthorUserId = userId;
        scorecard.AuthorName = authorName;
        scorecard.Recommendation = recommendation;
        scorecard.CorrectnessScore = Math.Clamp(request.CorrectnessScore, 1, 5);
        scorecard.ProblemSolvingScore = Math.Clamp(request.ProblemSolvingScore, 1, 5);
        scorecard.CommunicationScore = Math.Clamp(request.CommunicationScore, 1, 5);
        scorecard.CodeQualityScore = Math.Clamp(request.CodeQualityScore, 1, 5);
        scorecard.Summary = summary;
        scorecard.CitedEventIdsJson = JsonSerializer.Serialize(citedIds);
        scorecard.SignedOff = request.SignedOff;
        scorecard.SignedOffAt = request.SignedOff ? (scorecard.SignedOffAt ?? now) : null;
        scorecard.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken);

        return Ok(new { scorecard = MapScorecard(scorecard) });
    }

    [HttpPost("report-share")]
    public async Task<IActionResult> CreateReportShare(
        string roomId,
        [FromBody] CreateReportShareRequest? request,
        CancellationToken cancellationToken)
    {
        var room = await _db.Rooms
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RoomId == roomId, cancellationToken);
        if (room is null)
        {
            return NotFound(new { message = "Room not found." });
        }

        var userId = WorkspaceContextService.TryGetUserId(User);
        if (!await _workspaceContext.IsRoomHostAsync(room, ResolveHostKey(request?.HostKey), userId, cancellationToken))
        {
            return Unauthorized(new { message = "Host key or workspace host sign-in required." });
        }

        var ttlHours = Math.Clamp(request?.TtlHours ?? 72, 1, 24 * SessionLimits.RoomRetentionDays);
        var now = _timeProvider.GetUtcNow();
        var rawToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

        var share = new ReportShareEntity
        {
            ShareId = Guid.NewGuid(),
            RoomId = roomId,
            TokenHash = SecretHasher.Hash(rawToken),
            IncludeHiddenSummary = true,
            ExpiresAt = now.AddHours(ttlHours),
            CreatedByUserId = userId,
            CreatedAt = now,
        };

        _db.ReportShares.Add(share);
        await _db.SaveChangesAsync(cancellationToken);

        await _workspaceContext.RecordAuditAsync(
            "report.share_created",
            userId?.ToString() ?? "host-key",
            roomId,
            room.WorkspaceId,
            HttpContext.TraceIdentifier,
            $"Created shareable report link expiring {share.ExpiresAt:O}",
            cancellationToken);

        return Ok(new
        {
            shareId = share.ShareId,
            shareUrl = $"/reports/{Uri.EscapeDataString(roomId)}?token={rawToken}",
            expiresAt = share.ExpiresAt,
        });
    }

    private static object MapScorecard(ScorecardEntity s)
    {
        var cited = new List<string>();
        try
        {
            cited = JsonSerializer.Deserialize<List<string>>(s.CitedEventIdsJson) ?? [];
        }
        catch (JsonException)
        {
            cited = [];
        }

        return new
        {
            scorecardId = s.ScorecardId,
            roomId = s.RoomId,
            authorName = s.AuthorName,
            recommendation = s.Recommendation,
            correctnessScore = s.CorrectnessScore,
            problemSolvingScore = s.ProblemSolvingScore,
            communicationScore = s.CommunicationScore,
            codeQualityScore = s.CodeQualityScore,
            summary = s.Summary,
            citedEventIds = cited,
            signedOff = s.SignedOff,
            signedOffAt = s.SignedOffAt,
            updatedAt = s.UpdatedAt,
        };
    }
}
