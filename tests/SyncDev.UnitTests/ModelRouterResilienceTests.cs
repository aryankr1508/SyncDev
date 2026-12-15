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
            return Task.FromResult(_script(target, cancellationToken));
        }
    }

    private static (ModelRouterService Router, IntelligenceDbContext Db) CreateRouter(IProviderAdapter adapter)
    {
        var db = new IntelligenceDbContext(new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"router-{Guid.NewGuid():N}")
            .Options);
        var protector = new ApiKeyProtector(DataProtectionProvider.Create("SyncDev.Tests"));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:FallbackApiKey"] = FakeApiKey,
                ["AI:FallbackBaseUrl"] = "https://llm.example.test/v1",
                ["AI:FallbackModel"] = "cloud-model",
                ["AI:OllamaUrl"] = "http://localhost:11434",
            })
            .Build();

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
