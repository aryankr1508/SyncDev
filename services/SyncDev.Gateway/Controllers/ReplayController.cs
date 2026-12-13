using System.Diagnostics;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Hubs;
using SyncDev.Gateway.Services;
using SyncDev.ServiceDefaults;

namespace SyncDev.Gateway.Controllers;

public sealed class EvaluateRoomRequest
{
    public string? ClientId { get; set; }
    public string? ClientToken { get; set; }
    public string? Language { get; set; }
    public string? Source { get; set; }
    public string? Revision { get; set; }
    public int? Timeout { get; set; }
    public string? EventId { get; set; }
}

[ApiController]
[Route("api/rooms/{roomId}")]
public sealed class ReplayController : ControllerBase
{
    private readonly CoreDbContext _db;
    private readonly RoomSyncService _roomSync;
    private readonly ExecutionGrpc.ExecutionGrpcClient _executionClient;
    private readonly IHubContext<RoomHub> _hubContext;
    private readonly RoomConnectionTracker _connectionTracker;

    public ReplayController(
        CoreDbContext db,
        RoomSyncService roomSync,
        ExecutionGrpc.ExecutionGrpcClient executionClient,
        IHubContext<RoomHub> hubContext,
        RoomConnectionTracker connectionTracker)
    {
        _db = db;
        _roomSync = roomSync;
        _executionClient = executionClient;
        _hubContext = hubContext;
        _connectionTracker = connectionTracker;
    }

    [HttpPost("evaluate")]
    [EnableRateLimiting(ExecuteController.ExecuteRateLimitPolicy)]
    public async Task<IActionResult> EvaluateAsync(
        [FromRoute] string roomId,
        [FromBody] EvaluateRoomRequest? request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var normalizedRoomId = RoomPolicies.Normalize(roomId, SessionLimits.RoomIdMaxLength);
        var clientId = RoomPolicies.Normalize(request?.ClientId, SessionLimits.ClientIdMaxLength);
        var clientToken = RoomPolicies.Normalize(request?.ClientToken, SessionLimits.TokenMaxLength);

        if (string.IsNullOrEmpty(normalizedRoomId)
            || string.IsNullOrEmpty(clientId)
            || string.IsNullOrEmpty(clientToken)
            || !RoomPolicies.IsSafeId(normalizedRoomId)
            || !RoomPolicies.IsSafeId(clientId))
        {
            return BadRequest(new { message = "Room credentials are required." });
        }

        try
        {
            // Authenticate caller and verify editor permissions
            var state = await _roomSync.GetAuthenticatedRoomStateAsync(normalizedRoomId, clientId, clientToken, cancellationToken);
            if (!RoomPolicies.TryParseRoomRole(state.CurrentUserRole, out var callerRole) || !RoomPolicies.IsEditorRole(callerRole))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Observers cannot evaluate code." });
            }

            var editPolicy = RoomPolicies.TryParseEditPolicy(state.EditPolicy, out var ep) ? ep : EditPolicy.Everyone;
            var source = request?.Source;
            if (source is not null && !string.Equals(source, state.Code, StringComparison.Ordinal) && !RoomPolicies.CanEdit(callerRole, editPolicy))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "The host has made this room read-only for you." });
            }

            var effectiveSource = source ?? state.Code;
            var language = RoomPolicies.Normalize(request?.Language, 40);
            if (string.IsNullOrEmpty(language))
            {
                language = state.Language;
            }

            var revision = RoomPolicies.Normalize(request?.Revision, 160);
            if (string.IsNullOrEmpty(revision))
            {
                revision = state.Revision;
            }

            // Load ALL tests (including hidden) from CoreDbContext strictly on the server for gRPC evaluation.
            var allTests = await _db.RoomTests
                .AsNoTracking()
                .Where(t => t.RoomId == normalizedRoomId)
                .OrderBy(t => t.CreatedAt)
                .Take(SessionLimits.MaxTestsPerRoom)
                .ToListAsync(cancellationToken);

            if (allTests.Count == 0)
            {
                return BadRequest(new { message = "No evaluation cases have been configured." });
            }

            var grpcRequest = new EvaluateCodeRequest
            {
                RoomId = normalizedRoomId,
                Revision = revision,
                Language = language.ToLowerInvariant(),
                Source = effectiveSource,
                TimeoutMs = request?.Timeout ?? SessionLimits.ExecutionDefaultTimeoutMs,
            };

            foreach (var test in allTests)
            {
                grpcRequest.TestCases.Add(new EvaluationTestCase
                {
                    TestId = test.TestId,
                    Label = test.Label,
                    Stdin = test.Stdin,
                    ExpectedOutput = test.ExpectedOutput,
                    IsHidden = test.IsHidden,
                });
            }

            var evalReply = await _executionClient.EvaluateAsync(grpcRequest, cancellationToken: cancellationToken);

            var isHost = callerRole == RoomRole.Host;
            var expectedById = allTests.ToDictionary(t => t.TestId, t => t.ExpectedOutput, StringComparer.Ordinal);
            var durationMs = evalReply.Results.Sum(r => r.DurationMs);
            var visibleResults = evalReply.Results.Where(r => !r.IsHidden).ToList();
            var hiddenResults = evalReply.Results.Where(r => r.IsHidden).ToList();
            var visiblePassed = visibleResults.Count(r => r.Passed);
            var hiddenPassed = hiddenResults.Count(r => r.Passed);

            var summaryLines = visibleResults
                .Select(r => $"{(r.Passed ? "✓" : "✕")} {r.Label} ({r.DurationMs}ms)")
                .ToList();
            if (hiddenResults.Count > 0)
            {
                summaryLines.Add($"Hidden suite: {hiddenPassed}/{hiddenResults.Count} passed");
            }

            var summaryStdout = $"{string.Join('\n', summaryLines)}\n\n{evalReply.PassedCount}/{evalReply.TotalCount} tests passed.\n";
            var passedAll = evalReply.PassedCount == evalReply.TotalCount;

            var correlationId = HttpContext.Items[CorrelationIdMiddleware.HeaderName]?.ToString()
                ?? Activity.Current?.TraceId.ToString()
                ?? Guid.NewGuid().ToString("N");

            await _roomSync.RecordVerifiedEvaluationAsync(
                normalizedRoomId,
                clientId,
                clientToken,
                source,
                language,
                revision,
                evalReply.EvaluationId,
                evalReply.CodeSha256,
                evalReply.TestsSha256,
                visiblePassed,
                visibleResults.Count,
                hiddenPassed,
                hiddenResults.Count,
                evalReply.PassedCount,
                evalReply.TotalCount,
                durationMs,
                summaryStdout,
                request?.EventId,
                correlationId,
                cancellationToken);

            // Notify active SignalR room members using per-member role-filtered state.
            foreach (var member in _connectionTracker.GetRoomConnections(normalizedRoomId))
            {
                try
                {
                    var memberState = await _roomSync.GetRoomStateForMemberAsync(
                        member.RoomId,
                        member.ClientId,
                        cancellationToken);
                    await _hubContext.Clients.Client(member.ConnectionId).SendAsync("session-state", memberState, cancellationToken);
                }
                catch (RoomSyncException)
                {
                }
            }

            // Redact hidden tests completely from per-test details and strip testsSha256 for non-hosts
            // so per-test pass/fail or timing cannot leak hidden inputs bit by bit.
            var testResults = evalReply.Results
                .Where(r => isHost || !r.IsHidden)
                .Select(r => new
                {
                    id = r.TestId,
                    label = r.Label,
                    hidden = r.IsHidden,
                    passed = r.Passed,
                    status = r.Status,
                    duration = r.DurationMs,
                    actual = r.ActualOutputRedacted,
                    expected = expectedById.GetValueOrDefault(r.TestId, string.Empty),
                    stderr = r.StderrRedacted,
                });

            return Ok(new
            {
                evaluationId = evalReply.EvaluationId,
                codeSha256 = evalReply.CodeSha256,
                testsSha256 = isHost ? evalReply.TestsSha256 : string.Empty,
                verified = evalReply.Verified,
                status = passedAll ? "success" : "error",
                exitCode = passedAll ? 0 : 1,
                duration = durationMs,
                stdout = summaryStdout,
                stderr = string.Empty,
                total = evalReply.TotalCount,
                passed = evalReply.PassedCount,
                hiddenTotal = evalReply.Results.Count(r => r.IsHidden),
                hiddenPassed = evalReply.Results.Count(r => r.IsHidden && r.Passed),
                testResults,
            });
        }
        catch (RoomSyncException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return BadRequest(new { message = ex.Status.Detail });
        }
        catch (RpcException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "The isolated execution service is temporarily unavailable.",
            });
        }
    }

    [HttpGet("replay")]
    public async Task<IActionResult> GetReplayAsync(
        [FromRoute] string roomId,
        [FromQuery] string? clientId,
        [FromQuery] string? clientToken,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var normalizedRoomId = RoomPolicies.Normalize(roomId, SessionLimits.RoomIdMaxLength);
        var normalizedClientId = RoomPolicies.Normalize(clientId, SessionLimits.ClientIdMaxLength);
        var normalizedToken = RoomPolicies.Normalize(clientToken, SessionLimits.TokenMaxLength);

        if (string.IsNullOrEmpty(normalizedRoomId)
            || string.IsNullOrEmpty(normalizedClientId)
            || string.IsNullOrEmpty(normalizedToken)
            || !RoomPolicies.IsSafeId(normalizedRoomId)
            || !RoomPolicies.IsSafeId(normalizedClientId))
        {
            return BadRequest(new { message = "Room credentials are required." });
        }

        try
        {
            var state = await _roomSync.GetAuthenticatedRoomStateAsync(
                normalizedRoomId,
                normalizedClientId,
                normalizedToken,
                cancellationToken);

            return Ok(new
            {
                roomId = normalizedRoomId,
                mode = state.Mode,
                language = state.Language,
                currentRevision = state.Revision,
                createdAt = state.CreatedAt,
                expiresAt = state.ExpiresAt,
                code = state.Code,
                events = state.Events,
                checkpointCount = state.Events.Count(e => e.Type == "checkpoint"),
                runCount = state.Events.Count(e => e.Type is "run" or "test-run"),
            });
        }
        catch (RoomSyncException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }
}
