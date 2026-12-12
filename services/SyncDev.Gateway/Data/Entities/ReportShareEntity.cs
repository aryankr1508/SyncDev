namespace SyncDev.Gateway.Data.Entities;

public sealed class ReportShareEntity
{
    public Guid ShareId { get; set; }
    public required string RoomId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public bool IncludeHiddenSummary { get; set; } = true;
    public DateTimeOffset ExpiresAt { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public RoomEntity Room { get; set; } = null!;
}
