using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Pgvector;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Knowledge.Data;
using SyncDev.Knowledge.Data.Entities;

namespace SyncDev.Knowledge.Services;

public sealed class HybridSearchService : IKnowledgeSearch
{
    private const double RrfConstantK = 60.0;

    private readonly KnowledgeDbContext _db;
    private readonly IKnowledgeEmbeddingService _embeddings;
    private readonly TimeProvider _timeProvider;

    public HybridSearchService(
        KnowledgeDbContext db,
        IKnowledgeEmbeddingService embeddings,
        TimeProvider timeProvider)
    {
        _db = db;
        _embeddings = embeddings;
        _timeProvider = timeProvider;
    }

    public async Task<IngestDocumentResponse> IngestAsync(
        IngestDocumentRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (valid, error) = DocumentChunker.ValidateDocumentInput(request.Title, request.Content, request.FileName);
        if (!valid)
        {
            throw new ArgumentException(error ?? "Invalid knowledge document.");
        }

        var scope = request.Scope?.Trim().ToLowerInvariant() switch
        {
            "global" => "global",
            "room" => "room",
            _ => "workspace",
        };
        var visibility = string.Equals(request.Visibility, "host-only", StringComparison.OrdinalIgnoreCase)
            ? "host-only"
            : "all";
        var sourceType = request.SourceType?.Trim().ToLowerInvariant() switch
        {
            "problem" => "problem",
            "incident" => "incident",
            "docs" => "docs",
            _ => "upload",
        };

        var workspaceId = string.IsNullOrWhiteSpace(request.WorkspaceId) ? "anonymous" : request.WorkspaceId.Trim();
        var roomId = request.RoomId?.Trim() ?? string.Empty;
        var title = request.Title.Trim()[..Math.Min(request.Title.Trim().Length, 200)];
        var contentHash = SecretHasher.Hash(request.Content);

        var existing = await _db.Documents
            .Include(d => d.Chunks)
            .FirstOrDefaultAsync(
                d => d.WorkspaceId == workspaceId
                    && d.Scope == scope
                    && d.RoomId == roomId
                    && d.Title == title
                    && d.SourceType == sourceType,
                cancellationToken);

        if (existing is not null && string.Equals(existing.ContentHash, contentHash, StringComparison.Ordinal))
        {
            return new IngestDocumentResponse
            {
                DocumentId = existing.DocumentId.ToString(),
                ChunkCount = existing.Chunks.Count,
                EmbeddingModel = KnowledgeDbContext.FixedEmbeddingModel,
            };
        }

        var drafts = DocumentChunker.ChunkDocument(request.Content, request.FileName, sourceType);
        var doc = new DocumentEntity
        {
            DocumentId = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Scope = scope,
            Visibility = visibility,
            SourceType = sourceType,
            Title = title,
            RoomId = roomId,
            ContentHash = contentHash,
            ContentSizeBytes = System.Text.Encoding.UTF8.GetByteCount(request.Content),
            CreatedByUserId = request.CreatedByUserId?.Trim() ?? string.Empty,
            UpdatedAt = _timeProvider.GetUtcNow(),
        };

        foreach (var draft in drafts)
        {
            var vector = await _embeddings.EmbedAsync(draft.Content, cancellationToken);
            doc.Chunks.Add(new DocumentChunkEntity
            {
                ChunkId = Guid.NewGuid(),
                DocumentId = doc.DocumentId,
                ChunkOrder = draft.Order,
                HeadingPath = draft.HeadingPath,
                SymbolName = draft.SymbolName,
                Content = draft.Content,
                TokenCount = draft.TokenCount,
                Embedding = vector,
                EmbeddingModel = KnowledgeDbContext.FixedEmbeddingModel,
            });
        }

        if (_db.Database.IsRelational())
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
                if (existing is not null)
                {
                    _db.Documents.Remove(existing);
                    await _db.SaveChangesAsync(cancellationToken);
                }

                _db.Documents.Add(doc);
                await _db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            });
        }
        else
        {
            if (existing is not null)
            {
                _db.Documents.Remove(existing);
                await _db.SaveChangesAsync(cancellationToken);
            }

            _db.Documents.Add(doc);
            await _db.SaveChangesAsync(cancellationToken);
        }

        return new IngestDocumentResponse
        {
            DocumentId = doc.DocumentId.ToString(),
            ChunkCount = doc.Chunks.Count,
            EmbeddingModel = KnowledgeDbContext.FixedEmbeddingModel,
        };
    }

    public async Task<IReadOnlyList<KnowledgeChunkHit>> SearchAsync(
        KnowledgeSearchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var query = request.Query?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var workspaceId = request.WorkspaceId?.Trim() ?? string.Empty;
        var roomId = request.RoomId?.Trim() ?? string.Empty;
        var callerRole = string.Equals(request.CallerRole, "host", StringComparison.OrdinalIgnoreCase)
            ? "host"
            : "participant";
        var sourceFilter = request.ModeFilter?.Trim().ToLowerInvariant() ?? string.Empty;
        var topK = Math.Clamp(request.TopK <= 0 ? 5 : request.TopK, 1, 20);
        var queryVec = await _embeddings.EmbedAsync(query, cancellationToken);

        if (_db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            return await SearchPostgresRrfAsync(workspaceId, roomId, callerRole, sourceFilter, query, queryVec, topK, cancellationToken);
        }

        return await SearchInMemoryRrfAsync(workspaceId, roomId, callerRole, sourceFilter, query, queryVec, topK, cancellationToken);
    }

    private const double MinCosineSimilarity = 0.25;

    private async Task<IReadOnlyList<KnowledgeChunkHit>> SearchPostgresRrfAsync(
        string workspaceId,
        string roomId,
        string callerRole,
        string sourceFilter,
        string query,
        Vector queryVec,
        int topK,
        CancellationToken cancellationToken)
    {
        var conn = (NpgsqlConnection)_db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
        {
            await conn.OpenAsync(cancellationToken);
        }

        const string sql = """
            WITH authorized_docs AS (
                SELECT document_id, title, source_type
                FROM knowledge.documents
                WHERE (
                        scope = 'global'
                        OR (@workspace_id <> '' AND workspace_id = @workspace_id)
                        OR (scope = 'room' AND workspace_id = 'global' AND @room_id <> '' AND room_id = @room_id)
                      )
                  AND (visibility = 'all' OR @caller_role = 'host')
                  AND (room_id = '' OR (@room_id <> '' AND room_id = @room_id))
                  AND (@source_filter = '' OR source_type = @source_filter)
            ),
            vec_ranked AS (
                SELECT c.chunk_id,
                       ROW_NUMBER() OVER (ORDER BY c.embedding <=> CAST(@query_vec AS vector) ASC) AS rank_pos
                FROM knowledge.chunks c
                INNER JOIN authorized_docs d ON d.document_id = c.document_id
                WHERE c.embedding IS NOT NULL
                  AND (1.0 - (c.embedding <=> CAST(@query_vec AS vector))) >= @min_similarity
                ORDER BY c.embedding <=> CAST(@query_vec AS vector) ASC
                LIMIT 40
            ),
            fts_ranked AS (
                SELECT c.chunk_id,
                       ROW_NUMBER() OVER (ORDER BY ts_rank_cd(to_tsvector('english', c.content), websearch_to_tsquery('english', @query_text)) DESC) AS rank_pos
                FROM knowledge.chunks c
                INNER JOIN authorized_docs d ON d.document_id = c.document_id
                WHERE to_tsvector('english', c.content) @@ websearch_to_tsquery('english', @query_text)
                LIMIT 40
            ),
            fused AS (
                SELECT COALESCE(v.chunk_id, f.chunk_id) AS chunk_id,
                       COALESCE(1.0 / (@rrf_k + v.rank_pos), 0.0) + COALESCE(1.0 / (@rrf_k + f.rank_pos), 0.0) AS rrf_score
                FROM vec_ranked v
                FULL OUTER JOIN fts_ranked f ON v.chunk_id = f.chunk_id
            )
            SELECT c.chunk_id,
                   d.document_id,
                   d.title,
                   c.content,
                   f.rrf_score,
                   d.source_type,
                   c.heading_path
            FROM fused f
            INNER JOIN knowledge.chunks c ON c.chunk_id = f.chunk_id
            INNER JOIN authorized_docs d ON d.document_id = c.document_id
            ORDER BY f.rrf_score DESC
            LIMIT @top_k;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("workspace_id", workspaceId);
        cmd.Parameters.AddWithValue("room_id", roomId);
        cmd.Parameters.AddWithValue("caller_role", callerRole);
        cmd.Parameters.AddWithValue("source_filter", sourceFilter);
        cmd.Parameters.AddWithValue("min_similarity", MinCosineSimilarity);
        cmd.Parameters.AddWithValue("query_text", query);
        var vecLiteral = "[" + string.Join(',', queryVec.ToArray().Select(f => f.ToString("R", CultureInfo.InvariantCulture))) + "]";
        cmd.Parameters.Add(new NpgsqlParameter("query_vec", NpgsqlDbType.Text) { Value = vecLiteral });
        cmd.Parameters.AddWithValue("rrf_k", RrfConstantK);
        cmd.Parameters.AddWithValue("top_k", topK);

        var hits = new List<KnowledgeChunkHit>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            hits.Add(new KnowledgeChunkHit
            {
                ChunkId = reader.GetGuid(0).ToString(),
                DocumentId = reader.GetGuid(1).ToString(),
                Title = reader.GetString(2),
                Content = reader.GetString(3),
                RrfScore = reader.GetDouble(4),
                SourceType = reader.GetString(5),
                HeadingPath = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
            });
        }

        return hits;
    }

    private async Task<IReadOnlyList<KnowledgeChunkHit>> SearchInMemoryRrfAsync(
        string workspaceId,
        string roomId,
        string callerRole,
        string sourceFilter,
        string query,
        Vector queryVec,
        int topK,
        CancellationToken cancellationToken)
    {
        // Security filters applied strictly BEFORE scoring/ranking.
        var authorizedChunks = await _db.Chunks
            .AsNoTracking()
            .Include(c => c.Document)
            .Where(c => (c.Document.Scope == "global"
                    || (workspaceId != "" && c.Document.WorkspaceId == workspaceId)
                    || (c.Document.Scope == "room" && c.Document.WorkspaceId == "global" && roomId != "" && c.Document.RoomId == roomId))
                && (c.Document.Visibility == "all" || callerRole == "host")
                && (c.Document.RoomId == "" || (roomId != "" && c.Document.RoomId == roomId))
                && (sourceFilter == "" || c.Document.SourceType == sourceFilter))
            .ToListAsync(cancellationToken);

        if (authorizedChunks.Count == 0)
        {
            return [];
        }

        var queryArray = queryVec.ToArray();
        var terms = query.ToLowerInvariant().Split([' ', '\t', '\n', ',', '.'], StringSplitOptions.RemoveEmptyEntries);

        var vecOrdered = authorizedChunks
            .Select(c => (Chunk: c, Sim: c.Embedding is null ? 0.0 : Cosine(queryArray, c.Embedding.ToArray())))
            .Where(x => x.Sim >= MinCosineSimilarity)
            .OrderByDescending(x => x.Sim)
            .Take(40)
            .Select((x, idx) => new { x.Chunk.ChunkId, Rank = idx + 1 })
            .ToDictionary(x => x.ChunkId, x => x.Rank);

        var ftsOrdered = authorizedChunks
            .Select(c =>
            {
                var lower = c.Content.ToLowerInvariant();
                var matches = terms.Count(t => lower.Contains(t, StringComparison.Ordinal));
                return (Chunk: c, Matches: matches);
            })
            .Where(x => x.Matches > 0)
            .OrderByDescending(x => x.Matches)
            .Take(40)
            .Select((x, idx) => new { x.Chunk.ChunkId, Rank = idx + 1 })
            .ToDictionary(x => x.ChunkId, x => x.Rank);

        return authorizedChunks
            .Select(c =>
            {
                var vecScore = vecOrdered.TryGetValue(c.ChunkId, out var vr) ? 1.0 / (RrfConstantK + vr) : 0.0;
                var ftsScore = ftsOrdered.TryGetValue(c.ChunkId, out var fr) ? 1.0 / (RrfConstantK + fr) : 0.0;
                return (Chunk: c, Score: vecScore + ftsScore);
            })
            .Where(x => x.Score > 0.0)
            .OrderByDescending(x => x.Score)
            .Take(topK)
            .Select(x => new KnowledgeChunkHit
            {
                ChunkId = x.Chunk.ChunkId.ToString(),
                DocumentId = x.Chunk.DocumentId.ToString(),
                Title = x.Chunk.Document.Title,
                Content = x.Chunk.Content,
                RrfScore = x.Score,
                SourceType = x.Chunk.Document.SourceType,
                HeadingPath = x.Chunk.HeadingPath,
            })
            .ToList();
    }

    private static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0)
        {
            return 0.0;
        }

        double dot = 0;
        double na = 0;
        double nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        var denom = Math.Sqrt(na) * Math.Sqrt(nb);
        return denom > 0 ? dot / denom : 0.0;
    }
}
