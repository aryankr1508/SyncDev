using System.Collections.Concurrent;
using System.Diagnostics;
using SyncDev.Contracts.Events.V1;
using SyncDev.Integrations.Data;
using SyncDev.Messaging;

namespace SyncDev.Integrations.Consumers;

public sealed record ObservedSmokeEvent(
    string MessageId,
    string RoomId,
    string EventType,
    string CorrelationId,
    string? TraceId,
    DateTimeOffset ReceivedAtUtc);

public sealed class SmokeEventAudit
{
    private readonly ConcurrentQueue<ObservedSmokeEvent> _events = new();

    public void Record(ObservedSmokeEvent item)
    {
        _events.Enqueue(item);
        while (_events.Count > 50 && _events.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyCollection<ObservedSmokeEvent> Recent() => _events.ToArray();
}

internal static partial class IntegrationsLog
{
    [LoggerMessage(
        EventId = 3001,
        Level = LogLevel.Information,
        Message = "Consumed {EventType} ({MessageId}) for room {RoomId} with correlation {CorrelationId}")]
    public static partial void ConsumedSmokeEvent(
        ILogger logger,
        string eventType,
        string messageId,
        string roomId,
        string correlationId);
}

public sealed class RoomEventSmokeConsumer : IIntegrationEventConsumer
{
    private readonly SmokeEventAudit _audit;
    private readonly IntegrationsDbContext? _db;
    private readonly ILogger<RoomEventSmokeConsumer> _logger;

    public RoomEventSmokeConsumer(
        SmokeEventAudit audit,
        ILogger<RoomEventSmokeConsumer> logger,
        IntegrationsDbContext? db = null)
    {
        _audit = audit;
        _logger = logger;
        _db = db;
    }

    public string Topic => TopicNames.RoomEventsV1;
    public string ConsumerGroup => "syncdev-integrations";

    public Task ConsumeAsync(EventEnvelopeV1 envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var traceId = Activity.Current?.TraceId.ToString() ?? string.Empty;
        var now = DateTimeOffset.UtcNow;

        if (_db is not null)
        {
            _db.AuditEntries.Add(new IntegrationAuditEntryEntity
            {
                MessageId = envelope.MessageId,
                RoomId = envelope.RoomId,
                EventType = envelope.EventType,
                CorrelationId = envelope.CorrelationId,
                TraceId = traceId,
                ReceivedAtUtc = now,
            });
        }

        _audit.Record(new ObservedSmokeEvent(
            envelope.MessageId,
            envelope.RoomId,
            envelope.EventType,
            envelope.CorrelationId,
            traceId,
            now));

        IntegrationsLog.ConsumedSmokeEvent(
            _logger,
            envelope.EventType,
            envelope.MessageId,
            envelope.RoomId,
            envelope.CorrelationId);

        return Task.CompletedTask;
    }
}
