namespace SyncDev.Gateway.Data.Entities;

public sealed class RoomEntity
{
    public required string RoomId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public Guid? ProblemId { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Revision { get; set; } = string.Empty;
    public string AuthorId { get; set; } = string.Empty;
    public string HostKeyHash { get; set; } = string.Empty;
    public string Mode { get; set; } = "interview";
    public string EditPolicy { get; set; } = "everyone";
    public string AiPolicy { get; set; } = "copilot";
    public string Language { get; set; } = "javascript";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddDays(7);
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<RoomClientEntity> Clients { get; } = [];
    public ICollection<RoomEventEntity> Events { get; } = [];
    public ICollection<RoomTestEntity> Tests { get; } = [];
    public ScorecardEntity? Scorecard { get; set; }
    public ICollection<ReportShareEntity> ReportShares { get; } = [];
    public ICollection<RoomFileEntity> Files { get; } = [];
}
