using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Knowledge.Data;

namespace SyncDev.Knowledge.Services;

public sealed class KnowledgeGrpcService : KnowledgeGrpc.KnowledgeGrpcBase
{
    private readonly KnowledgeDbContext _db;
    private readonly HybridSearchService _search;
    private readonly IKnowledgeSearch _querySearch;

    public KnowledgeGrpcService(
        KnowledgeDbContext db,
        HybridSearchService search,
        IKnowledgeSearch? querySearch = null)
    {
        _db = db;
        _search = search;
        _querySearch = querySearch ?? search;
    }

    public override async Task<KnowledgeSearchResponse> Search(
        KnowledgeSearchRequest request,
        ServerCallContext context)
    {
        var hits = await _querySearch.SearchAsync(request, context.CancellationToken);
        var resp = new KnowledgeSearchResponse();
        resp.Hits.AddRange(hits);
        return resp;
    }

    public override async Task<IngestDocumentResponse> IngestDocument(
        IngestDocumentRequest request,
        ServerCallContext context)
    {
        try
        {
            return await _search.IngestAsync(request, context.CancellationToken);
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    public override async Task<ListDocumentsResponse> ListDocuments(
        ListDocumentsRequest request,
        ServerCallContext context)
    {
        var workspaceId = request.WorkspaceId?.Trim() ?? string.Empty;
        var docs = await _db.Documents
            .AsNoTracking()
            .Where(d => (workspaceId != "" && d.WorkspaceId == workspaceId) || d.Scope == "global")
            .OrderByDescending(d => d.UpdatedAt)
            .Select(d => new KnowledgeDocumentSummary
            {
                DocumentId = d.DocumentId.ToString(),
                Title = d.Title,
                Scope = d.Scope,
                Visibility = d.Visibility,
                SourceType = d.SourceType,
                ChunkCount = d.Chunks.Count,
                UpdatedAtUtc = d.UpdatedAt.ToString("O"),
            })
            .ToListAsync(context.CancellationToken);

        var resp = new ListDocumentsResponse();
        resp.Documents.AddRange(docs);
        return resp;
    }

    public override async Task<KnowledgeOperationAck> DeleteDocument(
        DeleteDocumentRequest request,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.DocumentId, out var docId))
        {
            return new KnowledgeOperationAck { Ok = false, Message = "Invalid document ID." };
        }

        var workspaceId = request.WorkspaceId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(workspaceId))
        {
            return new KnowledgeOperationAck { Ok = false, Message = "Workspace ID is required." };
        }

        var existing = await _db.Documents
            .FirstOrDefaultAsync(d => d.DocumentId == docId && d.WorkspaceId == workspaceId && d.Scope != "global", context.CancellationToken);
        if (existing is null)
        {
            return new KnowledgeOperationAck { Ok = false, Message = "Document not found." };
        }

        _db.Documents.Remove(existing);
        await _db.SaveChangesAsync(context.CancellationToken);
        return new KnowledgeOperationAck { Ok = true, Message = "Deleted." };
    }
}
