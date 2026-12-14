using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.Gateway.Services;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using SyncDev.Knowledge.Services;
using SyncDev.Seed;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class Phase9GrowthAndSaaSTests
{
    private sealed class StubAdapter : IProviderAdapter
    {
        public Task<(bool Ok, string Message, IReadOnlyList<string> Models)> TestConnectionAsync(ProviderTarget target, CancellationToken cancellationToken) =>
            Task.FromResult<(bool, string, IReadOnlyList<string>)>((true, "OK", [target.ModelId]));

        public Task<ModelCompletionResult> CompleteAsync(ProviderTarget target, string systemPrompt, string userPrompt, CancellationToken cancellationToken) =>
            Task.FromResult(new ModelCompletionResult("Generated problem / validation / critique", target.ModelId, target.ProviderType, 30, 20));
    }

    private sealed class DummyTenantAccessor : ITenantAccessor
    {
        public Guid? CurrentWorkspaceId { get; set; }
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    [Fact]
    public async Task ProblemGeneratorWorkflowProducesThreeSteps()
    {
        var opts = new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"probgen-{Guid.NewGuid():N}")
            .Options;
        await using var db = new IntelligenceDbContext(opts);
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AI:OllamaUrl"] = "http://localhost:11434" })
            .Build();
        var router = new ModelRouterService(
            db,
            new StubAdapter(),
            new ApiKeyProtector(DataProtectionProvider.Create("SyncDev.Tests")),
            cfg,
            TimeProvider.System,
            NullLogger<ModelRouterService>.Instance);

        var run = new AiRunEntity
        {
            AiRunId = Guid.NewGuid(),
            RoomId = "r-gen-1",
            WorkspaceId = "ws-gen-1",
            Workflow = "problem-generator",
            CallerRole = "host",
            InputJson = "{\"topic\":\"graphs\",\"difficulty\":\"hard\",\"language\":\"csharp\"}",
        };
        db.AiRuns.Add(run);
        await db.SaveChangesAsync();

        var workflow = new ProblemGeneratorWorkflow(db, router, TimeProvider.System);
        await workflow.ExecuteAsync(run, CancellationToken.None);

        var steps = await db.AiRunSteps.Where(s => s.AiRunId == run.AiRunId).OrderBy(s => s.StepOrder).ToListAsync();
        Assert.Equal(3, steps.Count);
        Assert.Equal(["generator", "validator", "critic"], steps.Select(s => s.Kind).ToArray());
    }

    [Fact]
    public async Task EntitlementServiceEnforcesConcurrencyAndDailyQuotas()
    {
        var opts = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"entitlement-{Guid.NewGuid():N}")
            .Options;
        await using var db = new CoreDbContext(opts);
        var wsId = Guid.NewGuid();
        db.Workspaces.Add(new WorkspaceEntity { WorkspaceId = wsId, Name = "FreeWS", Slug = "free-ws", Plan = "free" });
        await db.SaveChangesAsync();

        var svc = new PlanCatalogEntitlementService(db, TimeProvider.System);
        var check = await svc.CheckExecutionAllowedAsync(wsId, CancellationToken.None);
        Assert.True(check.Allowed);
        Assert.Equal(2, check.Quota.MaxConcurrentExecutions);

        using var slot1 = svc.TryAcquireExecutionSlot(wsId, check.Quota);
        using var slot2 = svc.TryAcquireExecutionSlot(wsId, check.Quota);
        Assert.NotNull(slot1);
        Assert.NotNull(slot2);
        Assert.Null(svc.TryAcquireExecutionSlot(wsId, check.Quota));

        await svc.RecordExecutionUsageAsync(wsId, check.Quota.MaxDailyExecutionSeconds * 1000L, isEvaluation: true, CancellationToken.None);
        var exhausted = await svc.CheckExecutionAllowedAsync(wsId, CancellationToken.None);
        Assert.False(exhausted.Allowed);
    }

    [Fact]
    public void TotpServiceVerifiesCodesAndConsumesRecoveryCodesOnce()
    {
        var totp = new TotpService(TimeProvider.System);
        var secret = TotpService.GenerateBase32Secret();
        var secretBytes = typeof(TotpService)
            .GetMethod("FromBase32", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [secret]) as byte[];
        var code = TotpService.ComputeTotp(secretBytes!, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        Assert.True(totp.VerifyCode(secret, code));
        Assert.False(totp.VerifyCode(secret, "000000"));

        var (codes, hashes) = TotpService.GenerateRecoveryCodes(2);
        Assert.True(TotpService.TryConsumeRecoveryCode(hashes, codes[0], out var nextHashes));
        Assert.False(TotpService.TryConsumeRecoveryCode(nextHashes, codes[0], out _));
    }

    [Fact]
    public async Task MaintenanceModeBlocksWritesWith503AndAllowsStatusReads()
    {
        await using var factory = new GatewaySmokeEndpointTests.GatewayFactory()
            .WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["Maintenance:ReadOnly"] = "true" });
            }));

        using var client = factory.CreateClient();
        var statusResp = await client.GetAsync("/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);

        var publicStatusResp = await client.GetAsync("/public/status");
        Assert.Equal(HttpStatusCode.OK, publicStatusResp.StatusCode);
        var publicHtml = await publicStatusResp.Content.ReadAsStringAsync();
        Assert.Contains("SyncDev System Status", publicHtml, StringComparison.Ordinal);

        var writeResp = await client.PostAsJsonAsync("/api/room-sync", new { action = "create", roomId = "maint-1" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, writeResp.StatusCode);
        var json = await writeResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("MAINTENANCE_READ_ONLY", json.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task TenantFiltersFailClosedOnTrainingPathsAndProblems()
    {
        var accessor = new DummyTenantAccessor();
        var opts = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"tenant-iso-{Guid.NewGuid():N}")
            .Options;
        await using var db = new CoreDbContext(opts, accessor);
        var ws1 = Guid.NewGuid();
        var ws2 = Guid.NewGuid();
        db.TrainingPaths.Add(new TrainingPathEntity { TrainingPathId = Guid.NewGuid(), WorkspaceId = ws1, Title = "WS1 Path" });
        db.TrainingPaths.Add(new TrainingPathEntity { TrainingPathId = Guid.NewGuid(), WorkspaceId = ws2, Title = "WS2 Path" });
        await db.SaveChangesAsync();

        // Fail closed when CurrentWorkspaceId is null
        Assert.Empty(await db.TrainingPaths.ToListAsync());

        // Scoped to ws1 returns only ws1
        accessor.CurrentWorkspaceId = ws1;
        var ws1Paths = await db.TrainingPaths.ToListAsync();
        Assert.Single(ws1Paths);
        Assert.Equal("WS1 Path", ws1Paths[0].Title);
    }

    [Fact]
    public async Task SeedGuardAndAzureAiSearchEnforceLocalAndTenantPolicies()
    {
        Assert.True(SeedGuard.IsLocalConnectionString("Host=localhost;Database=syncdev"));
        Assert.False(SeedGuard.IsLocalConnectionString("Host=prod.db.example.com;Database=syncdev"));

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:LocalModelsOnly"] = "true",
                ["Knowledge:AzureSearch:Endpoint"] = "https://example.search.windows.net",
                ["Knowledge:AzureSearch:ApiKey"] = "key",
            })
            .Build();
        var azure = new AzureAiSearchService(new StubHttpClientFactory(), cfg);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            azure.SearchAsync(new KnowledgeSearchRequest { WorkspaceId = "ws-1", Query = "test" }, CancellationToken.None));

        var filter = AzureAiSearchService.BuildODataFilter(new KnowledgeSearchRequest { WorkspaceId = "ws-1", CallerRole = "participant" });
        Assert.Equal("workspace_id eq 'ws-1' and visibility eq 'all'", filter);
    }
}
