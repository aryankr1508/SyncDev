namespace SyncDev.Intelligence.Data.Entities;

public sealed class ModelRouteEntity
{
    public Guid ModelRouteId { get; set; }
    public required string WorkspaceId { get; set; }
    public string TaskRoute { get; set; } = "chat"; // completion | chat | edit | agent
    public Guid ProviderConnectionId { get; set; }
    public string ModelId { get; set; } = string.Empty;
    public int FallbackOrder { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ProviderConnectionEntity ProviderConnection { get; set; } = null!;
}
