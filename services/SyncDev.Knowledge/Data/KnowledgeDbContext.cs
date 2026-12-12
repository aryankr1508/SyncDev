using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pgvector;
using SyncDev.Domain.Primitives;
using SyncDev.Knowledge.Data.Entities;

namespace SyncDev.Knowledge.Data;

public sealed class KnowledgeDbContext : DbContext
{
    public const string SchemaName = "knowledge";
    public const string FixedEmbeddingModel = "nomic-embed-text";
    public const int FixedEmbeddingDimensions = 768;

    public KnowledgeDbContext(DbContextOptions<KnowledgeDbContext> options)
        : base(options)
    {
    }

    public DbSet<DocumentEntity> Documents => Set<DocumentEntity>();
    public DbSet<DocumentChunkEntity> Chunks => Set<DocumentChunkEntity>();
    public DbSet<KnowledgeInboxMessageEntity> InboxMessages => Set<KnowledgeInboxMessageEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(SchemaName);

        var isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        if (isNpgsql)
        {
            modelBuilder.HasPostgresExtension("vector");
        }

        modelBuilder.Entity<DocumentEntity>(entity =>
        {
            entity.ToTable("documents");
            entity.HasKey(x => x.DocumentId);
            entity.Property(x => x.WorkspaceId).HasMaxLength(128);
            entity.Property(x => x.Scope).HasMaxLength(24).HasDefaultValue("workspace");
            entity.Property(x => x.Visibility).HasMaxLength(24).HasDefaultValue("all");
            entity.Property(x => x.SourceType).HasMaxLength(32).HasDefaultValue("upload");
            entity.Property(x => x.Title).HasMaxLength(200);
            entity.Property(x => x.RoomId).HasMaxLength(SessionLimits.RoomIdMaxLength).HasDefaultValue(string.Empty);
            entity.Property(x => x.ContentHash).HasMaxLength(64);
            entity.Property(x => x.CreatedByUserId).HasMaxLength(128).HasDefaultValue(string.Empty);
            entity.HasIndex(x => new { x.WorkspaceId, x.Scope, x.Visibility })
                .HasDatabaseName("knowledge_documents_security_idx");
            entity.HasIndex(x => new { x.WorkspaceId, x.ContentHash })
                .HasDatabaseName("knowledge_documents_hash_idx");
        });

        modelBuilder.Entity<DocumentChunkEntity>(entity =>
        {
            entity.ToTable("chunks");
            entity.HasKey(x => x.ChunkId);
            entity.Property(x => x.HeadingPath).HasMaxLength(240).HasDefaultValue(string.Empty);
            entity.Property(x => x.SymbolName).HasMaxLength(160).HasDefaultValue(string.Empty);
            entity.Property(x => x.Content).HasMaxLength(16_000);
            entity.Property(x => x.EmbeddingModel).HasMaxLength(64).HasDefaultValue(FixedEmbeddingModel);

            var embProp = entity.Property(x => x.Embedding);
            if (isNpgsql)
            {
                embProp.HasColumnType($"vector({FixedEmbeddingDimensions})");
            }
            else
            {
                var converter = new ValueConverter<Vector?, string?>(
                    v => v == null ? null : string.Join(',', v.ToArray().Select(f => f.ToString("R", CultureInfo.InvariantCulture))),
                    s => string.IsNullOrWhiteSpace(s)
                        ? null
                        : new Vector(s.Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => float.Parse(p, CultureInfo.InvariantCulture))
                            .ToArray()));
                embProp.HasConversion(converter);
            }

            entity.HasIndex(x => new { x.DocumentId, x.ChunkOrder })
                .HasDatabaseName("knowledge_chunks_doc_order_idx");

            entity.HasOne(x => x.Document)
                .WithMany(d => d.Chunks)
                .HasForeignKey(x => x.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<KnowledgeInboxMessageEntity>(entity =>
        {
            entity.ToTable("inbox_messages");
            entity.HasKey(x => new { x.MessageId, x.ConsumerGroup });
            entity.Property(x => x.MessageId).HasMaxLength(160);
            entity.Property(x => x.ConsumerGroup).HasMaxLength(120);
        });
    }
}
