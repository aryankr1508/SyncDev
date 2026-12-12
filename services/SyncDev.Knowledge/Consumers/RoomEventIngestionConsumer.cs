using Microsoft.Extensions.Logging;
using SyncDev.Contracts.Events.V1;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Knowledge.Services;
using SyncDev.Messaging;

namespace SyncDev.Knowledge.Consumers;

public sealed partial class RoomEventIngestionConsumer : IIntegrationEventConsumer
{
    private readonly HybridSearchService _search;
    private readonly ILogger<RoomEventIngestionConsumer> _logger;

    public RoomEventIngestionConsumer(
        HybridSearchService search,
        ILogger<RoomEventIngestionConsumer> logger)
    {
        _search = search;
        _logger = logger;
    }

    public string Topic => TopicNames.RoomEventsV1;
    public string ConsumerGroup => "syncdev-knowledge-ingestion";

    public async Task ConsumeAsync(EventEnvelopeV1 envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (envelope.PayloadCase != EventEnvelopeV1.PayloadOneofCase.RoomEvent)
        {
            return;
        }

        var ev = envelope.RoomEvent;
        // Security invariant: never index hidden tests or private interview submissions;
        // only index debugging checkpoints/ai-patch metadata notes into room-scoped knowledge.
        if (ev.Kind is not ("checkpoint" or "ai-patch"))
        {
            return;
        }

        if (!string.Equals(ev.Mode, "debugging", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var title = ev.Metadata.TryGetValue("title", out var t) && !string.IsNullOrWhiteSpace(t)
            ? t
            : $"Debugging {ev.Kind}: {ev.Revision}";
        var summary = ev.Metadata.TryGetValue("summary", out var s) ? s : string.Empty;
        var note = ev.Metadata.TryGetValue("note", out var n) ? n : string.Empty;
        var bodyText = string.Join("\n", new[] { summary, note }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (string.IsNullOrWhiteSpace(bodyText))
        {
            return;
        }

        var content = $"## {title}\nRoom: {envelope.RoomId}\nActor: {ev.ActorName}\nRevision: {ev.Revision}\n\n{bodyText}";
        await _search.IngestAsync(
            new IngestDocumentRequest
            {
                WorkspaceId = "global",
                Scope = "room",
                Visibility = "all",
                SourceType = "incident",
                Title = title,
                RoomId = envelope.RoomId,
                Content = content,
                FileName = "incident.md",
            },
            cancellationToken);

        LogIndexedIncident(_logger, envelope.RoomId, ev.Kind);
    }

    [LoggerMessage(
        EventId = 6102,
        Level = LogLevel.Information,
        Message = "Indexed room {RoomId} {Kind} note into Knowledge base.")]
    private static partial void LogIndexedIncident(ILogger logger, string roomId, string kind);
}
