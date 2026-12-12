namespace SyncDev.Gateway.Data.Entities;

public sealed class ProblemFileEntity
{
    public Guid ProblemFileId { get; set; }
    public Guid ProblemId { get; set; }
    public string Path { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public bool IsReadonly { get; set; }
    public int SortOrder { get; set; }

    public ProblemEntity Problem { get; set; } = null!;
}
