using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;
using SyncDev.Intelligence.Security;

namespace SyncDev.Intelligence.Services;

public sealed class McpClientService
{
    private static readonly string[] WriteToolKeywords = ["create", "update", "delete", "write", "push", "merge", "comment", "close", "apply"];

    private readonly IntelligenceDbContext _db;
    private readonly SsrfUrlGuard _ssrfGuard;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _time;

    public McpClientService(
        IntelligenceDbContext db,
        SsrfUrlGuard ssrfGuard,
        IHttpClientFactory httpClientFactory,
        TimeProvider time)
    {
        _db = db;
        _ssrfGuard = ssrfGuard;
        _httpClientFactory = httpClientFactory;
        _time = time;
    }

    public Task<List<McpServerAllowlistEntity>> ListAllowlistAsync(string workspaceId, CancellationToken ct) =>
        _db.McpServers
            .AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderBy(x => x.Name)
            .ToListAsync(ct);

    public async Task<McpServerAllowlistEntity> UpsertAllowlistAsync(
        string workspaceId,
        string name,
        string baseUrl,
        string approvedBy,
        CancellationToken ct)
    {
        var cleanName = (name ?? string.Empty).Trim();
        if (cleanName.Length is < 1 or > 60)
        {
            throw new ArgumentException("Server name must be 1-60 characters.");
        }

        var ssrf = await _ssrfGuard.ValidateAsync(baseUrl, isSelfHostedOllama: false, ct);
        if (!ssrf.Allowed || ssrf.ValidatedUri is null)
        {
            throw new InvalidOperationException(ssrf.Error ?? "MCP server URL blocked by SSRF policy.");
        }

        var actor = string.IsNullOrWhiteSpace(approvedBy) ? "admin" : approvedBy.Trim();

        var existing = await _db.McpServers
            .FirstOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Name == cleanName, ct);
        if (existing is null)
        {
            existing = new McpServerAllowlistEntity
            {
                McpServerId = Guid.NewGuid(),
                WorkspaceId = workspaceId,
                Name = cleanName,
                BaseUrl = ssrf.ValidatedUri.ToString(),
                ApprovedBy = actor,
                CreatedAt = _time.GetUtcNow(),
            };
            _db.McpServers.Add(existing);
        }
        else
        {
            existing.BaseUrl = ssrf.ValidatedUri.ToString();
            existing.ApprovedBy = actor;
        }

        await _db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<bool> DeleteAllowlistAsync(string workspaceId, Guid serverId, CancellationToken ct)
    {
        var row = await _db.McpServers
            .FirstOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.McpServerId == serverId, ct);
        if (row is null)
        {
            return false;
        }

        _db.McpServers.Remove(row);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<(bool Ok, string ResultJson, string? Error)> InvokeRemoteAsync(
        string workspaceId,
        string serverNameOrId,
        string method,
        string? toolName,
        string? argumentsJson,
        bool approved,
        CancellationToken ct)
    {
        var parsedId = Guid.TryParse(serverNameOrId, out var sid) ? sid : (Guid?)null;
        var server = await _db.McpServers
            .AsNoTracking()
            .FirstOrDefaultAsync(x =>
                x.WorkspaceId == workspaceId
                && (x.Name == serverNameOrId || (parsedId != null && x.McpServerId == parsedId)),
                ct);
        if (server is null)
        {
            return (false, string.Empty, "Allowlisted MCP server not found.");
        }

        var ssrf = await _ssrfGuard.ValidateAsync(server.BaseUrl, isSelfHostedOllama: false, ct);
        if (!ssrf.Allowed || ssrf.ValidatedUri is null)
        {
            return (false, string.Empty, ssrf.Error ?? "MCP server URL blocked by SSRF policy.");
        }

        if (string.Equals(method, "tools/call", StringComparison.Ordinal))
        {
            var cleanTool = (toolName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(cleanTool))
            {
                return (false, string.Empty, "tool_name is required for tools/call.");
            }

            if (!approved && WriteToolKeywords.Any(k => cleanTool.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, string.Empty, $"Tool '{cleanTool}' requires explicit user approval before execution.");
            }
        }
        else if (!string.Equals(method, "tools/list", StringComparison.Ordinal))
        {
            return (false, string.Empty, "Supported methods are tools/list and tools/call.");
        }

        object rpcBody = string.Equals(method, "tools/list", StringComparison.Ordinal)
            ? new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } }
            : new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new
                {
                    name = toolName,
                    arguments = string.IsNullOrWhiteSpace(argumentsJson)
                        ? JsonSerializer.Deserialize<JsonElement>("{}")
                        : JsonSerializer.Deserialize<JsonElement>(argumentsJson),
                },
            };

        var client = _httpClientFactory.CreateClient("ai-provider");
        using var resp = await client.PostAsJsonAsync(ssrf.ValidatedUri, rpcBody, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            return (false, string.Empty, $"Remote MCP server returned HTTP {(int)resp.StatusCode}.");
        }

        return (true, body, null);
    }
}
