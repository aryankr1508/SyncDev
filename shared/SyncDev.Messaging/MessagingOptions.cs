namespace SyncDev.Messaging;

public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    /// <summary>
    /// Supported values: "Kafka" (Redpanda/Kafka/EventHubs) or "InMemory" (unit tests / lite profile).
    /// </summary>
    public string Transport { get; set; } = "Kafka";

    public string BootstrapServers { get; set; } = "localhost:9092";
    public string ClientId { get; set; } = "syncdev-service";
    public string? SecurityProtocol { get; set; }
    public string? SaslMechanism { get; set; }
    public string? SaslUsername { get; set; }
    public string? SaslPassword { get; set; }

    public int MaxConsumerRetries { get; set; } = 3;
    public int BaseRetryDelayMs { get; set; } = 200;
}
