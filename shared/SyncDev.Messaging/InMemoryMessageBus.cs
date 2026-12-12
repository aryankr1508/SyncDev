using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SyncDev.Contracts.Events.V1;

namespace SyncDev.Messaging;

public sealed class InMemoryInboxStore : IInboxStore
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _processed = new();

    public async Task<bool> ExecuteInTransactionAsync(
        string messageId,
        string consumerGroup,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        var key = $"{consumerGroup}:{messageId}";
        if (_processed.ContainsKey(key))
        {
            return false;
        }

        // Only mark processed after the handler succeeds; a crash leaves it eligible for retry.
        await action(cancellationToken);
        _processed.TryAdd(key, DateTimeOffset.UtcNow);
        return true;
    }
}

public sealed record DeadLetterRecord(string Topic, EventEnvelopeV1 Envelope, string Error, DateTimeOffset FailedAtUtc);

public sealed class InMemoryDeadLetterStore
{
    private readonly ConcurrentQueue<DeadLetterRecord> _records = new();

    public IReadOnlyCollection<DeadLetterRecord> Snapshot() => _records.ToArray();

    public void Enqueue(string topic, EventEnvelopeV1 envelope, string error) =>
        _records.Enqueue(new DeadLetterRecord(TopicNames.DeadLetter(topic), envelope, error, DateTimeOffset.UtcNow));
}

public sealed class InMemoryMessageBus : IMessageBus
{
    public static readonly ActivitySource ActivitySource = new("SyncDev.Messaging");

    private readonly IServiceProvider _serviceProvider;
    private readonly InMemoryDeadLetterStore _deadLetters;
    private readonly IOptions<MessagingOptions> _options;
    private readonly ILogger<InMemoryMessageBus> _logger;

    public InMemoryMessageBus(
        IServiceProvider serviceProvider,
        InMemoryDeadLetterStore deadLetters,
        IOptions<MessagingOptions> options,
        ILogger<InMemoryMessageBus> logger)
    {
        _serviceProvider = serviceProvider;
        _deadLetters = deadLetters;
        _options = options;
        _logger = logger;
    }

    public async Task PublishAsync(
        string topic,
        EventEnvelopeV1 envelope,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(envelope);

        using var publishActivity = ActivitySource.StartActivity($"publish {topic}", ActivityKind.Producer);
        publishActivity?.SetTag("messaging.system", "in-memory");
        publishActivity?.SetTag("messaging.destination.name", topic);
        publishActivity?.SetTag("messaging.message.id", envelope.MessageId);
        publishActivity?.SetTag("syncdev.room_id", envelope.RoomId);

        if (string.IsNullOrEmpty(envelope.TraceParent) && Activity.Current?.Id is { } traceId)
        {
            envelope.TraceParent = traceId;
        }

        using var scope = _serviceProvider.CreateScope();
        var consumerDescriptors = scope.ServiceProvider
            .GetServices<IIntegrationEventConsumer>()
            .Where(h => string.Equals(h.Topic, topic, StringComparison.Ordinal))
            .Select(h => (Type: h.GetType(), h.ConsumerGroup))
            .ToArray();

        var maxAttempts = Math.Max(1, _options.Value.MaxConsumerRetries);
        var baseDelayMs = Math.Max(0, _options.Value.BaseRetryDelayMs);

        foreach (var (consumerType, consumerGroup) in consumerDescriptors)
        {
            ActivityContext.TryParse(envelope.TraceParent, null, out var parentContext);
            using var consumeActivity = ActivitySource.StartActivity(
                $"process {topic}",
                ActivityKind.Consumer,
                parentContext);
            consumeActivity?.SetTag("messaging.system", "in-memory");
            consumeActivity?.SetTag("messaging.destination.name", topic);
            consumeActivity?.SetTag("messaging.consumer.group.name", consumerGroup);
            consumeActivity?.SetTag("messaging.message.id", envelope.MessageId);
            consumeActivity?.SetTag("syncdev.room_id", envelope.RoomId);

            Exception? lastException = null;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    using var attemptScope = _serviceProvider.CreateScope();
                    var inbox = attemptScope.ServiceProvider.GetRequiredService<IInboxStore>();
                    var scopedConsumer = attemptScope.ServiceProvider
                        .GetServices<IIntegrationEventConsumer>()
                        .First(c => c.GetType() == consumerType && string.Equals(c.Topic, topic, StringComparison.Ordinal));

                    var executed = await inbox.ExecuteInTransactionAsync(
                        envelope.MessageId,
                        consumerGroup,
                        ct => scopedConsumer.ConsumeAsync(envelope, ct),
                        cancellationToken);

                    if (!executed)
                    {
                        MessagingLog.SkippingDuplicateMessage(_logger, envelope.MessageId, consumerGroup);
                    }

                    lastException = null;
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lastException = ex;
                    if (attempt < maxAttempts)
                    {
                        var delayMs = baseDelayMs * (1 << (attempt - 1));
                        MessagingLog.ConsumerRetrying(
                            _logger,
                            ex,
                            consumerType.Name,
                            attempt,
                            maxAttempts,
                            envelope.MessageId,
                            delayMs);

                        if (delayMs > 0)
                        {
                            await Task.Delay(delayMs, cancellationToken);
                        }
                    }
                }
            }

            if (lastException is not null)
            {
                consumeActivity?.SetStatus(ActivityStatusCode.Error, lastException.Message);
                MessagingLog.InMemoryConsumerFailed(
                    _logger,
                    lastException,
                    consumerGroup,
                    envelope.MessageId,
                    maxAttempts);
                _deadLetters.Enqueue(topic, envelope, lastException.Message);
            }
        }
    }
}
