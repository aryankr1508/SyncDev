using SyncDev.Contracts.Events.V1;

namespace SyncDev.Messaging;

public interface IMessageBus
{
    Task PublishAsync(string topic, EventEnvelopeV1 envelope, CancellationToken cancellationToken = default);
}

public interface IIntegrationEventConsumer
{
    string Topic { get; }
    string ConsumerGroup { get; }
    Task ConsumeAsync(EventEnvelopeV1 envelope, CancellationToken cancellationToken);
}

public sealed class OutboxMessageRecord
{
    public required string MessageId { get; init; }
    public required string Topic { get; init; }
    public required string PartitionKey { get; init; }
    public required byte[] Payload { get; init; }
    public string CorrelationId { get; init; } = string.Empty;
    public string TraceParent { get; init; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

public sealed class InboxMessageRecord
{
    public required string MessageId { get; init; }
    public required string ConsumerGroup { get; init; }
    public DateTimeOffset ProcessedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public interface IInboxStore
{
    /// <summary>
    /// Executes <paramref name="action"/> at most once for (<paramref name="messageId"/>, <paramref name="consumerGroup"/>).
    /// Implementations backed by a relational database record the inbox entry inside the same transaction as <paramref name="action"/>.
    /// </summary>
    /// <returns><c>true</c> if processed; <c>false</c> if already processed (duplicate).</returns>
    Task<bool> ExecuteInTransactionAsync(
        string messageId,
        string consumerGroup,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default);
}
