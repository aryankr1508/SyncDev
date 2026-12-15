using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Hubs;
using SyncDev.Gateway.Services;
using SyncDev.ServiceDefaults;

namespace SyncDev.Gateway.Controllers;

internal static partial class RoomSyncLog
{
    [LoggerMessage(
        EventId = 2201,
        Level = LogLevel.Error,
        Message = "Unhandled room synchronization error")]
    public static partial void RoomSyncUnhandledError(ILogger logger, Exception exception);
}

[ApiController]
[Route("api/room-sync")]
public sealed class RoomSyncController : ControllerBase
{
    public const string ActionRateLimitPolicy = "room-sync-action";
    private const int RoomCreateLimitPerMinute = 12;

    private readonly CoreDbContext _db;
    private readonly RoomSyncService _roomSync;
    private readonly IMemoryCache _createRateCache;
    private readonly ILogger<RoomSyncController> _logger;
    private readonly IHubContext<RoomHub>? _hubContext;

    public RoomSyncController(
        CoreDbContext db,
        RoomSyncService roomSync,
        IMemoryCache createRateCache,
        ILogger<RoomSyncController> logger,
        IHubContext<RoomHub>? hubContext = null)
    {
        _db = db;
        _roomSync = roomSync;
        _createRateCache = createRateCache;
        _logger = logger;
        _hubContext = hubContext;
    }

    [HttpOptions]
    public IActionResult Preflight() => NoContent();

    [HttpGet]
    public async Task<IActionResult> GetAsync(
        [FromQuery] string? health,
        [FromQuery] string? roomId,
        [FromQuery] string? clientId,
        [FromQuery] string? clientToken,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        if (string.Equals(health, "1", StringComparison.Ordinal))
        {
            var canConnect = await _db.Database.CanConnectAsync(cancellationToken);
            if (!canConnect)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    status = "error",
                    message = "Room storage is unavailable.",
                });
            }

            return Ok(new
            {
                status = "ok",
                transport = "dotnet-efcore",
                sessionProtocol = 3,
            });
        }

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
            return Ok(state);
        }
        catch (RoomSyncException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RoomSyncLog.RoomSyncUnhandledError(_logger, ex);
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                message = "Room synchronization is temporarily unavailable.",
            });
        }
    }

    [HttpPost]
    [EnableRateLimiting(ActionRateLimitPolicy)]
    public async Task<IActionResult> PostAsync(
        [FromBody] RoomSyncPostRequest? request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var payload = request ?? new RoomSyncPostRequest();
        var action = RoomPolicies.Normalize(payload.Action, 30);

        if (string.Equals(action, "create", StringComparison.Ordinal) && IsCreateRateLimited())
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = "Too many room actions. Try again in a minute.",
            });
        }

        var correlationId = HttpContext.Items[CorrelationIdMiddleware.HeaderName]?.ToString()
            ?? Activity.Current?.TraceId.ToString()
            ?? Guid.NewGuid().ToString("N");

        try
        {
            var result = await _roomSync.ExecuteActionAsync(payload, correlationId, cancellationToken);
            if (_hubContext is not null
                && (string.Equals(action, "save-file", StringComparison.Ordinal)
                    || string.Equals(action, "delete-file", StringComparison.Ordinal)))
            {
                var normalizedRoomId = RoomPolicies.Normalize(payload.RoomId, SessionLimits.RoomIdMaxLength);
                if (!string.IsNullOrEmpty(normalizedRoomId))
                {
                    await _hubContext.Clients
                        .Group(RoomHub.GroupName(normalizedRoomId))
                        .SendAsync("files-updated", new { roomId = normalizedRoomId, action, path = payload.Path }, cancellationToken);
                }
            }
            return Ok(result);
        }
        catch (RoomSyncException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RoomSyncLog.RoomSyncUnhandledError(_logger, ex);
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                message = "Room synchronization is temporarily unavailable.",
            });
        }
    }

    private bool IsCreateRateLimited()
    {
        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var cacheKey = $"room-create:{remoteIp}";

        var counter = _createRateCache.GetOrCreate(cacheKey, entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
            return new CreateRateCounter();
        })!;

        return counter.Increment() > RoomCreateLimitPerMinute;
    }

    private sealed class CreateRateCounter
    {
        private int _count;
        public int Increment() => Interlocked.Increment(ref _count);
    }
}
