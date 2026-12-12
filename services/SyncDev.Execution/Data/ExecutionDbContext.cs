using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;

namespace SyncDev.Execution.Data;

public sealed class EvaluationEntity
{
    public required string EvaluationId { get; set; }
    public required string RoomId { get; set; }
    public string Revision { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public required string CodeSha256 { get; set; }
    public required string TestsSha256 { get; set; }
    public bool Verified { get; set; }
    public int PassedCount { get; set; }
    public int TotalCount { get; set; }
    public string ResultsJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RunLogEntity
{
    public required string RunId { get; set; }
    public required string RoomId { get; set; }
    public string Revision { get; set; } = string.Empty;
    public required string Language { get; set; }
    public required string Status { get; set; }
    public int ExitCode { get; set; }
    public long DurationMs { get; set; }
    public string Stdout { get; set; } = string.Empty;
    public string Stderr { get; set; } = string.Empty;
    public string Provider { get; set; } = "piston";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ExecutionInboxMessageEntity
{
    public required string MessageId { get; set; }
    public required string ConsumerGroup { get; set; }
    public DateTimeOffset ProcessedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ExecutionOutboxMessageEntity
{
    public required string MessageId { get; set; }
    public required string Topic { get; set; }
    public required string PartitionKey { get; set; }

    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "EF Core bytea persistence column.")]
    public required byte[] Payload { get; set; }

    public string CorrelationId { get; set; } = string.Empty;
    public string TraceParent { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

public sealed class ExecutionDbContext : DbContext
{
    public const string SchemaName = "execution";

    public ExecutionDbContext(DbContextOptions<ExecutionDbContext> options)
        : base(options)
    {
    }

    public DbSet<EvaluationEntity> Evaluations => Set<EvaluationEntity>();
    public DbSet<RunLogEntity> RunLogs => Set<RunLogEntity>();
    public DbSet<ExecutionInboxMessageEntity> InboxMessages => Set<ExecutionInboxMessageEntity>();
    public DbSet<ExecutionOutboxMessageEntity> OutboxMessages => Set<ExecutionOutboxMessageEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema(SchemaName);
        var isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        modelBuilder.Entity<EvaluationEntity>(entity =>
        {
            entity.ToTable("evaluations");
            entity.HasKey(x => x.EvaluationId);
            entity.Property(x => x.EvaluationId).HasMaxLength(160);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.Revision).HasMaxLength(160);
            entity.Property(x => x.Language).HasMaxLength(40);
            entity.Property(x => x.CodeSha256).HasMaxLength(64);
            entity.Property(x => x.TestsSha256).HasMaxLength(64);

            var resultsProp = entity.Property(x => x.ResultsJson).HasColumnName("results");
            if (isNpgsql)
            {
                resultsProp.HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            }
            else
            {
                resultsProp.HasDefaultValue("[]");
            }

            entity.HasIndex(x => new { x.RoomId, x.CreatedAt })
                .IsDescending(false, true)
                .HasDatabaseName("executions_evaluations_room_created_idx");
        });

        modelBuilder.Entity<RunLogEntity>(entity =>
        {
            entity.ToTable("run_logs");
            entity.HasKey(x => x.RunId);
            entity.Property(x => x.RunId).HasMaxLength(160);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.Revision).HasMaxLength(160);
            entity.Property(x => x.Language).HasMaxLength(40);
            entity.Property(x => x.Status).HasMaxLength(20);
            entity.Property(x => x.Stdout).HasMaxLength(SessionLimits.RunOutputMetadataMaxLength);
            entity.Property(x => x.Stderr).HasMaxLength(SessionLimits.RunOutputMetadataMaxLength);
            entity.Property(x => x.Provider).HasMaxLength(64);
            entity.HasIndex(x => new { x.RoomId, x.CreatedAt })
                .IsDescending(false, true)
                .HasDatabaseName("execution_run_logs_room_created_idx");
        });

        modelBuilder.Entity<ExecutionInboxMessageEntity>(entity =>
        {
            entity.ToTable("inbox_messages");
            entity.HasKey(x => new { x.MessageId, x.ConsumerGroup });
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.ConsumerGroup).HasMaxLength(120);
        });

        modelBuilder.Entity<ExecutionOutboxMessageEntity>(entity =>
        {
            entity.ToTable("outbox_messages");
            entity.HasKey(x => x.MessageId);
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.Topic).HasMaxLength(160);
            entity.Property(x => x.PartitionKey).HasMaxLength(SessionLimits.RoomIdMaxLength);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.TraceParent).HasMaxLength(256);
            entity.Property(x => x.LastError).HasMaxLength(2000);
            entity.HasIndex(x => new { x.ProcessedAtUtc, x.CreatedAtUtc })
                .HasDatabaseName("execution_outbox_unprocessed_idx");
        });
    }
}
