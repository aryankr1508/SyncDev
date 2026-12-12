namespace SyncDev.Gateway.Data;

public interface ITenantAccessor
{
    Guid? CurrentWorkspaceId { get; set; }
}

public sealed class ScopedTenantAccessor : ITenantAccessor
{
    public Guid? CurrentWorkspaceId { get; set; }
}
