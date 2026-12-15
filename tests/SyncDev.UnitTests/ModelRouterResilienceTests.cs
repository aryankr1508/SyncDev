using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using SyncDev.ServiceDefaults;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class ModelRouterResilienceTests
{
    private const string FakeApiKey = "sk-test-not-a-real-key-123";

    private sealed class ScriptedAdapter : IProviderAdapter
    {
        private readonly Func<ProviderTarget, CancellationToken, ModelCompletionResult> _script;

        public ScriptedAdapter(Func<ProviderTarget, CancellationToken, ModelCompletionResult> script)
        {
            _script = script;
        }

        public List<string> InvokedTargets { get; } = [];

        public List<string> InvokedModels { get; } = [];

        public Task<(bool Ok, string Message, IReadOnlyList<string> Models)> TestConnectionAsync(
            ProviderTarget target,
            CancellationToken cancellationToken) =>
            Task.FromResult<(bool, string, IReadOnlyList<string>)>((true, "OK", [target.ModelId]));

        public Task<ModelCompletionResult> CompleteAsync(
            ProviderTarget target,
            string systemPrompt,
            string userPrompt,
            CancellationToken cancellationToken)
        {
            InvokedTargets.Add(target.ProviderConnectionId);
            InvokedModels.Add(target.ModelId);
            return Task.FromResult(_script(target, cancellationToken));
        }
    }

    private static (ModelRouterService Router, IntelligenceDbContext Db) CreateRouter(
        IProviderAdapter adapter,
        Dictionary<string, string?>? extraConfig = null)
    {
        var db = new IntelligenceDbContext(new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"router-{Guid.NewGuid():N}")
            .Options);
        var protector = new ApiKeyProtector(DataProtectionProvider.Create("SyncDev.Tests"));
        var settings = new Dictionary<string, string?>
        {
            ["AI:FallbackApiKey"] = FakeApiKey,
            ["AI:FallbackBaseUrl"] = "https://llm.example.test/v1",
            ["AI:FallbackModel"] = "cloud-model",
            ["AI:OllamaUrl"] = "http://localhost:11434",
        };
        foreach (var (key, value) in extraConfig ?? [])
        {
            settings[key] = value;
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        return (new ModelRouterService(db, adapter, protector, config, TimeProvider.System, NullLogger<ModelRouterService>.Instance), db);
    }

    private static Task<(ModelCompletionResult Result, Guid AiRunId)> Route(ModelRouterService router, CancellationToken ct = default) =>
        router.RouteAndCompleteAsync("ws-1", "room-1", "chat", "copilot-ask", "host", "v1", "sys", "usr", ct);

    [Fact]
    public async Task ProviderTimeoutFallsBackToNextRoute()
    {
        var adapter = new ScriptedAdapter((target, _) =>
            target.ProviderConnectionId == "builtin-cloud-fallback"
                ? throw new TaskCanceledException("The operation was canceled.")
                : new ModelCompletionResult("local answer", target.ModelId, target.ProviderType, 10, 5));
        var (router, db) = CreateRouter(adapter);
        await using var _ = db;

        var (result, _) = await Route(router);

        Assert.Equal("local answer", result.Content);
        Assert.Equal(["builtin-cloud-fallback", "builtin-ollama"], adapter.InvokedTargets);
    }

    [Fact]
    public async Task CallerCancellationIsNotTreatedAsProviderFailure()
    {
        using var cts = new CancellationTokenSource();
        var adapter = new ScriptedAdapter((_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return new ModelCompletionResult("unreachable", "m", "openai", 1, 1);
        });
        var (router, db) = CreateRouter(adapter);
        await using var _ = db;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Route(router, cts.Token));

        Assert.Single(adapter.InvokedTargets);
    }

    [Fact]
    public async Task AllProvidersFailingProducesReadableReasonsWithoutSecrets()
    {
        var adapter = new ScriptedAdapter((target, _) =>
            target.ProviderConnectionId == "builtin-cloud-fallback"
                ? throw new HttpRequestException($"429 from https://llm.example.test using {FakeApiKey}", null, HttpStatusCode.TooManyRequests)
                : throw new InvalidOperationException("model 'qwen2.5-coder:7b' not found, try pulling it first"));
        var (router, db) = CreateRouter(adapter);
        await using var _ = db;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Route(router));

        Assert.Contains("cloud fallback (cloud-model) is rate limited", ex.Message);
        Assert.Contains("local Ollama (qwen2.5-coder:7b) model not found", ex.Message);
        Assert.DoesNotContain(FakeApiKey, ex.Message);
        Assert.DoesNotContain("llm.example.test", ex.Message);
    }

    [Fact]
    public async Task EveryInteractiveRunGetsItsOwnIdempotencyKey()
    {
        // Regression: ai_runs.idempotency_key is unique in PostgreSQL; router runs used to leave it empty, so every
        // Copilot answer after the first failed with 23505. (The in-memory provider does not enforce the index, so
        // assert the keys directly.)
        var adapter = new ScriptedAdapter((target, _) => new ModelCompletionResult("ok", target.ModelId, target.ProviderType, 1, 1));
        var (router, db) = CreateRouter(adapter);
        await using var _ = db;

        await Route(router);
        await Route(router);

        var keys = await db.AiRuns.Select(r => r.IdempotencyKey).ToListAsync();
        Assert.Equal(2, keys.Count);
        Assert.All(keys, k => Assert.False(string.IsNullOrWhiteSpace(k)));
        Assert.All(keys, k => Assert.True(k.Length <= 64));
        Assert.Equal(2, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task MissingPreferredOllamaModelFallsBackToSmallerPulledModel()
    {
        var adapter = new ScriptedAdapter((target, _) => target.ModelId switch
        {
            "qwen2.5-coder:1.5b" => new ModelCompletionResult("small model answer", target.ModelId, target.ProviderType, 1, 1),
            "cloud-model" => throw new HttpRequestException("busy", null, HttpStatusCode.TooManyRequests),
            _ => throw new InvalidOperationException($"model '{target.ModelId}' not found, try pulling it first"),
        });
        var (router, db) = CreateRouter(adapter, new Dictionary<string, string?>
        {
            ["AI:OllamaAutoPullModels:0"] = "qwen2.5-coder:1.5b",
            ["AI:OllamaAutoPullModels:1"] = "nomic-embed-text",
            ["AI:OllamaAutoPullModels:2"] = "qwen2.5-coder:7b",
        });
        await using var _ = db;

        var (result, _) = await Route(router);

        Assert.Equal("small model answer", result.Content);
        // 7b first (preferred), then the 1.5b; the embedding model is never used for chat.
        Assert.Equal(["cloud-model", "qwen2.5-coder:7b", "qwen2.5-coder:1.5b"], adapter.InvokedModels);
    }

    [Fact]
    public void CancelledRequestIsClassifiedAsTimeoutEvenWhenItWrapsASocketError()
    {
        // A cancelled HTTP read surfaces as TaskCanceledException -> IOException -> SocketException (operation aborted).
        var wrapped = new TaskCanceledException(
            "The operation was canceled.",
            new IOException("Unable to read data from the transport connection.", new System.Net.Sockets.SocketException(995)));

        Assert.Equal("timed out", ModelRouterService.ClassifyFailure(wrapped));
        Assert.Equal("is unreachable", ModelRouterService.ClassifyFailure(
            new HttpRequestException("connect failed", new System.Net.Sockets.SocketException(10061))));
    }

    [Fact]
    public void SharedOutboundPolicyAllowsLongCallsAndDoesNotRetryPosts()
    {
        var options = new HttpStandardResilienceOptions();
        ServiceDefaultsExtensions.ConfigureLongRunningCalls(options);

        // gRPC code execution (compile + run) and LLM generations legitimately exceed the stock 10 s / 30 s limits.
        Assert.Equal(TimeSpan.FromSeconds(120), options.AttemptTimeout.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(180), options.TotalRequestTimeout.Timeout);
        Assert.True(options.CircuitBreaker.SamplingDuration >= options.AttemptTimeout.Timeout * 2);
    }

    [Fact]
    public async Task SharedOutboundPolicyDoesNotRetryUnsafeMethods()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddHttpClient("probe")
            .ConfigurePrimaryHttpMessageHandler(() => new CountingHandler(() =>
            {
                Interlocked.Increment(ref calls);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }))
            .AddStandardResilienceHandler(ServiceDefaultsExtensions.ConfigureLongRunningCalls);
        await using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("probe");
        using var response = await client.PostAsync("http://probe.test/chat", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, calls);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _respond;

        public CountingHandler(Func<HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond());
    }
}
