namespace SyncDev.Intelligence.Data.Entities;

public sealed class CopilotThreadEntity
{
    public required string ThreadId { get; set; }
    public required string RoomId { get; set; }
    public string Visibility { get; set; } = "private"; // private | shared
    public string OwnerClientId { get; set; } = string.Empty;
    public bool Locked { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<CopilotMessageEntity> Messages { get; } = [];
}

public sealed class CopilotMessageEntity
{
    public required string MessageId { get; set; }
    public required string ThreadId { get; set; }
    public required string RoomId { get; set; }
    public string SenderRole { get; set; } = "user"; // user | assistant
    public string AuthorName { get; set; } = string.Empty;
    public string CopilotMode { get; set; } = "ask";
    public string Content { get; set; } = string.Empty;
    public string ProposalJson { get; set; } = string.Empty;
    public string ModelUsed { get; set; } = string.Empty;
    public string PromptVersion { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public CopilotThreadEntity Thread { get; set; } = null!;
}
