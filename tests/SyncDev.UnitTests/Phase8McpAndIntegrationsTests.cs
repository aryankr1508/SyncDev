using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Integrations.Data;
using SyncDev.Integrations.Services;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class Phase8McpAndIntegrationsTests
{
    private sealed class StubMcpRoomBridge : IMcpRoomBridge
    {
        public string? LastCalled { get; private set; }

        public Task<JsonElement> GetRoomStateAsync(string workspaceId, string roomId, CancellationToken ct)
        {
            LastCalled = $"get_room_state:{roomId}";
            return Task.FromResult(JsonSerializer.SerializeToElement(new { roomId, language = "csharp" }));
        }

        public Task<JsonElement> GetProblemAsync(string workspaceId, string roomId, CancellationToken ct) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { assigned = true, title = "Two Sum" }));

        public Task<JsonElement> ListCheckpointsAsync(string workspaceId, string roomId, CancellationToken ct) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { checkpoints = Array.Empty<object>() }));

        public Task<JsonElement> RunCodeAsync(string workspaceId, string roomId, string? language, string? source, string? stdin, CancellationToken ct)
        {
            LastCalled = $"run_code:{roomId}";
            return Task.FromResult(JsonSerializer.SerializeToElement(new { exitCode = 0, stdout = "ok" }));
        }

        public Task<JsonElement> RunVisibleTestsAsync(string workspaceId, string roomId, string? language, string? source, CancellationToken ct) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { passed = 2, total = 2 }));

        public Task<JsonElement> ProposeEditAsync(string workspaceId, string roomId, string? path, string? replacement, string? rationale, CancellationToken ct)
        {
            LastCalled = $"propose_edit:{roomId}";
            return Task.FromResult(JsonSerializer.SerializeToElement(new { proposed = true, applied = false }));
        }

        public Task<JsonElement> CreateCheckpointAsync(string workspaceId, string roomId, string? label, CancellationToken ct) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { created = true }));

        public Task<JsonElement> SearchKnowledgeAsync(string workspaceId, string query, string? roomId, int topK, CancellationToken ct)
        {
            LastCalled = $"search_knowledge:{query}";
            return Task.FromResult(JsonSerializer.SerializeToElement(new { hits = new[] { new { title = "Guide" } } }));
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        public StubHttpMessageHandler(HttpStatusCode status) => _status = status;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(_status));
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory, IDisposable
    {
        private readonly HttpClient _client;
        public StubHttpClientFactory(HttpMessageHandler handler) => _client = new HttpClient(handler);
        public HttpClient CreateClient(string name) => _client;
        public void Dispose() => _client.Dispose();
    }

    [Fact]
    public async Task McpServerListsEightToolsAndEnforcesPatScopes()
    {
        var opts = new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"mcp-srv-{Guid.NewGuid():N}")
            .Options;
        await using var db = new IntelligenceDbContext(opts);
        var pats = new PatTokenService(db, TimeProvider.System);
        var readOnlyPat = await pats.CreateAsync("ws-1", "u-1", "ro", ["rooms:read"], TimeSpan.FromDays(7), CancellationToken.None);
        var proposePat = await pats.CreateAsync("ws-1", "u-1", "prop", ["rooms:propose"], TimeSpan.FromDays(7), CancellationToken.None);

        var bridge = new StubMcpRoomBridge();
        var server = new McpServerService(pats, bridge);

        var listReq = JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        var listResp = JsonSerializer.SerializeToElement(await server.HandleJsonRpcAsync(readOnlyPat.Token, listReq, CancellationToken.None));
        Assert.Equal(8, listResp.GetProperty("result").GetProperty("tools").GetArrayLength());

        // rooms:read cannot invoke propose_edit
        var deniedReq = JsonSerializer.SerializeToElement(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/call",
            @params = new { name = "propose_edit", arguments = new { roomId = "r1", replacement = "x" } },
        });
        var deniedResp = JsonSerializer.SerializeToElement(await server.HandleJsonRpcAsync(readOnlyPat.Token, deniedReq, CancellationToken.None));
        Assert.True(deniedResp.TryGetProperty("error", out _));

        // rooms:propose succeeds
        var allowedResp = JsonSerializer.SerializeToElement(await server.HandleJsonRpcAsync(proposePat.Token, deniedReq, CancellationToken.None));
        Assert.True(allowedResp.TryGetProperty("result", out _));
        Assert.Equal("propose_edit:r1", bridge.LastCalled);
    }

    [Fact]
    public async Task McpClientBlocksSsrfAndRequiresApprovalForWriteTools()
    {
        var opts = new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"mcp-cli-{Guid.NewGuid():N}")
            .Options;
        await using var db = new IntelligenceDbContext(opts);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        // Resolve with a fixed public address: real DNS made this test flaky (on hosted CI runners api.github.com
        // can resolve to an internal address, which the guard rightly blocks).
        var ssrf = new SsrfUrlGuard(cfg, dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("140.82.112.6") }));
        using var httpFactory = new StubHttpClientFactory(new StubHttpMessageHandler(HttpStatusCode.OK));
        var client = new McpClientService(db, ssrf, httpFactory, TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.UpsertAllowlistAsync("ws-1", "metadata", "http://169.254.169.254/latest/meta-data/", "admin", CancellationToken.None));

        await client.UpsertAllowlistAsync("ws-1", "github", "https://api.github.com/mcp", "admin", CancellationToken.None);
        var (ok, _, error) = await client.InvokeRemoteAsync("ws-1", "github", "tools/call", "create_issue", "{}", approved: false, CancellationToken.None);
        Assert.False(ok);
        Assert.Contains("approval", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WebhookServiceSignsPayloadsAndMovesFailedDeliveriesToDeadLetter()
    {
        var payload = "{\"eventType\":\"room.closed\"}";
        var sig = WebhookService.ComputeSignatureHeader("whsec_test_123", payload);
        Assert.True(WebhookService.VerifySignatureHeader("whsec_test_123", payload, sig));
        Assert.False(WebhookService.VerifySignatureHeader("whsec_wrong", payload, sig));

        var opts = new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseInMemoryDatabase($"wh-{Guid.NewGuid():N}")
            .Options;
        await using var db = new IntegrationsDbContext(opts);
        var dp = DataProtectionProvider.Create("SyncDev.Tests");
        using var httpFactory = new StubHttpClientFactory(new StubHttpMessageHandler(HttpStatusCode.InternalServerError));
        var devEnv = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
        {
            EnvironmentName = Microsoft.Extensions.Hosting.Environments.Development,
        };
        var svc = new WebhookService(
            db,
            dp,
            httpFactory,
            TimeProvider.System,
            NullLogger<WebhookService>.Instance,
            devEnv);

        await svc.CreateSubscriptionAsync("ws-1", "http://localhost:5099/webhooks/syncdev", ["room.closed"], allowLocalhost: true, CancellationToken.None);
        var queued = await svc.EnqueueEventAsync("ws-1", "room.closed", new { roomId = "r-1" }, CancellationToken.None);
        Assert.Equal(1, queued);

        for (var i = 0; i < WebhookService.MaxAttempts; i++)
        {
            var delivery = await db.WebhookDeliveries.SingleAsync();
            delivery.NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
            await svc.DispatchDueDeliveriesAsync(10, CancellationToken.None);
        }

        var finalRow = await db.WebhookDeliveries.SingleAsync();
        Assert.Equal("dead_letter", finalRow.Status);
        Assert.Equal(WebhookService.MaxAttempts, finalRow.AttemptCount);
    }

    [Fact]
    public void SlackIntegrationVerifiesSignatureAndHandlesCommands()
    {
        var slack = new SlackIntegrationService(TimeProvider.System);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var body = "token=x&text=status";
        var basestring = $"v0:{ts}:{body}";
        var sig = $"v0={Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes("sec"), System.Text.Encoding.UTF8.GetBytes(basestring)))}";

        Assert.True(slack.VerifySlackSignature("sec", ts, sig, body));
        Assert.False(slack.VerifySlackSignature("sec", "1000", sig, body));
        var cmdJson = JsonSerializer.SerializeToElement(slack.HandleSlashCommand("status", "aryan"));
        Assert.Contains("online", cmdJson.GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("10.0.0.1")]
    [InlineData("::1")]
    public void WebhookIsDisallowedIpBlocksPrivateAndMetadataRanges(string ipText)
    {
        Assert.True(WebhookService.IsDisallowedIp(IPAddress.Parse(ipText)));
    }

    [Fact]
    public async Task WebhookConnectCallbackRejectsDnsRebindingToPrivateIp()
    {
        using var handler = WebhookService.CreateSafeSocketsHttpHandler(
            allowLocalhost: false,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("10.12.0.5") }));
        using var client = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.PostAsync("https://rebind.example.com/hook", new StringContent("{}")));
        Assert.Contains("disallowed IP", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
