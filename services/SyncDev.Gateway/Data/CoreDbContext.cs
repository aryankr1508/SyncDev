using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data.Entities;

namespace SyncDev.Gateway.Data;

public sealed class CoreDbContext : DbContext, IDataProtectionKeyContext
{
    public const string SchemaName = "core";
    private readonly ITenantAccessor? _tenantAccessor;

    public CoreDbContext(DbContextOptions<CoreDbContext> options, ITenantAccessor? tenantAccessor = null)
        : base(options)
    {
        _tenantAccessor = tenantAccessor;
    }

    public DbSet<RoomEntity> Rooms => Set<RoomEntity>();
    public DbSet<RoomClientEntity> RoomClients => Set<RoomClientEntity>();
    public DbSet<RoomEventEntity> RoomEvents => Set<RoomEventEntity>();
    public DbSet<RoomTestEntity> RoomTests => Set<RoomTestEntity>();
    public DbSet<OutboxMessageEntity> OutboxMessages => Set<OutboxMessageEntity>();
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<WorkspaceEntity> Workspaces => Set<WorkspaceEntity>();
    public DbSet<WorkspaceMemberEntity> WorkspaceMembers => Set<WorkspaceMemberEntity>();
    public DbSet<ProblemEntity> Problems => Set<ProblemEntity>();
    public DbSet<ProblemFileEntity> ProblemFiles => Set<ProblemFileEntity>();
    public DbSet<ProblemTestEntity> ProblemTests => Set<ProblemTestEntity>();
    public DbSet<ScorecardEntity> Scorecards => Set<ScorecardEntity>();
    public DbSet<ReportShareEntity> ReportShares => Set<ReportShareEntity>();
    public DbSet<RoomFileEntity> RoomFiles => Set<RoomFileEntity>();
    public DbSet<AuditLogEntity> AuditLogs => Set<AuditLogEntity>();
    public DbSet<TrainingPathEntity> TrainingPaths => Set<TrainingPathEntity>();
    public DbSet<UsageMeterEntity> UsageMeters => Set<UsageMeterEntity>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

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
            entity.HasIndex(x => x.WorkspaceId).HasDatabaseName("syncdev_rooms_workspace_id_idx");
            entity.HasIndex(x => x.ProblemId).HasDatabaseName("syncdev_rooms_problem_id_idx");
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
                        "event_type IN ('code', 'checkpoint', 'restore', 'run', 'test-run', 'settings', 'role', 'ai-patch', 'file-save', 'file-delete', 'mcp-proposal')");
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

        modelBuilder.Entity<UserEntity>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(x => x.UserId);
            entity.Property(x => x.Email).HasMaxLength(256);
            entity.Property(x => x.DisplayName).HasMaxLength(64);
            entity.Property(x => x.Provider).HasMaxLength(32).HasDefaultValue("dev");
            entity.Property(x => x.ProviderSubject).HasMaxLength(256).HasDefaultValue(string.Empty);
            entity.HasIndex(x => x.Email).IsUnique().HasDatabaseName("users_email_uidx");
            entity.HasIndex(x => new { x.Provider, x.ProviderSubject }).HasDatabaseName("users_provider_subject_idx");
        });

        modelBuilder.Entity<WorkspaceEntity>(entity =>
        {
            entity.ToTable("workspaces", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint("ck_workspaces_plan", "plan IN ('free', 'pro', 'team', 'enterprise', 'platform')");
                }
            });
            entity.HasKey(x => x.WorkspaceId);
            entity.Property(x => x.Slug).HasMaxLength(80);
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.Plan).HasMaxLength(24).HasDefaultValue("free");
            entity.HasIndex(x => x.Slug).IsUnique().HasDatabaseName("workspaces_slug_uidx");
        });

        modelBuilder.Entity<WorkspaceMemberEntity>(entity =>
        {
            entity.ToTable("workspace_members", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint(
                        "ck_workspace_members_role",
                        "role IN ('owner', 'admin', 'member', 'interviewer', 'viewer')");
                }
            });
            entity.HasKey(x => new { x.WorkspaceId, x.UserId });
            entity.Property(x => x.Role).HasMaxLength(24).HasDefaultValue("member");
            entity.HasOne(x => x.Workspace)
                .WithMany(w => w.Members)
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.User)
                .WithMany(u => u.Memberships)
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProblemEntity>(entity =>
        {
            entity.ToTable("problems", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint("ck_problems_mode", "mode IN ('interview', 'training', 'debugging')");
                    table.HasCheckConstraint("ck_problems_difficulty", "difficulty IN ('easy', 'medium', 'hard')");
                }
            });
            entity.HasKey(x => x.ProblemId);
            entity.Property(x => x.Slug).HasMaxLength(120);
            entity.Property(x => x.Title).HasMaxLength(160);
            entity.Property(x => x.DescriptionMd).HasMaxLength(100_000).HasDefaultValue(string.Empty);
            entity.Property(x => x.Mode).HasMaxLength(20).HasDefaultValue("interview");
            entity.Property(x => x.DefaultLanguage).HasMaxLength(40).HasDefaultValue("javascript");
            entity.Property(x => x.Difficulty).HasMaxLength(16).HasDefaultValue("medium");
            entity.Property(x => x.StarterCode).HasMaxLength(SessionLimits.CodeMaxLength).HasDefaultValue(string.Empty);
            entity.HasIndex(x => new { x.WorkspaceId, x.Slug }).IsUnique().HasDatabaseName("problems_workspace_slug_uidx");
            entity.HasOne(x => x.Workspace)
                .WithMany(w => w.Problems)
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            // Fail closed: return zero workspace-scoped problem rows when no active tenant is resolved.
            entity.HasQueryFilter(p =>
                _tenantAccessor != null
                && _tenantAccessor.CurrentWorkspaceId != null
                && p.WorkspaceId == _tenantAccessor.CurrentWorkspaceId);
        });

        modelBuilder.Entity<ProblemFileEntity>(entity =>
        {
            entity.ToTable("problem_files");
            entity.HasKey(x => x.ProblemFileId);
            entity.Property(x => x.Path).HasMaxLength(260);
            entity.Property(x => x.Content).HasMaxLength(SessionLimits.CodeMaxLength).HasDefaultValue(string.Empty);
            entity.HasOne(x => x.Problem)
                .WithMany(p => p.Files)
                .HasForeignKey(x => x.ProblemId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasQueryFilter(f =>
                _tenantAccessor != null
                && _tenantAccessor.CurrentWorkspaceId != null
                && f.Problem.WorkspaceId == _tenantAccessor.CurrentWorkspaceId);
        });

        modelBuilder.Entity<ProblemTestEntity>(entity =>
        {
            entity.ToTable("problem_tests");
            entity.HasKey(x => x.ProblemTestId);
            entity.Property(x => x.Label).HasMaxLength(SessionLimits.TestLabelMaxLength);
            entity.Property(x => x.Stdin).HasMaxLength(SessionLimits.TestStdinMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.ExpectedOutput).HasMaxLength(SessionLimits.TestExpectedOutputMaxLength).HasDefaultValue(string.Empty);
            entity.HasOne(x => x.Problem)
                .WithMany(p => p.Tests)
                .HasForeignKey(x => x.ProblemId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasQueryFilter(t =>
                _tenantAccessor != null
                && _tenantAccessor.CurrentWorkspaceId != null
                && t.Problem.WorkspaceId == _tenantAccessor.CurrentWorkspaceId);
        });

        modelBuilder.Entity<ScorecardEntity>(entity =>
        {
            entity.ToTable("scorecards", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint(
                        "ck_scorecards_recommendation",
                        "recommendation IN ('strong-yes', 'yes', 'mixed', 'no')");
                }
            });
            entity.HasKey(x => x.ScorecardId);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.AuthorName).HasMaxLength(64).HasDefaultValue(string.Empty);
            entity.Property(x => x.Recommendation).HasMaxLength(24).HasDefaultValue("yes");
            entity.Property(x => x.Summary).HasMaxLength(20_000).HasDefaultValue(string.Empty);

            var citedProp = entity.Property(x => x.CitedEventIdsJson).HasColumnName("cited_event_ids");
            if (isNpgsql)
            {
                citedProp.HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            }
            else
            {
                citedProp.HasDefaultValue("[]");
            }

            entity.HasIndex(x => x.RoomId).IsUnique().HasDatabaseName("scorecards_room_id_uidx");
            entity.HasOne(x => x.Room)
                .WithOne(r => r.Scorecard)
                .HasForeignKey<ScorecardEntity>(x => x.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReportShareEntity>(entity =>
        {
            entity.ToTable("report_shares");
            entity.HasKey(x => x.ShareId);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.TokenHash).HasMaxLength(128);
            entity.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("report_shares_token_hash_uidx");
            entity.HasIndex(x => new { x.RoomId, x.ExpiresAt }).HasDatabaseName("report_shares_room_expires_idx");
            entity.HasOne(x => x.Room)
                .WithMany(r => r.ReportShares)
                .HasForeignKey(x => x.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RoomFileEntity>(entity =>
        {
            entity.ToTable("room_files", table =>
            {
                if (isNpgsql)
                {
                    table.HasCheckConstraint("ck_room_files_path_safe", "path !~ '^/' AND path !~ '\\.\\.'");
                    table.HasCheckConstraint("ck_room_files_content_max", "char_length(content) <= 100000");
                }
            });

            entity.HasKey(x => x.RoomFileId);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.Path).HasMaxLength(260);
            entity.Property(x => x.Content).HasMaxLength(100_000);
            entity.Property(x => x.Language).HasMaxLength(40).HasDefaultValue("javascript");
            entity.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

            entity.HasIndex(x => new { x.RoomId, x.Path }).IsUnique()
                .HasDatabaseName("room_files_room_id_path_uidx");

            entity.HasOne(x => x.Room)
                .WithMany(r => r.Files)
                .HasForeignKey(x => x.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditLogEntity>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(x => x.AuditId);
            entity.Property(x => x.EventType).HasMaxLength(64);
            entity.Property(x => x.ActorId).HasMaxLength(128).HasDefaultValue(string.Empty);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.CorrelationId).HasMaxLength(128).HasDefaultValue(string.Empty);
            entity.Property(x => x.Detail).HasMaxLength(1000).HasDefaultValue(string.Empty);
            entity.HasIndex(x => new { x.EventType, x.CreatedAt }).HasDatabaseName("audit_logs_type_created_idx");
        });

        modelBuilder.Entity<TrainingPathEntity>(entity =>
        {
            entity.ToTable("training_paths");
            entity.HasKey(x => x.TrainingPathId);
            entity.Property(x => x.Title).HasMaxLength(120);
            entity.Property(x => x.Description).HasMaxLength(2000);
            entity.HasIndex(x => x.WorkspaceId).HasDatabaseName("training_paths_workspace_idx");
            entity.HasQueryFilter(x => _tenantAccessor == null || (_tenantAccessor.CurrentWorkspaceId != null && x.WorkspaceId == _tenantAccessor.CurrentWorkspaceId));
        });

        modelBuilder.Entity<UsageMeterEntity>(entity =>
        {
            entity.ToTable("usage_meters");
            entity.HasKey(x => x.UsageMeterId);
            entity.Property(x => x.DateUtc).HasMaxLength(16);
            entity.HasIndex(x => new { x.WorkspaceId, x.DateUtc }).IsUnique().HasDatabaseName("usage_meters_ws_date_uidx");
        });

        modelBuilder.Entity<DataProtectionKey>(entity =>
        {
            entity.ToTable("data_protection_keys");
        });
    }
}
