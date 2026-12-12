namespace SyncDev.Gateway.Data.Entities;

public sealed class RoomClientEntity
{
    public required string RoomId { get; set; }
    public required string ClientId { get; set; }
    public required string Username { get; set; }
    public string Role { get; set; } = "participant";
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset SeenAt { get; set; } = DateTimeOffset.UtcNow;

    public RoomEntity? Room { get; set; }
}
