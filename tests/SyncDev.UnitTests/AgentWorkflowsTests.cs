using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class AgentWorkflowsTests
{
    private sealed class StubAgentProviderAdapter : IProviderAdapter
    {
        private readonly Func<string, string, string> _responder;

        public StubAgentProviderAdapter(Func<string, string, string> responder)
        {
            _responder = responder;
        }

        public List<string> PromptsSeen { get; } = [];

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
            PromptsSeen.Add(userPrompt);
            return Task.FromResult(new ModelCompletionResult(
                _responder(systemPrompt, userPrompt),
                target.ModelId,
                target.ProviderType,
                40,
                25));
        }
    }

    private static ServiceProvider BuildProvider(string dbName, StubAgentProviderAdapter adapter)
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AI:OllamaUrl"] = "http://localhost:11434" })
            .Build());
        services.AddSingleton<IDataProtectionProvider>(DataProtectionProvider.Create("SyncDev.Tests"));
        services.AddSingleton<ApiKeyProtector>();
        services.AddSingleton<IProviderAdapter>(adapter);
        services.AddDbContext<IntelligenceDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<ModelRouterService>();
        services.AddScoped<IAiRunWorkflow, CopilotAgentWorkflow>();
        services.AddScoped<IAiRunWorkflow, FixVerifyWorkflow>();
        services.AddScoped<IAiRunWorkflow, EvidencePanelWorkflow>();
        services.AddScoped<IAiRunWorkflow, InterviewerCopilotWorkflow>();
        services.AddScoped<IAiRunWorkflow, ReplayChaptersWorkflow>();
        services.AddScoped<IAiRunWorkflow, TutorWorkflow>();
        services.AddScoped<IAiRunWorkflow, IncidentWriterWorkflow>();
        services.AddLogging();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task CopilotAgentAndFixVerifyProducePendingVerificationProposals()
    {
        var dbName = $"agent-wf-{Guid.NewGuid():N}";
        var adapter = new StubAgentProviderAdapter((_, prompt) =>
        {
            if (prompt.Contains("hunks", StringComparison.OrdinalIgnoreCase))
            {
                return """
                    {
                      "plan": "Fix addition operator",
                      "hunks": [
                        {
                          "filePath": "main.js",
                          "startLine": 1,
                          "endLine": 1,
                          "originalSnippet": "return a - b;",
                          "replacementSnippet": "return a + b;",
                          "reason": "Use +"
                        }
                      ]
                    }
                    """;
            }

            return "1. Inspect subtraction bug.\n2. Replace '-' with '+'.";
        });

        await using var sp = BuildProvider(dbName, adapter);
        var worker = new AiRunWorker(
            sp.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AiRunWorker>.Instance,
            TimeProvider.System);

        var agentRunId = Guid.NewGuid();
        var fixRunId = Guid.NewGuid();
        using (var seedScope = sp.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
            db.AiRuns.AddRange(
                new AiRunEntity
                {
                    AiRunId = agentRunId,
                    RoomId = "r-agent",
                    WorkspaceId = "ws-1",
                    Workflow = "copilot-agent",
                    CallerRole = "host",
                    Status = "queued",
                    IdempotencyKey = $"key-{agentRunId:N}",
                    InputJson = JsonSerializer.Serialize(new
                    {
                        prompt = "Fix bug",
                        language = "javascript",
                        code = "function add(a, b) {\n  return a - b;\n}",
                        revision = "rev-1",
                    }),
                },
                new AiRunEntity
                {
                    AiRunId = fixRunId,
                    RoomId = "r-fix",
                    WorkspaceId = "ws-1",
                    Workflow = "fix-verify",
                    CallerRole = "host",
                    Status = "queued",
                    IdempotencyKey = $"key-{fixRunId:N}",
                    InputJson = JsonSerializer.Serialize(new
                    {
                        prompt = "Fix failing test",
                        language = "javascript",
                        code = "function add(a, b) {\n  return a - b;\n}",
                        stderr = "AssertionError: expected 5 got 1",
                        revision = "rev-2",
                    }),
                });
            await db.SaveChangesAsync();
        }

        await worker.ProcessNextRunAsync(CancellationToken.None);
        await worker.ProcessNextRunAsync(CancellationToken.None);

        using var checkScope = sp.CreateScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
        var agentRun = await checkDb.AiRuns.Include(r => r.Steps).FirstAsync(r => r.AiRunId == agentRunId);
        var fixRun = await checkDb.AiRuns.Include(r => r.Steps).FirstAsync(r => r.AiRunId == fixRunId);

        Assert.Equal("completed", agentRun.Status);
        Assert.Equal(2, agentRun.Steps.Count);
        Assert.Equal("completed", fixRun.Status);
        Assert.Equal(3, fixRun.Steps.Count);

        var proposals = await checkDb.AiProposals.ToListAsync();
        Assert.Equal(2, proposals.Count);
        Assert.All(proposals, p => Assert.Equal("pending_verification", p.Status));

        // Verify GetRun returns ordered steps + linked proposal.
        var router = checkScope.ServiceProvider.GetRequiredService<ModelRouterService>();
        var protector = checkScope.ServiceProvider.GetRequiredService<ApiKeyProtector>();
        var config = checkScope.ServiceProvider.GetRequiredService<IConfiguration>();
        var grpc = new IntelligenceGrpcService(
            checkDb,
            router,
            adapter,
            protector,
            new SsrfUrlGuard(config),
            TimeProvider.System,
            NullLogger<IntelligenceGrpcService>.Instance);

        var runReply = await grpc.GetRun(
            new GetAiRunRequest { AiRunId = agentRunId.ToString(), RoomId = "r-agent" },
            new LocalCallContext());

        Assert.True(runReply.Found);
        Assert.Equal("completed", runReply.Status);
        Assert.Equal("pending_verification", runReply.ProposalStatus);
        Assert.Equal(2, runReply.Steps.Count);
    }

    [Fact]
    public async Task EvidencePanelFansOutThreeAnalystsAndReplayChaptersCreatesMarkers()
    {
        var dbName = $"panel-wf-{Guid.NewGuid():N}";
        var adapter = new StubAgentProviderAdapter((_, prompt) =>
            prompt.Contains("Synthesize", StringComparison.OrdinalIgnoreCase)
                ? "Strong candidate: clean O(n) solution with verified tests."
                : "Solid engineering signal observed.");

        await using var sp = BuildProvider(dbName, adapter);
        var worker = new AiRunWorker(
            sp.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AiRunWorker>.Instance,
            TimeProvider.System);

        var panelRunId = Guid.NewGuid();
        var chaptersRunId = Guid.NewGuid();
        using (var seedScope = sp.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
            db.AiRuns.AddRange(
                new AiRunEntity
                {
                    AiRunId = panelRunId,
                    RoomId = "r-int",
                    WorkspaceId = "ws-1",
                    Workflow = "evidence-panel",
                    CallerRole = "host",
                    Status = "queued",
                    IdempotencyKey = $"key-{panelRunId:N}",
                    InputJson = JsonSerializer.Serialize(new
                    {
                        language = "python",
                        code = "def solve(x): return x * 2",
                        eventsSummary = "- [10:00] checkpoint by Host",
                        verificationSummary = "6/6 passed",
                    }),
                },
                new AiRunEntity
                {
                    AiRunId = chaptersRunId,
                    RoomId = "r-int",
                    WorkspaceId = "ws-1",
                    Workflow = "replay-chapters",
                    CallerRole = "host",
                    Status = "queued",
                    IdempotencyKey = $"key-{chaptersRunId:N}",
                    InputJson = JsonSerializer.Serialize(new
                    {
                        language = "python",
                        eventsSummary = "- [10:00] code by Alice",
                        events = new[]
                        {
                            new { revision = "r1", eventType = "code", actorName = "Alice" },
                            new { revision = "r2", eventType = "checkpoint", actorName = "Host" },
                        },
                    }),
                });
            await db.SaveChangesAsync();
        }

        await worker.ProcessNextRunAsync(CancellationToken.None);
        await worker.ProcessNextRunAsync(CancellationToken.None);

        using var checkScope = sp.CreateScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
        var panelRun = await checkDb.AiRuns.Include(r => r.Steps).FirstAsync(r => r.AiRunId == panelRunId);
        var chaptersRun = await checkDb.AiRuns.Include(r => r.Steps).FirstAsync(r => r.AiRunId == chaptersRunId);

        Assert.Equal("completed", panelRun.Status);
        Assert.Equal(4, panelRun.Steps.Count); // 3 concurrent analysts + 1 scorecard-draft
        Assert.Contains("requiresHumanSignOff\":true", panelRun.PropertiesJson, StringComparison.Ordinal);

        Assert.Equal("completed", chaptersRun.Status);
        Assert.Single(chaptersRun.Steps);
        Assert.Contains("chapters", chaptersRun.PropertiesJson, StringComparison.Ordinal);
    }

    private sealed class LocalCallContext : ServerCallContext
    {
        private readonly Metadata _headers = [];
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "127.0.0.1";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(5);
        protected override Metadata RequestHeadersCore => _headers;
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => _headers;
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore { get; } = new(null, []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => null!;
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
