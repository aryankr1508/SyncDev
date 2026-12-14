using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Intelligence.Data.Entities;

namespace SyncDev.Intelligence.Data;

public sealed class IntelligenceDbContext : DbContext, IDataProtectionKeyContext
{
    public const string SchemaName = "ai";

    public IntelligenceDbContext(DbContextOptions<IntelligenceDbContext> options)
        : base(options)
    {
    }

    public DbSet<ProviderConnectionEntity> ProviderConnections => Set<ProviderConnectionEntity>();
    public DbSet<ModelRouteEntity> ModelRoutes => Set<ModelRouteEntity>();
    public DbSet<AiBudgetEntity> Budgets => Set<AiBudgetEntity>();
    public DbSet<UsageLedgerEntity> UsageLedger => Set<UsageLedgerEntity>();
    public DbSet<PatTokenEntity> PatTokens => Set<PatTokenEntity>();
    public DbSet<McpServerAllowlistEntity> McpServers => Set<McpServerAllowlistEntity>();
    public DbSet<CopilotThreadEntity> CopilotThreads => Set<CopilotThreadEntity>();
    public DbSet<CopilotMessageEntity> CopilotMessages => Set<CopilotMessageEntity>();
    public DbSet<AiProposalEntity> AiProposals => Set<AiProposalEntity>();
    public DbSet<AiRunEntity> AiRuns => Set<AiRunEntity>();
    public DbSet<AiRunStepEntity> AiRunSteps => Set<AiRunStepEntity>();
    public DbSet<IntelligenceInboxMessageEntity> InboxMessages => Set<IntelligenceInboxMessageEntity>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(SchemaName);

        var isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        modelBuilder.Entity<ProviderConnectionEntity>(entity =>
        {
            entity.ToTable("provider_connections");
            entity.HasKey(x => x.ProviderConnectionId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
            entity.Property(x => x.OwnerUserId).HasMaxLength(128).HasDefaultValue(string.Empty);
            entity.Property(x => x.Scope).HasMaxLength(24).HasDefaultValue("workspace");
            entity.Property(x => x.ProviderType).HasMaxLength(32);
            entity.Property(x => x.DisplayName).HasMaxLength(120);
            entity.Property(x => x.BaseUrl).HasMaxLength(512);
            entity.Property(x => x.EncryptedApiKey).HasMaxLength(4096).HasDefaultValue(string.Empty);
            entity.Property(x => x.MaskedKey).HasMaxLength(32).HasDefaultValue(string.Empty);
            entity.HasIndex(x => new { x.WorkspaceId, x.Scope }).HasDatabaseName("ai_providers_workspace_idx");
        });

        modelBuilder.Entity<ModelRouteEntity>(entity =>
        {
            entity.ToTable("model_routes");
            entity.HasKey(x => x.ModelRouteId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
            entity.Property(x => x.TaskRoute).HasMaxLength(24);
            entity.Property(x => x.ModelId).HasMaxLength(160);
            entity.HasIndex(x => new { x.WorkspaceId, x.TaskRoute, x.FallbackOrder })
                .HasDatabaseName("ai_model_routes_lookup_idx");
            entity.HasOne(x => x.ProviderConnection)
                .WithMany()
                .HasForeignKey(x => x.ProviderConnectionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiBudgetEntity>(entity =>
        {
            entity.ToTable("budgets");
            entity.HasKey(x => x.WorkspaceId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
        });

        modelBuilder.Entity<UsageLedgerEntity>(entity =>
        {
            entity.ToTable("usage_ledger");
            entity.HasKey(x => x.UsageId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.ProviderType).HasMaxLength(32);
            entity.Property(x => x.ModelId).HasMaxLength(160);
            entity.Property(x => x.EstimatedUsd).HasPrecision(18, 6);
            entity.HasIndex(x => new { x.WorkspaceId, x.CreatedAt }).HasDatabaseName("ai_usage_workspace_idx");
            entity.HasIndex(x => x.RoomId).HasDatabaseName("ai_usage_room_idx");
        });

        modelBuilder.Entity<PatTokenEntity>(entity =>
        {
            entity.ToTable("pat_tokens");
            entity.HasKey(x => x.PatId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
            entity.Property(x => x.OwnerUserId).HasMaxLength(128);
            entity.Property(x => x.Name).HasMaxLength(80);
            entity.Property(x => x.TokenSha256).HasMaxLength(64);
            entity.Property(x => x.TokenPrefix).HasMaxLength(16);
            entity.HasIndex(x => x.TokenSha256).IsUnique().HasDatabaseName("ai_pat_hash_uidx");
            entity.HasIndex(x => new { x.WorkspaceId, x.OwnerUserId }).HasDatabaseName("ai_pat_workspace_owner_idx");
        });

        modelBuilder.Entity<McpServerAllowlistEntity>(entity =>
        {
            entity.ToTable("mcp_servers");
            entity.HasKey(x => x.McpServerId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
            entity.Property(x => x.Name).HasMaxLength(80);
            entity.Property(x => x.BaseUrl).HasMaxLength(500);
            entity.Property(x => x.ApprovedBy).HasMaxLength(128);
            entity.HasIndex(x => new { x.WorkspaceId, x.Name }).IsUnique().HasDatabaseName("ai_mcp_workspace_name_uidx");
        });

        modelBuilder.Entity<CopilotThreadEntity>(entity =>
        {
            entity.ToTable("copilot_threads");
            entity.HasKey(x => x.ThreadId);
            entity.Property(x => x.ThreadId).HasMaxLength(160);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.Visibility).HasMaxLength(16);
            entity.Property(x => x.OwnerClientId).HasMaxLength(SessionLimits.ClientIdMaxLength);
            entity.HasIndex(x => new { x.RoomId, x.Visibility }).HasDatabaseName("ai_threads_room_idx");
        });

        modelBuilder.Entity<CopilotMessageEntity>(entity =>
        {
            entity.ToTable("copilot_messages");
            entity.HasKey(x => x.MessageId);
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.ThreadId).HasMaxLength(160);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.SenderRole).HasMaxLength(16);
            entity.Property(x => x.AuthorName).HasMaxLength(64);
            entity.Property(x => x.CopilotMode).HasMaxLength(16);
            entity.Property(x => x.Content).HasMaxLength(100_000);
            entity.Property(x => x.ProposalJson).HasMaxLength(200_000).HasDefaultValue(string.Empty);
            entity.Property(x => x.ModelUsed).HasMaxLength(160).HasDefaultValue(string.Empty);
            entity.Property(x => x.PromptVersion).HasMaxLength(64).HasDefaultValue(string.Empty);
            entity.HasIndex(x => new { x.ThreadId, x.CreatedAt }).HasDatabaseName("ai_messages_thread_idx");
            entity.HasOne(x => x.Thread)
                .WithMany(t => t.Messages)
                .HasForeignKey(x => x.ThreadId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiProposalEntity>(entity =>
        {
            entity.ToTable("ai_proposals");
            entity.HasKey(x => x.ProposalId);
            entity.Property(x => x.ProposalId).HasMaxLength(160);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.ThreadId).HasMaxLength(160);
            entity.Property(x => x.BaseRevision).HasMaxLength(160);
            entity.Property(x => x.Language).HasMaxLength(40);
            entity.Property(x => x.Status).HasMaxLength(24).HasDefaultValue("pending");
            entity.Property(x => x.VerificationSummary).HasMaxLength(1000).HasDefaultValue(string.Empty);
            entity.Property(x => x.EvaluationId).HasMaxLength(160).HasDefaultValue(string.Empty);
            entity.Property(x => x.CodeSha256).HasMaxLength(64).HasDefaultValue(string.Empty);

            var hunksProp = entity.Property(x => x.HunksJson).HasColumnName("hunks");
            if (isNpgsql)
            {
                hunksProp.HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            }
            else
            {
                hunksProp.HasDefaultValue("[]");
            }

            entity.HasIndex(x => new { x.RoomId, x.Status }).HasDatabaseName("ai_proposals_room_idx");
        });

        modelBuilder.Entity<AiRunEntity>(entity =>
        {
            entity.ToTable("ai_runs");
            entity.HasKey(x => x.AiRunId);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
            entity.Property(x => x.Workflow).HasMaxLength(48);
            entity.Property(x => x.CallerRole).HasMaxLength(24);
            entity.Property(x => x.CallerClientId).HasMaxLength(SessionLimits.ClientIdMaxLength);
            entity.Property(x => x.ModelUsed).HasMaxLength(160);
            entity.Property(x => x.PromptVersion).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(24);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(64);
            entity.Property(x => x.PropertiesJson).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            entity.Property(x => x.LeaseExpiresAt).HasColumnType("timestamp with time zone");
            entity.Property(x => x.ResumeAttempts).HasDefaultValue(0);
            entity.HasIndex(x => x.IdempotencyKey).IsUnique().HasDatabaseName("ai_runs_idempotency_idx");
            entity.HasIndex(x => x.RoomId)
                .IsUnique()
                .HasFilter("status IN ('queued', 'running')")
                .HasDatabaseName("ai_runs_one_active_per_room_idx");
            entity.HasIndex(x => new { x.RoomId, x.CreatedAt }).HasDatabaseName("ai_runs_room_idx");
        });

        modelBuilder.Entity<AiRunStepEntity>(entity =>
        {
            entity.ToTable("ai_run_steps");
            entity.HasKey(x => x.StepId);
            entity.Property(x => x.Kind).HasMaxLength(32);
            entity.Property(x => x.Summary).HasMaxLength(2000);
            entity.HasOne(x => x.AiRun)
                .WithMany(r => r.Steps)
                .HasForeignKey(x => x.AiRunId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IntelligenceInboxMessageEntity>(entity =>
        {
            entity.ToTable("inbox_messages");
            entity.HasKey(x => new { x.MessageId, x.ConsumerGroup });
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.ConsumerGroup).HasMaxLength(120);
        });

        modelBuilder.Entity<DataProtectionKey>(entity =>
        {
            entity.ToTable("data_protection_keys");
        });
    }
}
