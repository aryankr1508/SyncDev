using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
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

public sealed class WebhookSubscriptionEntity
{
    public Guid SubscriptionId { get; set; }
    public required string WorkspaceId { get; set; }
    public required string TargetUrl { get; set; }
    public required string ProtectedSecret { get; set; }
    public string SecretPrefix { get; set; } = string.Empty;
    public string EventsJson { get; set; } = "[\"*\"]";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WebhookDeliveryEntity
{
    public Guid DeliveryId { get; set; }
    public Guid SubscriptionId { get; set; }
    public required string WorkspaceId { get; set; }
    public required string EventType { get; set; }
    public required string PayloadJson { get; set; }
    public string Status { get; set; } = "pending"; // pending | delivered | dead_letter
    public int AttemptCount { get; set; }
    public DateTimeOffset NextAttemptAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public int? LastStatusCode { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeliveredAtUtc { get; set; }
}

public sealed class IntegrationsDbContext : DbContext, IDataProtectionKeyContext
{
    public const string SchemaName = "integrations";

    public IntegrationsDbContext(DbContextOptions<IntegrationsDbContext> options)
        : base(options)
    {
    }

    public DbSet<InboxMessageEntity> InboxMessages => Set<InboxMessageEntity>();
    public DbSet<IntegrationAuditEntryEntity> AuditEntries => Set<IntegrationAuditEntryEntity>();
    public DbSet<WebhookSubscriptionEntity> WebhookSubscriptions => Set<WebhookSubscriptionEntity>();
    public DbSet<WebhookDeliveryEntity> WebhookDeliveries => Set<WebhookDeliveryEntity>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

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

        modelBuilder.Entity<WebhookSubscriptionEntity>(entity =>
        {
            entity.ToTable("webhook_subscriptions");
            entity.HasKey(x => x.SubscriptionId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(64);
            entity.Property(x => x.TargetUrl).HasMaxLength(512);
            entity.Property(x => x.ProtectedSecret).HasMaxLength(2048);
            entity.Property(x => x.SecretPrefix).HasMaxLength(24);
            entity.Property(x => x.EventsJson).HasMaxLength(2000);
            entity.HasIndex(x => new { x.WorkspaceId, x.Enabled }).HasDatabaseName("webhook_subs_workspace_idx");
        });

        modelBuilder.Entity<WebhookDeliveryEntity>(entity =>
        {
            entity.ToTable("webhook_deliveries");
            entity.HasKey(x => x.DeliveryId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(64);
            entity.Property(x => x.EventType).HasMaxLength(120);
            entity.Property(x => x.Status).HasMaxLength(24);
            entity.Property(x => x.LastError).HasMaxLength(512);
            entity.HasIndex(x => new { x.Status, x.NextAttemptAtUtc }).HasDatabaseName("webhook_deliveries_due_idx");
            entity.HasIndex(x => new { x.WorkspaceId, x.CreatedAtUtc }).HasDatabaseName("webhook_deliveries_workspace_idx");
        });

        modelBuilder.Entity<DataProtectionKey>(entity =>
        {
            entity.ToTable("data_protection_keys");
        });
    }
}
