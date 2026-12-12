namespace SyncDev.Gateway.Data.Entities;

public sealed class ProblemEntity
{
    public Guid ProblemId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string DescriptionMd { get; set; } = string.Empty;
    public string Mode { get; set; } = "interview";
    public string DefaultLanguage { get; set; } = "javascript";
    public string Difficulty { get; set; } = "medium";
    public string StarterCode { get; set; } = string.Empty;
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public WorkspaceEntity Workspace { get; set; } = null!;
    public ICollection<ProblemFileEntity> Files { get; } = [];
    public ICollection<ProblemTestEntity> Tests { get; } = [];
}
