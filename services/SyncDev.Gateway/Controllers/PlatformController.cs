using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SyncDev.Contracts.Events.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

namespace SyncDev.Gateway.Controllers;

internal static partial class GatewayLog
{
    [LoggerMessage(
        EventId = 2001,
        Level = LogLevel.Information,
        Message = "Published Phase 0 smoke event {MessageId} for room {RoomId}")]
    public static partial void SmokeEventPublished(ILogger logger, string messageId, string roomId);
}

[ApiController]
[Route("api/platform")]
public sealed class PlatformController : ControllerBase
{
    private readonly IMessageBus _messageBus;
    private readonly IOptions<MessagingOptions> _messagingOptions;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<PlatformController> _logger;

    public PlatformController(
        IMessageBus messageBus,
        IOptions<MessagingOptions> messagingOptions,
        IHostEnvironment environment,
        ILogger<PlatformController> logger)
    {
        _messageBus = messageBus;
        _messagingOptions = messagingOptions;
        _environment = environment;
        _logger = logger;
    }

    [HttpGet("health")]
    public IActionResult GetHealth() => Ok(new
    {
        status = "ok",
        service = "SyncDev.Gateway",
        transport = _messagingOptions.Value.Transport,
        sessionProtocol = 3,
    });

    [HttpPost("smoke-event")]
    public async Task<IActionResult> PublishSmokeEvent(
        [FromBody] SmokeEventRequest? request,
        CancellationToken cancellationToken)
    {
        if (!_environment.IsDevelopment())
        {
            return NotFound();
        }

        var roomId = RoomPolicies.Normalize(request?.RoomId, SessionLimits.RoomIdMaxLength);
        if (string.IsNullOrEmpty(roomId))
        {
            roomId = $"smoke-{Guid.NewGuid():N}"[..20];
        }
        else if (!RoomPolicies.IsSafeId(roomId))
        {
            return Problem(
                title: "Invalid roomId",
                detail: "Room ID may contain only alphanumeric characters, hyphens, and underscores.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var messageId = Guid.NewGuid().ToString("N");
        var correlationId = HttpContext.Items[CorrelationIdMiddleware.HeaderName]?.ToString()
            ?? Activity.Current?.TraceId.ToString()
            ?? messageId;

        var envelope = new EventEnvelopeV1
        {
            MessageId = messageId,
            RoomId = roomId,
            EventType = "syncdev.room.smoke.v1",
            SchemaVersion = 1,
            CorrelationId = correlationId,
            TraceParent = Activity.Current?.Id ?? string.Empty,
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            RoomEvent = new RoomEventV1
            {
                EventId = messageId,
                RoomId = roomId,
                Kind = "phase0-smoke",
                Revision = "r0",
                ActorId = "system",
                ActorName = "GatewaySmoke",
                Language = "csharp",
                Mode = RoomMode.Interview.ToProtocolString(),
            },
        };

        await _messageBus.PublishAsync(TopicNames.RoomEventsV1, envelope, cancellationToken);
        GatewayLog.SmokeEventPublished(_logger, messageId, roomId);

        return Accepted(new
        {
            messageId,
            roomId,
            topic = TopicNames.RoomEventsV1,
            correlationId,
            traceId = Activity.Current?.TraceId.ToString(),
        });
    }
}

public sealed record SmokeEventRequest(string? RoomId);
