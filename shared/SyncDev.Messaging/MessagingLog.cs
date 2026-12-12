using Microsoft.Extensions.Logging;

namespace SyncDev.Messaging;

internal static partial class MessagingLog
{
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Debug,
        Message = "Skipping duplicate message {MessageId} for consumer group {ConsumerGroup}")]
    public static partial void SkippingDuplicateMessage(
        ILogger logger,
        string messageId,
        string consumerGroup);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Error,
        Message = "InMemory consumer {ConsumerGroup} failed for message {MessageId} after {Attempts} attempt(s); routing to DLQ")]
    public static partial void InMemoryConsumerFailed(
        ILogger logger,
        Exception exception,
        string consumerGroup,
        string messageId,
        int attempts);

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Debug,
        Message = "Published {EventType} ({MessageId}) to {TopicPartitionOffset}")]
    public static partial void KafkaMessagePublished(
        ILogger logger,
        string eventType,
        string messageId,
        Confluent.Kafka.TopicPartitionOffset topicPartitionOffset);

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Information,
        Message = "No Kafka integration event consumers registered")]
    public static partial void NoKafkaConsumersRegistered(ILogger logger);

    [LoggerMessage(
        EventId = 1005,
        Level = LogLevel.Information,
        Message = "Kafka consumer group {ConsumerGroup} subscribed to {Topics}")]
    public static partial void KafkaConsumerSubscribed(
        ILogger logger,
        string consumerGroup,
        string topics);

    [LoggerMessage(
        EventId = 1006,
        Level = LogLevel.Warning,
        Message = "Kafka consume error in group {ConsumerGroup}")]
    public static partial void KafkaConsumeError(
        ILogger logger,
        Exception exception,
        string consumerGroup);

    [LoggerMessage(
        EventId = 1007,
        Level = LogLevel.Error,
        Message = "Invalid Protobuf payload on {Topic}; routing raw bytes to DLQ")]
    public static partial void InvalidProtobufPayload(
        ILogger logger,
        Exception exception,
        string topic);

    [LoggerMessage(
        EventId = 1008,
        Level = LogLevel.Error,
        Message = "Consumer {ConsumerName} failed for {MessageId} after {Attempts} attempt(s); routing to DLQ")]
    public static partial void KafkaConsumerHandlerFailed(
        ILogger logger,
        Exception exception,
        string consumerName,
        string messageId,
        int attempts);

    [LoggerMessage(
        EventId = 1009,
        Level = LogLevel.Warning,
        Message = "Consumer {ConsumerName} attempt {Attempt}/{MaxAttempts} failed for {MessageId}; retrying in {DelayMs}ms")]
    public static partial void ConsumerRetrying(
        ILogger logger,
        Exception exception,
        string consumerName,
        int attempt,
        int maxAttempts,
        string messageId,
        int delayMs);
}
