using Microsoft.EntityFrameworkCore;

namespace SyncDev.Integrations.Data;

public sealed class InboxMessageEntity
{
    public required string MessageId { get; set; }
    public required string ConsumerGroup { get; set; }
    public DateTimeOffset ProcessedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class IntegrationAuditEntryEntity
{
    public required string MessageId { get; set; }
    public required string RoomId { get; set; }
    public required string EventType { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public string TraceId { get; set; } = string.Empty;
    public DateTimeOffset ReceivedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class IntegrationsDbContext : DbContext
{
    public const string SchemaName = "integrations";

    public IntegrationsDbContext(DbContextOptions<IntegrationsDbContext> options)
        : base(options)
    {
    }

    public DbSet<InboxMessageEntity> InboxMessages => Set<InboxMessageEntity>();
    public DbSet<IntegrationAuditEntryEntity> AuditEntries => Set<IntegrationAuditEntryEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(SchemaName);

        modelBuilder.Entity<InboxMessageEntity>(entity =>
        {
            entity.ToTable("inbox_messages");
            entity.HasKey(x => new { x.MessageId, x.ConsumerGroup });
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.ConsumerGroup).HasMaxLength(120);
        });

        modelBuilder.Entity<IntegrationAuditEntryEntity>(entity =>
        {
            entity.ToTable("integration_audit_entries");
            entity.HasKey(x => x.MessageId);
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.RoomId).HasMaxLength(128);
            entity.Property(x => x.EventType).HasMaxLength(160);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.TraceId).HasMaxLength(128);
        });
    }
}
