using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[Route("reports")]
public sealed class ReportsController : Controller
{
    private readonly CoreDbContext _db;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly TimeProvider _timeProvider;

    public ReportsController(
        CoreDbContext db,
        WorkspaceContextService workspaceContext,
        TimeProvider timeProvider)
    {
        _db = db;
        _workspaceContext = workspaceContext;
        _timeProvider = timeProvider;
    }

    public sealed record ReportParticipantVm(string Username, string Role, DateTimeOffset SeenAt);

    public sealed record ReportEventVm(
        string EventId,
        string EventType,
        string ActorName,
        string Label,
        string Summary,
        string Revision,
        DateTimeOffset CreatedAt);

    public sealed record ReportEvaluationVm(
        bool Verified,
        int PassedCount,
        int TotalCount,
        int VisiblePassed,
        int VisibleTotal,
        int HiddenPassed,
        int HiddenTotal,
        string CodeSha256,
        string TestsSha256,
        string Revision);

    public sealed record ReportScorecardVm(
        string AuthorName,
        string Recommendation,
        int CorrectnessScore,
        int ProblemSolvingScore,
        int CommunicationScore,
        int CodeQualityScore,
        string Summary,
        IReadOnlyList<string> CitedEventIds,
        bool SignedOff,
        DateTimeOffset? SignedOffAt);

    public sealed record RoomReportViewModel(
        string RoomId,
        string Mode,
        string Language,
        string EditPolicy,
        string AiPolicy,
        string Revision,
        string Code,
        DateTimeOffset CreatedAt,
        DateTimeOffset ExpiresAt,
        string? ProblemTitle,
        IReadOnlyList<ReportParticipantVm> Participants,
        IReadOnlyList<ReportEventVm> Events,
        ReportEvaluationVm? LatestEvaluation,
        ReportScorecardVm? Scorecard);

    [HttpGet("{roomId}")]
    public async Task<IActionResult> RoomReport(
        string roomId,
        [FromQuery] string? token,
        CancellationToken cancellationToken)
    {
        var room = await _db.Rooms
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RoomId == roomId, cancellationToken);

        if (room is null)
        {
            return NotFound("Room report not found or has expired.");
        }

        var now = _timeProvider.GetUtcNow();
        var userId = WorkspaceContextService.TryGetUserId(User);
        var effectiveHostKey = Request.Headers["x-syncdev-host-key"].FirstOrDefault();

        var isHost = await _workspaceContext.IsRoomHostAsync(room, effectiveHostKey, userId, cancellationToken);
        var authorized = isHost;
        if (!authorized && !string.IsNullOrWhiteSpace(token))
        {
            var activeShares = await _db.ReportShares
                .AsNoTracking()
                .Where(s => s.RoomId == roomId && s.ExpiresAt > now)
                .ToListAsync(cancellationToken);

            authorized = activeShares.Any(share => SecretHasher.FixedTimeEquals(token.Trim(), share.TokenHash));
        }

        if (!authorized)
        {
            return Unauthorized("A valid share token or host credential is required to view this session report.");
        }

        var clients = await _db.RoomClients
            .AsNoTracking()
            .Where(c => c.RoomId == roomId)
            .OrderByDescending(c => c.SeenAt)
            .Select(c => new ReportParticipantVm(c.Username, c.Role, c.SeenAt))
            .ToListAsync(cancellationToken);

        var eventsRaw = await _db.RoomEvents
            .AsNoTracking()
            .Where(e => e.RoomId == roomId)
            .OrderBy(e => e.CreatedAt)
            .Take(SessionLimits.ApiEventsLimit)
            .ToListAsync(cancellationToken);

        var events = eventsRaw
            .Select(e =>
            {
                var (label, summary) = ExtractEventText(e.MetadataJson);
                return new ReportEventVm(
                    e.EventId,
                    e.EventType,
                    string.IsNullOrWhiteSpace(e.ActorName) ? e.ActorId : e.ActorName,
                    label,
                    summary,
                    e.Revision,
                    e.CreatedAt);
            })
            .ToList();

        ReportEvaluationVm? latestEval = null;
        var lastVerifiedTestRun = eventsRaw.LastOrDefault(e => e.EventType == "test-run" && IsVerifiedEvaluationEvent(e.MetadataJson));
        if (lastVerifiedTestRun is not null)
        {
            latestEval = ParseEvaluationMetadata(lastVerifiedTestRun.MetadataJson, lastVerifiedTestRun.Revision, isHost);
        }

        string? problemTitle = null;
        if (room.ProblemId is { } problemId)
        {
            problemTitle = await _db.Problems
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.ProblemId == problemId)
                .Select(p => p.Title)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var scorecardEntity = await _db.Scorecards
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.RoomId == roomId, cancellationToken);

        ReportScorecardVm? scorecardVm = null;
        if (scorecardEntity is not null)
        {
            var cited = new List<string>();
            try
            {
                cited = JsonSerializer.Deserialize<List<string>>(scorecardEntity.CitedEventIdsJson) ?? [];
            }
            catch (JsonException)
            {
                cited = [];
            }

            scorecardVm = new ReportScorecardVm(
                scorecardEntity.AuthorName,
                scorecardEntity.Recommendation,
                scorecardEntity.CorrectnessScore,
                scorecardEntity.ProblemSolvingScore,
                scorecardEntity.CommunicationScore,
                scorecardEntity.CodeQualityScore,
                scorecardEntity.Summary,
                cited,
                scorecardEntity.SignedOff,
                scorecardEntity.SignedOffAt);
        }

        var vm = new RoomReportViewModel(
            room.RoomId,
            room.Mode,
            room.Language,
            room.EditPolicy,
            room.AiPolicy,
            room.Revision,
            room.Code,
            room.CreatedAt,
            room.ExpiresAt,
            problemTitle,
            clients,
            events,
            latestEval,
            scorecardVm);

        return View("RoomReport", vm);
    }

    private static bool IsVerifiedEvaluationEvent(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return root.TryGetProperty("verified", out var v) && v.ValueKind == JsonValueKind.True
                && root.TryGetProperty("evaluationId", out var eid) && !string.IsNullOrWhiteSpace(eid.GetString())
                && root.TryGetProperty("codeSha256", out var cs) && !string.IsNullOrWhiteSpace(cs.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ReportEvaluationVm? ParseEvaluationMetadata(string? json, string revision, bool includeTestsSha)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return new ReportEvaluationVm(
                Verified: root.TryGetProperty("verified", out var v) && v.ValueKind == JsonValueKind.True,
                PassedCount: root.TryGetProperty("passedCount", out var pc) ? pc.GetInt32() : 0,
                TotalCount: root.TryGetProperty("totalCount", out var tc) ? tc.GetInt32() : 0,
                VisiblePassed: root.TryGetProperty("visiblePassed", out var vp) ? vp.GetInt32() : 0,
                VisibleTotal: root.TryGetProperty("visibleTotal", out var vt) ? vt.GetInt32() : 0,
                HiddenPassed: root.TryGetProperty("hiddenPassed", out var hp) ? hp.GetInt32() : 0,
                HiddenTotal: root.TryGetProperty("hiddenTotal", out var ht) ? ht.GetInt32() : 0,
                CodeSha256: root.TryGetProperty("codeSha256", out var cs) ? cs.GetString() ?? string.Empty : string.Empty,
                TestsSha256: includeTestsSha && root.TryGetProperty("testsSha256", out var ts) ? ts.GetString() ?? string.Empty : string.Empty,
                Revision: revision);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (string Label, string Summary) ExtractEventText(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (string.Empty, string.Empty);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var label = root.TryGetProperty("label", out var l) ? l.GetString() ?? string.Empty : string.Empty;
            var summary = root.TryGetProperty("summary", out var s) ? s.GetString() ?? string.Empty : string.Empty;
            return (label, summary);
        }
        catch (JsonException)
        {
            return (string.Empty, string.Empty);
        }
    }
}
