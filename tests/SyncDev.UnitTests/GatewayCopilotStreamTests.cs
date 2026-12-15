using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Gateway;
using SyncDev.Gateway.Data;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class GatewayCopilotStreamTests : IClassFixture<GatewayCopilotStreamTests.StreamGatewayFactory>
{
    private readonly StreamGatewayFactory _factory;

    public GatewayCopilotStreamTests(StreamGatewayFactory factory)
    {
        _factory = factory;
    }

    private async Task<(HttpClient Client, string RoomId)> CreateRoomAsync()
    {
        var client = _factory.CreateClient();
        var roomId = $"cps-{Guid.NewGuid():N}"[..20];
        var created = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId,
            clientId = "stream-host",
            clientToken = "stream-host-tok",
            username = "Host",
            hostKey = "stream-hk",
        });
        created.EnsureSuccessStatusCode();
        return (client, roomId);
    }

    private static object ChatBody(string token = "stream-host-tok") => new
    {
        clientId = "stream-host",
        clientToken = token,
        prompt = "/explain",
        copilotMode = "ask",
        threadVisibility = "private",
    };

    private static List<(string Event, JsonElement Data)> ParseEvents(string body) =>
        body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block =>
            {
                var lines = block.Split('\n');
                var name = lines.Single(l => l.StartsWith("event: ", StringComparison.Ordinal))["event: ".Length..];
                var data = lines.Single(l => l.StartsWith("data: ", StringComparison.Ordinal))["data: ".Length..];
                return (name, JsonDocument.Parse(data).RootElement.Clone());
            })
            .ToList();

    [Fact]
    public async Task StreamEndpointEmitsTokenEventsInOrderThenDone()
    {
        _factory.Fake.Script = _ => new ScriptedReader(
            [
                new CopilotChatChunk { Kind = "token", Content = "## Hi\n" },
                new CopilotChatChunk { Kind = "token", Content = "there" },
                new CopilotChatChunk { Kind = "done", Content = "ollama/qwen", IsFinal = true },
            ]);
        var (client, roomId) = await CreateRoomAsync();
        using var _ = client;

        using var response = await client.PostAsJsonAsync($"/api/rooms/{roomId}/copilot/chat/stream", ChatBody());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        // Marked identity so proxies that gzip responses (Caddy `encode`) leave the stream unbuffered.
        Assert.Contains("identity", response.Content.Headers.ContentEncoding);
        var events = ParseEvents(await response.Content.ReadAsStringAsync());
        Assert.Equal(["token", "token", "done"], events.Select(e => e.Event));
        Assert.Equal("## Hi\n", events[0].Data.GetProperty("text").GetString());
        Assert.Equal("there", events[1].Data.GetProperty("text").GetString());
        var done = events[2].Data;
        Assert.Equal("## Hi\nthere", done.GetProperty("content").GetString());
        Assert.Equal("ollama/qwen", done.GetProperty("modelUsed").GetString());
        Assert.Equal("private", done.GetProperty("visibility").GetString());
    }

    [Fact]
    public async Task StreamEndpointRefusesNonMembersWithAnOrdinaryHttpErrorBeforeStreaming()
    {
        _factory.Fake.Script = _ => throw new InvalidOperationException("The AI service must not be called for a non-member.");
        var (client, roomId) = await CreateRoomAsync();
        using var _ = client;

        using var response = await client.PostAsJsonAsync(
            $"/api/rooms/{roomId}/copilot/chat/stream",
            ChatBody(token: "not-the-real-token"));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual("text/event-stream", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task StreamEndpointRejectsAnEmptyPromptBeforeStreaming()
    {
        _factory.Fake.Script = _ => throw new InvalidOperationException("The AI service must not be called without a prompt.");
        var (client, roomId) = await CreateRoomAsync();
        using var _ = client;

        using var response = await client.PostAsJsonAsync(
            $"/api/rooms/{roomId}/copilot/chat/stream",
            new { clientId = "stream-host", clientToken = "stream-host-tok", prompt = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task StreamEndpointReportsServiceFailuresAsAnErrorEventWithCorrelationId()
    {
        _factory.Fake.Script = _ => new ScriptedReader(
            [new CopilotChatChunk { Kind = "token", Content = "partial " }],
            failure: new RpcException(new Status(StatusCode.FailedPrecondition, "AI providers unavailable: cloud fallback is rate limited.")));
        var (client, roomId) = await CreateRoomAsync();
        using var _ = client;

        using var response = await client.PostAsJsonAsync($"/api/rooms/{roomId}/copilot/chat/stream", ChatBody());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = ParseEvents(await response.Content.ReadAsStringAsync());
        Assert.Equal(["token", "error"], events.Select(e => e.Event));
        var error = events[1].Data;
        Assert.Contains("rate limited", error.GetProperty("message").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task StreamEndpointHidesUnexpectedServiceErrorDetails()
    {
        _factory.Fake.Script = _ => new ScriptedReader(
            [],
            failure: new RpcException(new Status(StatusCode.Internal, "NpgsqlException: password authentication failed for user syncdev")));
        var (client, roomId) = await CreateRoomAsync();
        using var _ = client;

        using var response = await client.PostAsJsonAsync($"/api/rooms/{roomId}/copilot/chat/stream", ChatBody());

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("temporarily unavailable", body);
        Assert.DoesNotContain("Npgsql", body);
        Assert.DoesNotContain("password", body);
    }

    [Fact]
    public async Task JsonChatEndpointStillReturnsTheJoinedAnswer()
    {
        _factory.Fake.Script = _ => new ScriptedReader(
            [
                new CopilotChatChunk { Kind = "token", Content = "one " },
                new CopilotChatChunk { Kind = "token", Content = "two" },
                new CopilotChatChunk { Kind = "done", Content = "ollama/qwen", IsFinal = true },
            ]);
        var (client, roomId) = await CreateRoomAsync();
        using var _ = client;

        var body = await (await client.PostAsJsonAsync($"/api/rooms/{roomId}/copilot/chat", ChatBody()))
            .Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("one two", body.GetProperty("content").GetString());
        Assert.Equal("ollama/qwen", body.GetProperty("modelUsed").GetString());
    }

    private sealed class ScriptedReader : IAsyncStreamReader<CopilotChatChunk>
    {
        private readonly Queue<CopilotChatChunk> _chunks;
        private readonly Exception? _failure;

        public ScriptedReader(IEnumerable<CopilotChatChunk> chunks, Exception? failure = null)
        {
            _chunks = new Queue<CopilotChatChunk>(chunks);
            _failure = failure;
        }

        public CopilotChatChunk Current { get; private set; } = new();

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (_chunks.Count > 0)
            {
                Current = _chunks.Dequeue();
                return Task.FromResult(true);
            }

            return _failure is null ? Task.FromResult(false) : Task.FromException<bool>(_failure);
        }
    }

    public sealed class FakeIntelligenceClient : IntelligenceGrpc.IntelligenceGrpcClient
    {
        public Func<CopilotChatRequest, IAsyncStreamReader<CopilotChatChunk>> Script { get; set; } =
            _ => throw new InvalidOperationException("No script configured.");

        public override AsyncServerStreamingCall<CopilotChatChunk> Chat(CopilotChatRequest request, CallOptions options) =>
            new(
                Script(request),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => [],
                () => { });
    }

    public sealed class StreamGatewayFactory : WebApplicationFactory<GatewayEntryPoint>
    {
        private readonly string _dbName = $"gw-stream-{Guid.NewGuid():N}";

        public FakeIntelligenceClient Fake { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<CoreDbContext>>();
                services.RemoveAll<DbContextOptions<CoreDbContext>>();
                services.RemoveAll<CoreDbContext>();
                services.AddDbContext<CoreDbContext>(opts => opts.UseInMemoryDatabase(_dbName));

                services.RemoveAll<IntelligenceGrpc.IntelligenceGrpcClient>();
                services.AddSingleton<IntelligenceGrpc.IntelligenceGrpcClient>(Fake);
            });
        }
    }
}
