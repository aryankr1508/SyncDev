namespace SyncDev.Intelligence.Data.Entities;

public sealed class ProviderConnectionEntity
{
    public Guid ProviderConnectionId { get; set; }
    public required string WorkspaceId { get; set; }
    public string OwnerUserId { get; set; } = string.Empty;
    public string Scope { get; set; } = "workspace"; // workspace | personal
    public string ProviderType { get; set; } = "ollama";
    public string DisplayName { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string EncryptedApiKey { get; set; } = string.Empty;
    public string MaskedKey { get; set; } = string.Empty;
    public bool IsLocal { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
