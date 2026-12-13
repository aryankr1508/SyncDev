namespace SyncDev.Intelligence.Data.Entities;

public sealed class AiProposalEntity
{
    public required string ProposalId { get; set; }
    public required string RoomId { get; set; }
    public string ThreadId { get; set; } = string.Empty;
    public string BaseRevision { get; set; } = string.Empty;
    public string Language { get; set; } = "javascript";
    public string HunksJson { get; set; } = "[]";
    public string Status { get; set; } = "pending"; // pending | pending_verification | verified | failed | applied | rejected | stale
    public bool Verified { get; set; }
    public string VerificationSummary { get; set; } = string.Empty;
    public string EvaluationId { get; set; } = string.Empty;
    public string CodeSha256 { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class AiRunEntity
{
    public Guid AiRunId { get; set; }
    public required string RoomId { get; set; }
    public string WorkspaceId { get; set; } = string.Empty;
    public string Workflow { get; set; } = "copilot";
    public string CallerRole { get; set; } = "participant";
    public string CallerClientId { get; set; } = string.Empty;
    public string ModelUsed { get; set; } = string.Empty;
    public string PromptVersion { get; set; } = string.Empty;
    public string Status { get; set; } = "queued"; // queued | running | completed | failed | cancelled
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public string PropertiesJson { get; set; } = "{}";
    public string InputJson { get; set; } = "{}";
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public int ResumeAttempts { get; set; }

    public ICollection<AiRunStepEntity> Steps { get; } = [];
}

public sealed class AiRunStepEntity
{
    public Guid StepId { get; set; }
    public Guid AiRunId { get; set; }
    public int StepOrder { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public AiRunEntity AiRun { get; set; } = null!;
}

public sealed class IntelligenceInboxMessageEntity
{
    public required string MessageId { get; set; }
    public required string ConsumerGroup { get; set; }
    public DateTimeOffset ProcessedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
