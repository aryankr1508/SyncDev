using Pgvector;

namespace SyncDev.Knowledge.Data.Entities;

public sealed class DocumentEntity
{
    public Guid DocumentId { get; set; }
    public required string WorkspaceId { get; set; }
    public string Scope { get; set; } = "workspace"; // workspace | room | global
    public string Visibility { get; set; } = "all"; // all | host-only
    public string SourceType { get; set; } = "upload"; // problem | upload | incident | docs
    public string Title { get; set; } = string.Empty;
    public string RoomId { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public int ContentSizeBytes { get; set; }
    public string CreatedByUserId { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<DocumentChunkEntity> Chunks { get; } = [];
}

public sealed class DocumentChunkEntity
{
    public Guid ChunkId { get; set; }
    public Guid DocumentId { get; set; }
    public int ChunkOrder { get; set; }
    public string HeadingPath { get; set; } = string.Empty;
    public string SymbolName { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public int TokenCount { get; set; }
    public Vector? Embedding { get; set; }
    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    public DocumentEntity Document { get; set; } = null!;
}

public sealed class KnowledgeInboxMessageEntity
{
    public required string MessageId { get; set; }
    public required string ConsumerGroup { get; set; }
    public DateTimeOffset ProcessedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
