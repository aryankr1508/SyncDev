namespace SyncDev.Gateway.Data.Entities;

public sealed class RoomFileEntity
{
    public Guid RoomFileId { get; set; }
    public required string RoomId { get; set; }
    public required string Path { get; set; }
    public required string Content { get; set; }
    public required string Language { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public RoomEntity Room { get; set; } = null!;
}