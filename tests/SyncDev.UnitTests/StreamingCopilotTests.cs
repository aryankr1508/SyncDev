using System.Net;
using Grpc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class StreamingCopilotTests
{
    private sealed class StreamingAdapter : IProviderAdapter
    {
        private readonly Func<ProviderTarget, CancellationToken, IAsyncEnumerable<ProviderStreamUpdate>> _stream;

        public StreamingAdapter(Func<ProviderTarget, CancellationToken, IAsyncEnumerable<ProviderStreamUpdate>> stream)
        {
            _stream = stream;
        }

        public List<string> Invoked { get; } = [];

        public Task<(bool Ok, string Message, IReadOnlyList<string> Models)> TestConnectionAsync(
            ProviderTarget target,
            CancellationToken cancellationToken) =>
            Task.FromResult<(bool, string, IReadOnlyList<string>)>((true, "OK", [target.ModelId]));

        public Task<ModelCompletionResult> CompleteAsync(
            ProviderTarget target,
            string systemPrompt,
            string userPrompt,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("These tests only use the streaming path.");

        public IAsyncEnumerable<ProviderStreamUpdate> CompleteStreamingAsync(
            ProviderTarget target,
            string systemPrompt,
            string userPrompt,
            CancellationToken cancellationToken)
        {
            Invoked.Add(target.ProviderConnectionId);
            return _stream(target, cancellationToken);
        }
    }

    private sealed class CapturingWriter : IServerStreamWriter<CopilotChatChunk>
    {
        public WriteOptions? WriteOptions { get; set; }
        public List<CopilotChatChunk> Chunks { get; } = [];

        public Task WriteAsync(CopilotChatChunk message)
        {
            Chunks.Add(message);
            return Task.CompletedTask;
        }

        // The production writer (Grpc.AspNetCore) honours cancellable tokens; the interface default would throw.
        public Task WriteAsync(CopilotChatChunk message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return WriteAsync(message);
        }
    }

    private sealed class CallContext : ServerCallContext
    {
        private readonly CancellationToken _token;

        public CallContext(CancellationToken token) => _token = token;

        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "127.0.0.1";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(5);
        protected override Metadata RequestHeadersCore { get; } = [];
        protected override CancellationToken CancellationTokenCore => _token;
        protected override Metadata ResponseTrailersCore { get; } = [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore { get; } = new(null, []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => null!;
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    private static async IAsyncEnumerable<ProviderStreamUpdate> Deltas(params string[] parts)
    {
        foreach (var part in parts)
        {
            await Task.Yield();
            yield return new ProviderStreamUpdate(part);
        }
    }

    private static async IAsyncEnumerable<ProviderStreamUpdate> DeltasThenFail(Exception failure, params string[] parts)
    {
        foreach (var part in parts)
        {
            await Task.Yield();
            yield return new ProviderStreamUpdate(part);
        }

        await Task.Yield();
        throw failure;
    }

    private static (ModelRouterService Router, IntelligenceDbContext Db, IConfiguration Config) CreateRouter(
        IProviderAdapter adapter,
        bool withCloudFallback)
    {
        var db = new IntelligenceDbContext(new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"stream-{Guid.NewGuid():N}")
            .Options);
        var settings = new Dictionary<string, string?> { ["AI:OllamaUrl"] = "http://localhost:11434" };
        if (withCloudFallback)
        {
            settings["AI:FallbackApiKey"] = "sk-test-not-a-real-key";
            settings["AI:FallbackBaseUrl"] = "https://llm.example.test/v1";
            settings["AI:FallbackModel"] = "cloud-model";
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var protector = new ApiKeyProtector(DataProtectionProvider.Create("SyncDev.Tests"));
        return (new ModelRouterService(db, adapter, protector, config, TimeProvider.System, NullLogger<ModelRouterService>.Instance), db, config);
    }

    private static IntelligenceGrpcService CreateGrpc(ModelRouterService router, IntelligenceDbContext db, IConfiguration config, IProviderAdapter adapter) =>
        new(
            db,
            router,
            adapter,
            new ApiKeyProtector(DataProtectionProvider.Create("SyncDev.Tests")),
            new SsrfUrlGuard(config),
            TimeProvider.System,
            NullLogger<IntelligenceGrpcService>.Instance);

    private static CopilotChatRequest AskRequest() => new()
    {
        RoomId = "room-stream",
        ClientId = "host-1",
        CallerRole = "host",
        AiPolicy = "copilot",
        CopilotMode = "ask",
        Prompt = "/explain",
        Language = "python",
        Code = "print('hi')",
    };

    [Fact]
    public async Task RouterStreamsDeltasInOrderAndRecordsProviderUsage()
    {
        var adapter = new StreamingAdapter((_, _) => Updates());
        var (router, db, _) = CreateRouter(adapter, withCloudFallback: false);
        await using var _ = db;
        var received = new List<string>();

        var (result, runId) = await router.RouteAndStreamAsync(
            "ws-1", "room-1", "chat", "copilot-ask", "host", "v1", "sys", "usr",
            (delta, _) =>
            {
                received.Add(delta);
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Assert.Equal(["Hel", "lo"], received);
        Assert.Equal("Hello", result.Content);
        var run = await db.AiRuns.SingleAsync(r => r.AiRunId == runId);
        Assert.Equal(12, run.PromptTokens);
        Assert.Equal(3, run.CompletionTokens);

        static async IAsyncEnumerable<ProviderStreamUpdate> Updates()
        {
            await Task.Yield();
            yield return new ProviderStreamUpdate("Hel");
            yield return new ProviderStreamUpdate("lo", PromptTokens: 12, CompletionTokens: 3);
        }
    }

    [Fact]
    public async Task RouterFallsBackWhenProviderFailsBeforeFirstToken()
    {
        var adapter = new StreamingAdapter((target, _) => target.ProviderConnectionId == "builtin-cloud-fallback"
            ? DeltasThenFail(new HttpRequestException("429", null, HttpStatusCode.TooManyRequests))
            : Deltas("local ", "answer"));
        var (router, db, _) = CreateRouter(adapter, withCloudFallback: true);
        await using var _ = db;
        var received = new List<string>();

        var (result, _) = await router.RouteAndStreamAsync(
            "ws-1", "room-1", "chat", "copilot-ask", "host", "v1", "sys", "usr",
            (delta, _) =>
            {
                received.Add(delta);
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Assert.Equal("local answer", result.Content);
        Assert.Equal(["local ", "answer"], received);
        Assert.Equal(["builtin-cloud-fallback", "builtin-ollama"], adapter.Invoked);
    }

    [Fact]
    public async Task RouterDoesNotSwitchProvidersOnceTextHasBeenDelivered()
    {
        var adapter = new StreamingAdapter((target, _) => target.ProviderConnectionId == "builtin-cloud-fallback"
            ? DeltasThenFail(new IOException("connection reset"), "partial ")
            : Deltas("should never be used"));
        var (router, db, _) = CreateRouter(adapter, withCloudFallback: true);
        await using var _ = db;
        var received = new List<string>();

        await Assert.ThrowsAsync<IOException>(() => router.RouteAndStreamAsync(
            "ws-1", "room-1", "chat", "copilot-ask", "host", "v1", "sys", "usr",
            (delta, _) =>
            {
                received.Add(delta);
                return Task.CompletedTask;
            },
            CancellationToken.None));

        Assert.Equal(["partial "], received);
        Assert.Equal(["builtin-cloud-fallback"], adapter.Invoked);
    }

    [Fact]
    public async Task ChatSendsEveryDeltaAsItsOwnTokenChunkAndStoresTheFullAnswer()
    {
        var adapter = new StreamingAdapter((_, _) => Deltas("## Fix\n", "Use a ", "loop."));
        var (router, db, config) = CreateRouter(adapter, withCloudFallback: false);
        await using var _ = db;
        var grpc = CreateGrpc(router, db, config, adapter);
        var writer = new CapturingWriter();

        await grpc.Chat(AskRequest(), writer, new CallContext(CancellationToken.None));

        var tokens = writer.Chunks.Where(c => c.Kind == "token").Select(c => c.Content).ToList();
        Assert.Equal(["## Fix\n", "Use a ", "loop."], tokens);
        Assert.Equal("done", writer.Chunks[^1].Kind);
        var saved = await db.CopilotMessages.SingleAsync(m => m.SenderRole == "assistant");
        Assert.Equal("## Fix\nUse a loop.", saved.Content);
        Assert.Contains("ollama/", saved.ModelUsed);
        Assert.Equal("copilot-ask.v2", saved.PromptVersion);
    }

    [Fact]
    public void AskPromptV2AsksForShortStructuredMarkdownAndKeepsTheUntrustedDataRule()
    {
        var prompt = PromptCatalog.Load("copilot-ask.v2");

        Assert.Equal("copilot-ask.v2", prompt.Version);
        Assert.Contains("Markdown", prompt.SystemPrompt);
        Assert.Contains("untrusted", prompt.SystemPrompt);
        // Other workflows keep the original prompt until they are migrated deliberately.
        Assert.Equal("copilot-ask.v1", PromptCatalog.Load("copilot-ask.v1").Version);
    }

    [Fact]
    public async Task ChatKeepsPartialAnswerAndReportsErrorWhenStreamBreaks()
    {
        var adapter = new StreamingAdapter((_, _) => DeltasThenFail(new IOException("reset"), "First half "));
        var (router, db, config) = CreateRouter(adapter, withCloudFallback: false);
        await using var _ = db;
        var grpc = CreateGrpc(router, db, config, adapter);
        var writer = new CapturingWriter();

        await grpc.Chat(AskRequest(), writer, new CallContext(CancellationToken.None));

        Assert.Contains(writer.Chunks, c => c.Kind == "token" && c.Content == "First half ");
        var error = Assert.Single(writer.Chunks, c => c.Kind == "error");
        Assert.True(error.IsFinal);
        Assert.DoesNotContain("reset", error.Content);
        Assert.DoesNotContain(writer.Chunks, c => c.Kind == "done");
        var saved = await db.CopilotMessages.SingleAsync(m => m.SenderRole == "assistant");
        Assert.Equal("First half ", saved.Content);
        Assert.Equal("partial", saved.ModelUsed);
    }

    [Fact]
    public async Task ChatSavesWhatWasGeneratedWhenTheCallerStopsMidAnswer()
    {
        using var cts = new CancellationTokenSource();
        var adapter = new StreamingAdapter((_, ct) => StopAfterFirstDelta(cts, ct));
        var (router, db, config) = CreateRouter(adapter, withCloudFallback: false);
        await using var _ = db;
        var grpc = CreateGrpc(router, db, config, adapter);
        var writer = new CapturingWriter();

        await grpc.Chat(AskRequest(), writer, new CallContext(cts.Token));

        Assert.DoesNotContain(writer.Chunks, c => c.Kind == "error");
        var saved = await db.CopilotMessages.SingleAsync(m => m.SenderRole == "assistant");
        Assert.Equal("Started ", saved.Content);

        static async IAsyncEnumerable<ProviderStreamUpdate> StopAfterFirstDelta(
            CancellationTokenSource source,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return new ProviderStreamUpdate("Started ");
            source.Cancel();
            ct.ThrowIfCancellationRequested();
            yield return new ProviderStreamUpdate("never delivered");
        }
    }

    [Fact]
    public async Task ChatStillFailsCleanlyWhenNoProviderProducedAnyText()
    {
        var adapter = new StreamingAdapter((_, _) => DeltasThenFail(new HttpRequestException("503", null, HttpStatusCode.ServiceUnavailable)));
        var (router, db, config) = CreateRouter(adapter, withCloudFallback: false);
        await using var _ = db;
        var grpc = CreateGrpc(router, db, config, adapter);
        var writer = new CapturingWriter();

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.Chat(AskRequest(), writer, new CallContext(CancellationToken.None)));

        Assert.Equal(StatusCode.FailedPrecondition, ex.StatusCode);
        Assert.Contains("AI providers unavailable", ex.Status.Detail);
        Assert.DoesNotContain(writer.Chunks, c => c.Kind == "token");
    }
}
