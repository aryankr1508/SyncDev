using System.Diagnostics.CodeAnalysis;

namespace SyncDev.Gateway.Data.Entities;

public sealed class OutboxMessageEntity
{
    public required string MessageId { get; set; }
    public required string Topic { get; set; }
    public required string PartitionKey { get; set; }

    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "EF Core bytea persistence column.")]
    public required byte[] Payload { get; set; }

    public string CorrelationId { get; set; } = string.Empty;
    public string TraceParent { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}
