namespace SyncDev.Gateway.Data.Entities;

public sealed class WorkspaceMemberEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "member";
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;

    public WorkspaceEntity Workspace { get; set; } = null!;
    public UserEntity User { get; set; } = null!;
}
