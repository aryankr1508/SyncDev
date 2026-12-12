using System.Globalization;
using System.Text;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/knowledge")]
public sealed class KnowledgeController : ControllerBase
{
    private const int MaxUploadBytes = 512 * 1024;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt", ".cs", ".js", ".jsx", ".ts", ".tsx", ".py", ".java", ".go", ".rs", ".cpp", ".c", ".sql", ".json", ".yaml", ".yml",
    };

    private readonly CoreDbContext _db;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly KnowledgeGrpc.KnowledgeGrpcClient _knowledge;

    public KnowledgeController(
        CoreDbContext db,
        WorkspaceContextService workspaceContext,
        KnowledgeGrpc.KnowledgeGrpcClient knowledge)
    {
        _db = db;
        _workspaceContext = workspaceContext;
        _knowledge = knowledge;
    }

    public sealed record CreateKnowledgeDocRequest(
        string Title,
        string Content,
        string? Scope = "workspace",
        string? Visibility = "all",
        string? SourceType = "upload",
        string? RoomId = null,
        string? FileName = null);

    public sealed record SearchKnowledgeRequest(
        string Query,
        string? RoomId = null,
        int TopK = 5);

    [HttpGet]
    public async Task<IActionResult> ListDocuments(Guid workspaceId, CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null)
        {
            return Forbid();
        }

        try
        {
            var reply = await _knowledge.ListDocumentsAsync(
                new ListDocumentsRequest { WorkspaceId = workspaceId.ToString() },
                cancellationToken: cancellationToken);

            var canSeeHostOnly = !string.Equals(auth.Value.Membership.Role, "viewer", StringComparison.OrdinalIgnoreCase);
            var docs = reply.Documents
                .Where(d => canSeeHostOnly || !string.Equals(d.Visibility, "host-only", StringComparison.OrdinalIgnoreCase))
                .Select(d => new
                {
                    documentId = d.DocumentId,
                    title = d.Title,
                    scope = d.Scope,
                    visibility = d.Visibility,
                    sourceType = d.SourceType,
                    chunkCount = d.ChunkCount,
                    updatedAtUtc = d.UpdatedAtUtc,
                });

            return Ok(new { documents = docs });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpPost]
    public async Task<IActionResult> IngestDocument(
        Guid workspaceId,
        [FromBody] CreateKnowledgeDocRequest request,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !CanManageKnowledge(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Content))
        {
            return BadRequest(new { message = "Title and content are required." });
        }

        var scope = string.Equals(request.Scope, "room", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(request.RoomId)
            ? "room"
            : "workspace";
        var visibility = string.Equals(request.Visibility, "host-only", StringComparison.OrdinalIgnoreCase)
            ? "host-only"
            : "all";
        var sourceType = request.SourceType?.Trim().ToLowerInvariant() switch
        {
            "docs" => "docs",
            "incident" => "incident",
            _ => "upload",
        };

        try
        {
            var reply = await _knowledge.IngestDocumentAsync(
                new IngestDocumentRequest
                {
                    WorkspaceId = workspaceId.ToString(),
                    Scope = scope,
                    Visibility = visibility,
                    SourceType = sourceType,
                    Title = request.Title.Trim(),
                    RoomId = scope == "room" ? request.RoomId!.Trim() : string.Empty,
                    Content = request.Content,
                    FileName = Path.GetFileName(request.FileName ?? "document.md"),
                    CreatedByUserId = userId.Value.ToString(),
                },
                cancellationToken: cancellationToken);

            await _workspaceContext.RecordAuditAsync(
                "knowledge.ingested",
                userId.Value.ToString(),
                scope == "room" ? request.RoomId?.Trim() : null,
                workspaceId,
                HttpContext.TraceIdentifier,
                $"title={request.Title.Trim()} chunks={reply.ChunkCount}",
                cancellationToken);

            return StatusCode(StatusCodes.Status201Created, new
            {
                documentId = reply.DocumentId,
                chunkCount = reply.ChunkCount,
                embeddingModel = reply.EmbeddingModel,
            });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadBytes + 16_384)]
    public async Task<IActionResult> UploadFile(
        Guid workspaceId,
        [FromForm] IFormFile file,
        [FromForm] string? title,
        [FromForm] string? visibility,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !CanManageKnowledge(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { message = "A non-empty file is required." });
        }

        if (file.Length > MaxUploadBytes)
        {
            return BadRequest(new { message = $"Uploaded file exceeds {MaxUploadBytes / 1024} KB limit." });
        }

        var safeName = Path.GetFileName(file.FileName);
        var ext = Path.GetExtension(safeName);
        if (string.IsNullOrEmpty(ext) || !AllowedExtensions.Contains(ext))
        {
            return BadRequest(new { message = $"Unsupported file extension '{ext}'." });
        }

        string content;
        using (var ms = new MemoryStream())
        {
            await file.CopyToAsync(ms, cancellationToken);
            var bytes = ms.ToArray();
            if (Array.IndexOf(bytes, (byte)0) >= 0)
            {
                return BadRequest(new { message = "Binary files are not permitted in the knowledge base." });
            }

            content = Encoding.UTF8.GetString(bytes);
        }

        var resolvedVisibility = string.Equals(visibility, "host-only", StringComparison.OrdinalIgnoreCase)
            ? "host-only"
            : "all";
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? safeName : title.Trim();

        try
        {
            var reply = await _knowledge.IngestDocumentAsync(
                new IngestDocumentRequest
                {
                    WorkspaceId = workspaceId.ToString(),
                    Scope = "workspace",
                    Visibility = resolvedVisibility,
                    SourceType = "upload",
                    Title = resolvedTitle,
                    Content = content,
                    FileName = safeName,
                    CreatedByUserId = userId.Value.ToString(),
                },
                cancellationToken: cancellationToken);

            await _workspaceContext.RecordAuditAsync(
                "knowledge.uploaded",
                userId.Value.ToString(),
                null,
                workspaceId,
                HttpContext.TraceIdentifier,
                $"file={safeName} chunks={reply.ChunkCount}",
                cancellationToken);

            return StatusCode(StatusCodes.Status201Created, new
            {
                documentId = reply.DocumentId,
                chunkCount = reply.ChunkCount,
                embeddingModel = reply.EmbeddingModel,
            });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpPost("search")]
    public async Task<IActionResult> Search(
        Guid workspaceId,
        [FromBody] SearchKnowledgeRequest request,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null)
        {
            return Forbid();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Query))
        {
            return BadRequest(new { message = "Search query is required." });
        }

        try
        {
            var callerRole = string.Equals(auth.Value.Membership.Role, "viewer", StringComparison.OrdinalIgnoreCase)
                ? "participant"
                : "host";
            var reply = await _knowledge.SearchAsync(
                new KnowledgeSearchRequest
                {
                    WorkspaceId = workspaceId.ToString(),
                    RoomId = request.RoomId?.Trim() ?? string.Empty,
                    CallerRole = callerRole,
                    Query = request.Query.Trim(),
                    TopK = Math.Clamp(request.TopK, 1, 20),
                },
                cancellationToken: cancellationToken);

            return Ok(new
            {
                hits = reply.Hits.Select(h => new
                {
                    chunkId = h.ChunkId,
                    documentId = h.DocumentId,
                    title = h.Title,
                    content = h.Content,
                    rrfScore = h.RrfScore,
                    sourceType = h.SourceType,
                    headingPath = h.HeadingPath,
                }),
            });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpPost("index-problems")]
    public async Task<IActionResult> IndexWorkspaceProblems(Guid workspaceId, CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !CanManageKnowledge(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        // Security invariant: NEVER query or index ProblemTests (especially hidden tests).
        var problems = await _db.Problems
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId)
            .Include(p => p.Files)
            .ToListAsync(cancellationToken);

        var indexedCount = 0;
        try
        {
            foreach (var problem in problems)
            {
                var sb = new StringBuilder();
                sb.AppendLine(CultureInfo.InvariantCulture, $"# {problem.Title}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Difficulty: {problem.Difficulty} | Language: {problem.DefaultLanguage}");
                sb.AppendLine();
                sb.AppendLine("## Problem Statement");
                sb.AppendLine(problem.DescriptionMd);

                if (!string.IsNullOrWhiteSpace(problem.StarterCode))
                {
                    sb.AppendLine();
                    sb.AppendLine("## Starter Code");
                    sb.AppendLine("```");
                    sb.AppendLine(problem.StarterCode);
                    sb.AppendLine("```");
                }

                if (problem.Files.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("## Starter Template");
                    foreach (var file in problem.Files.OrderBy(f => f.SortOrder))
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture, $"### {file.Path}");
                        sb.AppendLine("```");
                        sb.AppendLine(file.Content);
                        sb.AppendLine("```");
                    }
                }

                await _knowledge.IngestDocumentAsync(
                    new IngestDocumentRequest
                    {
                        WorkspaceId = workspaceId.ToString(),
                        Scope = "workspace",
                        Visibility = "all",
                        SourceType = "problem",
                        Title = $"Problem: {problem.Title}",
                        Content = sb.ToString(),
                        FileName = $"{problem.Slug}.md",
                        CreatedByUserId = userId.Value.ToString(),
                    },
                    cancellationToken: cancellationToken);
                indexedCount++;
            }

            await _workspaceContext.RecordAuditAsync(
                "knowledge.indexed_problems",
                userId.Value.ToString(),
                null,
                workspaceId,
                HttpContext.TraceIdentifier,
                $"count={indexedCount}",
                cancellationToken);

            return Ok(new { indexedCount });
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    [HttpDelete("{documentId}")]
    public async Task<IActionResult> DeleteDocument(
        Guid workspaceId,
        string documentId,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !CanManageKnowledge(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        try
        {
            var reply = await _knowledge.DeleteDocumentAsync(
                new DeleteDocumentRequest
                {
                    WorkspaceId = workspaceId.ToString(),
                    DocumentId = documentId,
                },
                cancellationToken: cancellationToken);

            if (!reply.Ok)
            {
                return NotFound(new { message = reply.Message });
            }

            await _workspaceContext.RecordAuditAsync(
                "knowledge.deleted",
                userId.Value.ToString(),
                null,
                workspaceId,
                HttpContext.TraceIdentifier,
                $"documentId={documentId}",
                cancellationToken);

            return NoContent();
        }
        catch (RpcException ex)
        {
            return MapRpcError(ex);
        }
    }

    private static bool CanManageKnowledge(string role) =>
        string.Equals(role, "owner", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "author", StringComparison.OrdinalIgnoreCase);

    private ObjectResult MapRpcError(RpcException ex) => ex.StatusCode switch
    {
        Grpc.Core.StatusCode.InvalidArgument => BadRequest(new { message = ex.Status.Detail }),
        Grpc.Core.StatusCode.PermissionDenied => StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Status.Detail }),
        _ => StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "SyncDev Knowledge service is temporarily unavailable." }),
    };
}
