namespace SyncDev.Intelligence.Data.Entities;

/// <summary>Workspace allowlist entry for an external MCP server the Intelligence client may call.</summary>
public sealed class McpServerAllowlistEntity
{
    public Guid McpServerId { get; set; }
    public required string WorkspaceId { get; set; }
    public required string Name { get; set; }
    public required string BaseUrl { get; set; }
    public required string ApprovedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
