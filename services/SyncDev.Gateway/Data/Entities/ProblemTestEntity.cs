namespace SyncDev.Gateway.Data.Entities;

public sealed class ProblemTestEntity
{
    public Guid ProblemTestId { get; set; }
    public Guid ProblemId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Stdin { get; set; } = string.Empty;
    public string ExpectedOutput { get; set; } = string.Empty;
    public bool IsHidden { get; set; }
    public int SortOrder { get; set; }

    public ProblemEntity Problem { get; set; } = null!;
}
