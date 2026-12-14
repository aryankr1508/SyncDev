using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace SyncDev.Client;

public sealed record SyncDevProblemSummary(Guid ProblemId, string Title, string Mode, string DefaultLanguage, string Difficulty);
public sealed record SyncDevPatResponse(string PatId, string Token, string TokenPrefix, string ExpiresAtUtc);

/// <summary>
/// Typed .NET client for SyncDev's Gateway REST and MCP APIs.
/// </summary>
public sealed class SyncDevApiClient
{
    private readonly HttpClient _http;

    public SyncDevApiClient(HttpClient httpClient, string? bearerToken = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }
    }

    public async Task<JsonElement> CreateRoomAsync(
        string roomId,
        string clientId,
        string clientToken,
        string username,
        string mode = "interview",
        string language = "javascript",
        CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId,
            clientId,
            clientToken,
            username,
            mode,
            language,
        }, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    public async Task<IReadOnlyList<SyncDevProblemSummary>> ListProblemsAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var result = await _http.GetFromJsonAsync<List<SyncDevProblemSummary>>(
            $"/api/problems?workspaceId={workspaceId}",
            ct);
        return result ?? [];
    }

    public async Task<SyncDevPatResponse?> CreatePatAsync(
        Guid workspaceId,
        string name,
        IReadOnlyList<string> scopes,
        int lifetimeDays = 30,
        CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync(
            $"/api/workspaces/{workspaceId}/pats",
            new { name, scopes, lifetimeDays },
            ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<SyncDevPatResponse>(ct);
    }

    public async Task<JsonElement> CallMcpToolAsync(string toolName, object arguments, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/mcp", new
        {
            jsonrpc = "2.0",
            id = Guid.NewGuid().ToString("N"),
            method = "tools/call",
            @params = new { name = toolName, arguments },
        }, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
}
