using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.ServiceDefaults;

namespace SyncDev.Intelligence.Services;

public interface IMcpRoomBridge
{
    Task<JsonElement> GetRoomStateAsync(string workspaceId, string roomId, CancellationToken ct);
    Task<JsonElement> GetProblemAsync(string workspaceId, string roomId, CancellationToken ct);
    Task<JsonElement> ListCheckpointsAsync(string workspaceId, string roomId, CancellationToken ct);
    Task<JsonElement> RunCodeAsync(string workspaceId, string roomId, string? language, string? source, string? stdin, CancellationToken ct);
    Task<JsonElement> RunVisibleTestsAsync(string workspaceId, string roomId, string? language, string? source, CancellationToken ct);
    Task<JsonElement> ProposeEditAsync(string workspaceId, string roomId, string? path, string? replacement, string? rationale, CancellationToken ct);
    Task<JsonElement> CreateCheckpointAsync(string workspaceId, string roomId, string? label, CancellationToken ct);
    Task<JsonElement> SearchKnowledgeAsync(string workspaceId, string query, string? roomId, int topK, CancellationToken ct);
}

public sealed class GatewayMcpRoomBridge : IMcpRoomBridge
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ServiceTokenService _tokens;
    private readonly KnowledgeGrpc.KnowledgeGrpcClient _knowledge;

    public GatewayMcpRoomBridge(
        IHttpClientFactory httpClientFactory,
        ServiceTokenService tokens,
        KnowledgeGrpc.KnowledgeGrpcClient knowledge)
    {
        _httpClientFactory = httpClientFactory;
        _tokens = tokens;
        _knowledge = knowledge;
    }

    public Task<JsonElement> GetRoomStateAsync(string workspaceId, string roomId, CancellationToken ct) =>
        SendGatewayAsync(HttpMethod.Get, $"/api/internal/mcp/rooms/{Uri.EscapeDataString(roomId)}?workspaceId={Uri.EscapeDataString(workspaceId)}", null, ct);

    public Task<JsonElement> GetProblemAsync(string workspaceId, string roomId, CancellationToken ct) =>
        SendGatewayAsync(HttpMethod.Get, $"/api/internal/mcp/rooms/{Uri.EscapeDataString(roomId)}/problem?workspaceId={Uri.EscapeDataString(workspaceId)}", null, ct);

    public Task<JsonElement> ListCheckpointsAsync(string workspaceId, string roomId, CancellationToken ct) =>
        SendGatewayAsync(HttpMethod.Get, $"/api/internal/mcp/rooms/{Uri.EscapeDataString(roomId)}/checkpoints?workspaceId={Uri.EscapeDataString(workspaceId)}", null, ct);

    public Task<JsonElement> RunCodeAsync(string workspaceId, string roomId, string? language, string? source, string? stdin, CancellationToken ct) =>
        SendGatewayAsync(HttpMethod.Post, $"/api/internal/mcp/rooms/{Uri.EscapeDataString(roomId)}/run", new { workspaceId, language, source, stdin }, ct);

    public Task<JsonElement> RunVisibleTestsAsync(string workspaceId, string roomId, string? language, string? source, CancellationToken ct) =>
        SendGatewayAsync(HttpMethod.Post, $"/api/internal/mcp/rooms/{Uri.EscapeDataString(roomId)}/run-visible-tests", new { workspaceId, language, source }, ct);

    public Task<JsonElement> ProposeEditAsync(string workspaceId, string roomId, string? path, string? replacement, string? rationale, CancellationToken ct) =>
        SendGatewayAsync(HttpMethod.Post, $"/api/internal/mcp/rooms/{Uri.EscapeDataString(roomId)}/propose-edit", new { workspaceId, path, replacement, rationale }, ct);

    public Task<JsonElement> CreateCheckpointAsync(string workspaceId, string roomId, string? label, CancellationToken ct) =>
        SendGatewayAsync(HttpMethod.Post, $"/api/internal/mcp/rooms/{Uri.EscapeDataString(roomId)}/checkpoints", new { workspaceId, label }, ct);

    public async Task<JsonElement> SearchKnowledgeAsync(string workspaceId, string query, string? roomId, int topK, CancellationToken ct)
    {
        var metadata = new Grpc.Core.Metadata
        {
            { "authorization", $"Bearer {_tokens.IssueToken("syncdev-knowledge")}" },
        };
        var reply = await _knowledge.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = workspaceId,
            Query = query,
            RoomId = roomId ?? string.Empty,
            CallerRole = "participant",
            TopK = Math.Clamp(topK, 1, 20),
        }, metadata, cancellationToken: ct);

        return JsonSerializer.SerializeToElement(new
        {
            hits = reply.Hits.Select(h => new
            {
                h.ChunkId,
                h.DocumentId,
                h.Title,
                h.HeadingPath,
                h.SourceType,
                h.RrfScore,
                h.Content,
            }),
        });
    }

    private async Task<JsonElement> SendGatewayAsync(HttpMethod method, string relativeUrl, object? body, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("syncdev-gateway-internal");
        using var req = new HttpRequestMessage(method, relativeUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.IssueToken("syncdev-gateway"));
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }

        using var resp = await client.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Gateway MCP bridge failed ({(int)resp.StatusCode}): {text}");
        }

        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        return doc.RootElement.Clone();
    }
}

public sealed class McpServerService
{
    private static readonly Dictionary<string, string> ToolScopes = new(StringComparer.Ordinal)
    {
        ["get_room_state"] = "rooms:read",
        ["get_problem"] = "rooms:read",
        ["list_checkpoints"] = "rooms:read",
        ["run_code"] = "rooms:run",
        ["run_visible_tests"] = "rooms:run",
        ["propose_edit"] = "rooms:propose",
        ["create_checkpoint"] = "rooms:checkpoint",
        ["search_knowledge"] = "knowledge:search",
    };

    private static readonly object[] ToolDefinitions =
    [
        Tool("get_room_state", "Read active room metadata, language, policy, and current code.", new { roomId = "string" }),
        Tool("get_problem", "Read the room's assigned problem statement and visible test cases (hidden tests redacted).", new { roomId = "string" }),
        Tool("list_checkpoints", "List recent room checkpoints and verified evaluation summaries.", new { roomId = "string" }),
        Tool("run_code", "Execute code in the isolated sandbox for a room.", new { roomId = "string", language = "string?", source = "string?", stdin = "string?" }),
        Tool("run_visible_tests", "Execute visible tests only for a room.", new { roomId = "string", language = "string?", source = "string?" }),
        Tool("propose_edit", "Propose a code edit for human review (never writes room code directly).", new { roomId = "string", path = "string?", replacement = "string", rationale = "string?" }),
        Tool("create_checkpoint", "Create a named checkpoint in the room timeline.", new { roomId = "string", label = "string?" }),
        Tool("search_knowledge", "Search workspace knowledge base documents and indexed problem notes.", new { query = "string", roomId = "string?", topK = "integer?" }),
    ];

    private readonly PatTokenService _pats;
    private readonly IMcpRoomBridge _bridge;

    public McpServerService(PatTokenService pats, IMcpRoomBridge bridge)
    {
        _pats = pats;
        _bridge = bridge;
    }

    public async Task<object> HandleJsonRpcAsync(string? patToken, JsonElement request, CancellationToken ct)
    {
        object? id = request.TryGetProperty("id", out var idEl) ? JsonSerializer.Deserialize<object>(idEl.GetRawText()) : null;
        var method = request.TryGetProperty("method", out var mEl) ? mEl.GetString() : null;

        if (string.Equals(method, "initialize", StringComparison.Ordinal))
        {
            return new
            {
                jsonrpc = "2.0",
                id,
                result = new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "syncdev-mcp", version = "1.0.0" },
                },
            };
        }

        if (string.Equals(method, "tools/list", StringComparison.Ordinal))
        {
            var check = await _pats.ValidateAsync(patToken, "rooms:read", ct);
            if (!check.IsValid)
            {
                return Error(id, -32001, $"Unauthorized PAT: {check.Failure}");
            }

            return new
            {
                jsonrpc = "2.0",
                id,
                result = new { tools = ToolDefinitions },
            };
        }

        if (string.Equals(method, "tools/call", StringComparison.Ordinal))
        {
            if (!request.TryGetProperty("params", out var pEl) || pEl.ValueKind != JsonValueKind.Object)
            {
                return Error(id, -32602, "Missing params object.");
            }

            var toolName = pEl.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(toolName) || !ToolScopes.TryGetValue(toolName, out var requiredScope))
            {
                return Error(id, -32601, $"Unknown MCP tool '{toolName}'.");
            }

            var patCheck = await _pats.ValidateAsync(patToken, requiredScope, ct);
            if (!patCheck.IsValid || patCheck.Token is null)
            {
                return Error(id, -32001, $"Forbidden ({requiredScope}): {patCheck.Failure}");
            }

            var args = pEl.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.Object
                ? aEl
                : default;
            var workspaceId = patCheck.Token.WorkspaceId;

            try
            {
                var payload = toolName switch
                {
                    "get_room_state" => await _bridge.GetRoomStateAsync(workspaceId, RequireStr(args, "roomId"), ct),
                    "get_problem" => await _bridge.GetProblemAsync(workspaceId, RequireStr(args, "roomId"), ct),
                    "list_checkpoints" => await _bridge.ListCheckpointsAsync(workspaceId, RequireStr(args, "roomId"), ct),
                    "run_code" => await _bridge.RunCodeAsync(workspaceId, RequireStr(args, "roomId"), OptStr(args, "language"), OptStr(args, "source"), OptStr(args, "stdin"), ct),
                    "run_visible_tests" => await _bridge.RunVisibleTestsAsync(workspaceId, RequireStr(args, "roomId"), OptStr(args, "language"), OptStr(args, "source"), ct),
                    "propose_edit" => await _bridge.ProposeEditAsync(workspaceId, RequireStr(args, "roomId"), OptStr(args, "path"), RequireStr(args, "replacement"), OptStr(args, "rationale"), ct),
                    "create_checkpoint" => await _bridge.CreateCheckpointAsync(workspaceId, RequireStr(args, "roomId"), OptStr(args, "label"), ct),
                    "search_knowledge" => await _bridge.SearchKnowledgeAsync(workspaceId, RequireStr(args, "query"), OptStr(args, "roomId"), OptInt(args, "topK", 5), ct),
                    _ => throw new InvalidOperationException("Unsupported tool."),
                };

                return new
                {
                    jsonrpc = "2.0",
                    id,
                    result = new
                    {
                        content = new[]
                        {
                            new
                            {
                                type = "text",
                                text = JsonSerializer.Serialize(payload),
                            },
                        },
                        isError = false,
                    },
                };
            }
            catch (ArgumentException ex)
            {
                return Error(id, -32602, ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return Error(id, -32000, ex.Message);
            }
        }

        return Error(id, -32601, $"Method '{method}' not found.");
    }

    private static object Tool(string name, string description, object properties) => new
    {
        name,
        description,
        inputSchema = new
        {
            type = "object",
            properties,
        },
    };

    private static object Error(object? id, int code, string message) => new
    {
        jsonrpc = "2.0",
        id,
        error = new { code, message },
    };

    private static string RequireStr(JsonElement args, string prop)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"Missing required string argument '{prop}'.");
        }

        var val = el.GetString();
        if (string.IsNullOrWhiteSpace(val))
        {
            throw new ArgumentException($"Argument '{prop}' cannot be empty.");
        }

        return val.Trim();
    }

    private static string? OptStr(JsonElement args, string prop) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static int OptInt(JsonElement args, string prop, int fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(prop, out var el) && el.TryGetInt32(out var v)
            ? v
            : fallback;
}
