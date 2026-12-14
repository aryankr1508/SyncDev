namespace SyncDev.Intelligence.Data.Entities;

/// <summary>Personal access token for the MCP server. Only the SHA-256 hash is stored.</summary>
public sealed class PatTokenEntity
{
    public Guid PatId { get; set; }
    public required string WorkspaceId { get; set; }
    public required string OwnerUserId { get; set; }
    public required string Name { get; set; }
    public required string TokenSha256 { get; set; }
    public string TokenPrefix { get; set; } = string.Empty;
    public required string ScopesJson { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastUsedAt { get; set; }
}
