using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SyncDev.Contracts.Events.V1;

namespace SyncDev.Messaging;

public sealed class KafkaMessageBus : IMessageBus, IDisposable
{
    private readonly IProducer<string, byte[]> _producer;
    private readonly ILogger<KafkaMessageBus> _logger;
    private int _disposed;

    public KafkaMessageBus(
        IOptions<MessagingOptions> options,
        ILogger<KafkaMessageBus> logger)
    {
        _logger = logger;
        var config = BuildProducerConfig(options.Value);
        _producer = new ProducerBuilder<string, byte[]>(config).Build();
    }

    public async Task PublishAsync(
        string topic,
        EventEnvelopeV1 envelope,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(envelope);

        using var activity = InMemoryMessageBus.ActivitySource.StartActivity(
            $"publish {topic}",
            ActivityKind.Producer);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", topic);
        activity?.SetTag("messaging.message.id", envelope.MessageId);
        activity?.SetTag("syncdev.room_id", envelope.RoomId);

        if (string.IsNullOrEmpty(envelope.TraceParent) && Activity.Current?.Id is { } traceId)
        {
            envelope.TraceParent = traceId;
        }

        var headers = new Headers
        {
            { "event-type", Encoding.UTF8.GetBytes(envelope.EventType) },
            { "correlation-id", Encoding.UTF8.GetBytes(envelope.CorrelationId) },
        };
        if (!string.IsNullOrEmpty(envelope.TraceParent))
        {
            headers.Add("traceparent", Encoding.UTF8.GetBytes(envelope.TraceParent));
        }

        var key = string.IsNullOrEmpty(envelope.RoomId) ? envelope.MessageId : envelope.RoomId;
        var message = new Message<string, byte[]>
        {
            Key = key,
            Value = envelope.ToByteArray(),
            Headers = headers,
        };

        var result = await _producer.ProduceAsync(topic, message, cancellationToken);
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            MessagingLog.KafkaMessagePublished(
                _logger,
                envelope.EventType,
                envelope.MessageId,
                result.TopicPartitionOffset);
        }
    }

    internal static ProducerConfig BuildProducerConfig(MessagingOptions opts)
    {
        var config = new ProducerConfig
        {
            BootstrapServers = opts.BootstrapServers,
            ClientId = opts.ClientId,
            EnableIdempotence = true,
            Acks = Acks.All,
            CompressionType = CompressionType.Snappy,
            MessageTimeoutMs = 10_000,
        };

        ApplySecurity(config, opts);
        return config;
    }

    internal static void ApplySecurity(ClientConfig config, MessagingOptions opts)
    {
        if (Enum.TryParse<SecurityProtocol>(opts.SecurityProtocol, ignoreCase: true, out var protocol))
        {
            config.SecurityProtocol = protocol;
        }

        if (Enum.TryParse<SaslMechanism>(opts.SaslMechanism, ignoreCase: true, out var mechanism))
        {
            config.SaslMechanism = mechanism;
            config.SaslUsername = opts.SaslUsername;
            config.SaslPassword = opts.SaslPassword;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _producer.Flush(TimeSpan.FromSeconds(5));
        }
        catch (ObjectDisposedException)
        {
        }

        _producer.Dispose();
    }
}
