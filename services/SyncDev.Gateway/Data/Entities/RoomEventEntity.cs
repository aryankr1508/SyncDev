namespace SyncDev.Gateway.Data.Entities;

public sealed class RoomEventEntity
{
    public required string EventId { get; set; }
    public required string RoomId { get; set; }
    public required string EventType { get; set; }
    public string Revision { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public RoomEntity? Room { get; set; }
}
