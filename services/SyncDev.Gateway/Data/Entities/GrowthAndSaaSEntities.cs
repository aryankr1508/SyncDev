namespace SyncDev.Gateway.Data.Entities;

public sealed class TrainingPathEntity
{
    public Guid TrainingPathId { get; set; }
    public Guid WorkspaceId { get; set; }
    public required string Title { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ProblemIdsJson { get; set; } = "[]";
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class UsageMeterEntity
{
    public Guid UsageMeterId { get; set; }
    public Guid WorkspaceId { get; set; }
    public required string DateUtc { get; set; } // yyyy-MM-dd
    public int ExecutionCount { get; set; }
    public long ExecutionDurationMs { get; set; }
    public int AiRunCount { get; set; }
    public int EvaluationCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
