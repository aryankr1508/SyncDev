using System.Net.Http.Json;
using System.Text.Json;
using SyncDev.Contracts.Knowledge.V1;

namespace SyncDev.Knowledge.Services;

public interface IKnowledgeSearch
{
    Task<IReadOnlyList<KnowledgeChunkHit>> SearchAsync(
        KnowledgeSearchRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Optional Azure AI Search adapter behind IKnowledgeSearch. Disabled when AI:LocalModelsOnly=true.
/// </summary>
public sealed class AzureAiSearchService : IKnowledgeSearch
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _config;

    public AzureAiSearchService(IHttpClientFactory httpFactory, IConfiguration config)
    {
        _httpFactory = httpFactory;
        _config = config;
    }

    public static string BuildODataFilter(KnowledgeSearchRequest request)
    {
        var safeWorkspace = (request.WorkspaceId ?? string.Empty).Replace("'", "''", StringComparison.Ordinal);
        var parts = new List<string>
        {
            $"workspace_id eq '{safeWorkspace}'",
        };
        if (!string.Equals(request.CallerRole, "host", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add("visibility eq 'all'");
        }

        return string.Join(" and ", parts);
    }

    public async Task<IReadOnlyList<KnowledgeChunkHit>> SearchAsync(
        KnowledgeSearchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_config.GetValue<bool>("AI:LocalModelsOnly"))
        {
            throw new InvalidOperationException("Azure AI Search adapter is disabled when AI:LocalModelsOnly is enabled.");
        }

        var endpoint = _config["Knowledge:AzureSearch:Endpoint"];
        var indexName = _config["Knowledge:AzureSearch:IndexName"] ?? "syncdev-knowledge";
        var apiKey = _config["Knowledge:AzureSearch:ApiKey"];
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Knowledge:AzureSearch:Endpoint and ApiKey must be configured.");
        }

        var client = _httpFactory.CreateClient("azure-ai-search");
        using var msg = new HttpRequestMessage(
            HttpMethod.Post,
            $"{endpoint.TrimEnd('/')}/indexes/{Uri.EscapeDataString(indexName)}/docs/search?api-version=2024-07-01");
        msg.Headers.TryAddWithoutValidation("api-key", apiKey);
        msg.Content = JsonContent.Create(new
        {
            search = request.Query,
            filter = BuildODataFilter(request),
            top = Math.Clamp(request.TopK <= 0 ? 5 : request.TopK, 1, 20),
        });

        using var resp = await client.SendAsync(msg, cancellationToken);
        resp.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

        var hits = new List<KnowledgeChunkHit>();
        if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                hits.Add(new KnowledgeChunkHit
                {
                    ChunkId = item.TryGetProperty("chunk_id", out var cid) ? cid.GetString() ?? string.Empty : string.Empty,
                    DocumentId = item.TryGetProperty("document_id", out var did) ? did.GetString() ?? string.Empty : string.Empty,
                    Title = item.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty,
                    Content = item.TryGetProperty("content", out var c) ? c.GetString() ?? string.Empty : string.Empty,
                    SourceType = item.TryGetProperty("source_type", out var st) ? st.GetString() ?? "docs" : "docs",
                    HeadingPath = item.TryGetProperty("heading_path", out var hp) ? hp.GetString() ?? string.Empty : string.Empty,
                    RrfScore = item.TryGetProperty("@search.score", out var sc) && sc.TryGetDouble(out var score) ? score : 0.0,
                });
            }
        }

        return hits;
    }
}
