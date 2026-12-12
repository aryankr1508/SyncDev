namespace SyncDev.Intelligence.Data.Entities;

public sealed class UsageLedgerEntity
{
    public Guid UsageId { get; set; }
    public required string WorkspaceId { get; set; }
    public string RoomId { get; set; } = string.Empty;
    public Guid? AiRunId { get; set; }
    public string ProviderType { get; set; } = string.Empty;
    public string ModelId { get; set; } = string.Empty;
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public decimal EstimatedUsd { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
