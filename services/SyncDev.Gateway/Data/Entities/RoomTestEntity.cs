namespace SyncDev.Gateway.Data.Entities;

public sealed class RoomTestEntity
{
    public required string RoomId { get; set; }
    public required string TestId { get; set; }
    public required string Label { get; set; }
    public string Stdin { get; set; } = string.Empty;
    public string ExpectedOutput { get; set; } = string.Empty;
    public bool IsHidden { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public RoomEntity? Room { get; set; }
}
