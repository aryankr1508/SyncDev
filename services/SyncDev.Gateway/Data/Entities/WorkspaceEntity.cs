namespace SyncDev.Gateway.Data.Entities;

public sealed class WorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Plan { get; set; } = "free";
    public Guid OwnerUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<WorkspaceMemberEntity> Members { get; } = [];
    public ICollection<ProblemEntity> Problems { get; } = [];
}
