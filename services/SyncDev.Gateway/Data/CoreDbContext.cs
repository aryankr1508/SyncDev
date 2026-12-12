using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data.Entities;

namespace SyncDev.Gateway.Data;

public sealed class CoreDbContext : DbContext
{
    public const string SchemaName = "core";

    public CoreDbContext(DbContextOptions<CoreDbContext> options)
        : base(options)
    {
    }

    public DbSet<RoomEntity> Rooms => Set<RoomEntity>();
    public DbSet<RoomClientEntity> RoomClients => Set<RoomClientEntity>();
    public DbSet<RoomEventEntity> RoomEvents => Set<RoomEventEntity>();
    public DbSet<RoomTestEntity> RoomTests => Set<RoomTestEntity>();
    public DbSet<OutboxMessageEntity> OutboxMessages => Set<OutboxMessageEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema(SchemaName);

        var isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        modelBuilder.Entity<RoomEntity>(entity =>
        {
            entity.ToTable("syncdev_rooms", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint("ck_syncdev_rooms_mode", "mode IN ('interview', 'training', 'debugging')");
                    table.HasCheckConstraint("ck_syncdev_rooms_edit_policy", "edit_policy IN ('everyone', 'host-only')");
                    table.HasCheckConstraint("ck_syncdev_rooms_ai_policy", "ai_policy IN ('off', 'hints-only', 'copilot', 'agent')");
                }
            });

            entity.HasKey(x => x.RoomId);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.Code).HasMaxLength(SessionLimits.CodeMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.Revision).HasMaxLength(160).HasDefaultValue(string.Empty);
            entity.Property(x => x.AuthorId).HasMaxLength(SessionLimits.ClientIdMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.HostKeyHash).HasMaxLength(128).HasDefaultValue(string.Empty);
            entity.Property(x => x.Mode).HasMaxLength(20).HasDefaultValue("interview");
            entity.Property(x => x.EditPolicy).HasMaxLength(20).HasDefaultValue("everyone");
            entity.Property(x => x.AiPolicy).HasMaxLength(20).HasDefaultValue("hints-only");
            entity.Property(x => x.Language).HasMaxLength(40).HasDefaultValue("javascript");
            entity.HasIndex(x => x.ExpiresAt).HasDatabaseName("syncdev_rooms_expires_at_idx");
        });

        modelBuilder.Entity<RoomClientEntity>(entity =>
        {
            entity.ToTable("syncdev_room_clients", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint("ck_syncdev_room_clients_role", "role IN ('host', 'participant', 'observer')");
                }
            });

            entity.HasKey(x => new { x.RoomId, x.ClientId });
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.ClientId).HasMaxLength(SessionLimits.ClientIdMaxLength);
            entity.Property(x => x.Username).HasMaxLength(SessionLimits.UsernameMaxLength);
            entity.Property(x => x.Role).HasMaxLength(20).HasDefaultValue("participant");
            entity.Property(x => x.TokenHash).HasMaxLength(128).HasDefaultValue(string.Empty);
            entity.HasIndex(x => new { x.RoomId, x.SeenAt }).HasDatabaseName("syncdev_room_clients_seen_at_idx");

            entity.HasOne(x => x.Room)
                .WithMany(r => r.Clients)
                .HasForeignKey(x => x.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RoomEventEntity>(entity =>
        {
            entity.ToTable("syncdev_room_events", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint(
                        "ck_syncdev_room_events_type",
                        "event_type IN ('code', 'checkpoint', 'restore', 'run', 'test-run', 'settings', 'role', 'ai-patch')");
                }
            });

            entity.HasKey(x => new { x.RoomId, x.EventId });
            entity.Property(x => x.EventId).HasMaxLength(160);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.EventType).HasMaxLength(32);
            entity.Property(x => x.Revision).HasMaxLength(160).HasDefaultValue(string.Empty);
            entity.Property(x => x.ActorId).HasMaxLength(SessionLimits.ClientIdMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.ActorName).HasMaxLength(SessionLimits.UsernameMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.Code).HasMaxLength(SessionLimits.CodeMaxLength).HasDefaultValue(string.Empty);

            var metadataProp = entity.Property(x => x.MetadataJson).HasColumnName("metadata");
            if (isNpgsql)
            {
                metadataProp.HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            }
            else
            {
                metadataProp.HasDefaultValue("{}");
            }

            entity.HasIndex(x => new { x.RoomId, x.CreatedAt })
                .IsDescending(false, true)
                .HasDatabaseName("syncdev_room_events_created_at_idx");

            entity.HasOne(x => x.Room)
                .WithMany(r => r.Events)
                .HasForeignKey(x => x.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RoomTestEntity>(entity =>
        {
            entity.ToTable("syncdev_room_tests");
            entity.HasKey(x => new { x.RoomId, x.TestId });
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.TestId).HasMaxLength(160);
            entity.Property(x => x.Label).HasMaxLength(SessionLimits.TestLabelMaxLength);
            entity.Property(x => x.Stdin).HasMaxLength(SessionLimits.TestStdinMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.ExpectedOutput).HasMaxLength(SessionLimits.TestExpectedOutputMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.CreatedBy).HasMaxLength(SessionLimits.ClientIdMaxLength).HasDefaultValue(string.Empty);

            entity.HasOne(x => x.Room)
                .WithMany(r => r.Tests)
                .HasForeignKey(x => x.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OutboxMessageEntity>(entity =>
        {
            entity.ToTable("outbox_messages");
            entity.HasKey(x => x.MessageId);
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.Topic).HasMaxLength(160);
            entity.Property(x => x.PartitionKey).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.CorrelationId).HasMaxLength(128).HasDefaultValue(string.Empty);
            entity.Property(x => x.TraceParent).HasMaxLength(256).HasDefaultValue(string.Empty);
            entity.Property(x => x.LastError).HasMaxLength(2000);
            entity.HasIndex(x => new { x.ProcessedAtUtc, x.CreatedAtUtc })
                .HasDatabaseName("outbox_messages_unprocessed_idx");
        });
    }
}
