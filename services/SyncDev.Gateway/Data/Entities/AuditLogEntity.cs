namespace SyncDev.Gateway.Data.Entities;

public sealed class AuditLogEntity
{
    public Guid AuditId { get; set; }
    public required string EventType { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public string RoomId { get; set; } = string.Empty;
    public Guid? WorkspaceId { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
