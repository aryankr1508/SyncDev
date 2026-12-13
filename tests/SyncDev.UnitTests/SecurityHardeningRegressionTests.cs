using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Execution;
using SyncDev.Execution.Data;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.Gateway.Services;
using SyncDev.Intelligence;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using SyncDev.ServiceDefaults;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class SecurityHardeningRegressionTests
{
    [Fact]
    public async Task CoreDbContextGlobalQueryFilterFailsClosedWithoutTenantContext()
    {
        var dbName = $"fail-closed-{Guid.NewGuid():N}";
        var opts = new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(dbName).Options;
        var wsId = Guid.NewGuid();

        // Seed problem using explicit tenant context.
        var seedTenant = new ScopedTenantAccessor { CurrentWorkspaceId = wsId };
        await using (var seedDb = new CoreDbContext(opts, seedTenant))
        {
            seedDb.Problems.Add(new ProblemEntity
            {
                ProblemId = Guid.NewGuid(),
                WorkspaceId = wsId,
                Slug = "secret-prob",
                Title = "Secret Problem",
            });
            await seedDb.SaveChangesAsync();
        }

        // Without active tenant context (CurrentWorkspaceId == null), global query filter returns zero rows.
        var emptyTenant = new ScopedTenantAccessor { CurrentWorkspaceId = null };
        await using var unauthenticatedDb = new CoreDbContext(opts, emptyTenant);
        Assert.Empty(await unauthenticatedDb.Problems.ToListAsync());

        // Matching tenant sees only its own problems.
        await using var authorizedDb = new CoreDbContext(opts, new ScopedTenantAccessor { CurrentWorkspaceId = wsId });
        Assert.Single(await authorizedDb.Problems.ToListAsync());
    }

    [Fact]
    public async Task OidcIdentityLookupPreventsUnverifiedEmailTakeover()
    {
        var opts = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"oidc-{Guid.NewGuid():N}")
            .Options;
        await using var db = new CoreDbContext(opts, new ScopedTenantAccessor());
        var svc = new WorkspaceContextService(db, new ScopedTenantAccessor(), TimeProvider.System);

        var alice = await svc.UpsertUserAndWorkspaceAsync(
            "alice@example.com",
            emailVerified: true,
            "Alice Original",
            "oidc",
            "sub-alice-1",
            CancellationToken.None);

        // Attacker signs in with a different provider subject and unverified claim for alice@example.com.
        var attacker = await svc.UpsertUserAndWorkspaceAsync(
            "alice@example.com",
            emailVerified: false,
            "Attacker",
            "oidc",
            "sub-attacker-2",
            CancellationToken.None);

        Assert.NotEqual(alice.UserId, attacker.UserId);
        Assert.DoesNotContain(
            await db.WorkspaceMembers.Where(m => m.UserId == attacker.UserId).Select(m => m.WorkspaceId).ToListAsync(),
            id => db.WorkspaceMembers.Any(m => m.UserId == alice.UserId && m.WorkspaceId == id));
    }

    [Fact]
    public async Task ServiceJwtRejectsUnauthenticatedAndWrongAudienceGrpcCallsToExecution()
    {
        await using var execFactory = new WebApplicationFactory<ExecutionEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Messaging:Transport", "InMemory");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IDbContextOptionsConfiguration<ExecutionDbContext>>();
                    services.RemoveAll<DbContextOptions<ExecutionDbContext>>();
                    services.RemoveAll<ExecutionDbContext>();
                    services.AddDbContext<ExecutionDbContext>(o => o.UseInMemoryDatabase($"exec-jwt-{Guid.NewGuid():N}"));
                });
            });

        using var httpClient = execFactory.CreateClient();
        using var channel = GrpcChannel.ForAddress(
            execFactory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = execFactory.Server.CreateHandler() });
        var grpc = new ExecutionGrpc.ExecutionGrpcClient(channel);

        // 1. Missing bearer token -> Unauthenticated
        var unauthEx = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.RunAsync(new RunCodeRequest { Language = "csharp", Source = "Console.Write(1);" }).ResponseAsync);
        Assert.Equal(StatusCode.Unauthenticated, unauthEx.StatusCode);

        // 2. Token scoped for Intelligence rejected by Execution (PermissionDenied)
        var tokens = execFactory.Services.GetRequiredService<ServiceTokenService>();
        var wrongAudience = tokens.IssueToken("syncdev-intelligence");
        var wrongAudEx = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.RunAsync(
                new RunCodeRequest { Language = "csharp", Source = "Console.Write(1);" },
                new Metadata { { "authorization", $"Bearer {wrongAudience}" } }).ResponseAsync);
        Assert.Equal(StatusCode.PermissionDenied, wrongAudEx.StatusCode);

        // 3. Valid audience token passes auth middleware and enters validation
        var validToken = tokens.IssueToken("syncdev-execution");
        var invalidArgEx = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.RunAsync(
                new RunCodeRequest { Language = "brainfuck", Source = "++" },
                new Metadata { { "authorization", $"Bearer {validToken}" } }).ResponseAsync);
        Assert.Equal(StatusCode.InvalidArgument, invalidArgEx.StatusCode);
    }

    [Fact]
    public async Task ReportsRejectQueryStringHostKeyAndDevLoginDisabledWhenOidcConfigured()
    {
        await using var oidcFactory = new GatewaySmokeEndpointTests.GatewayFactory()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Auth:Oidc:Authority"] = "https://idp.example.com",
                        ["Auth:Oidc:ClientId"] = "syncdev-web",
                    });
                });
            });

        using var client = oidcFactory.CreateClient();
        var devLoginResp = await client.PostAsJsonAsync("/api/auth/dev-login", new
        {
            email = "anyone@example.com",
            displayName = "Attacker",
        });
        Assert.Equal(HttpStatusCode.NotFound, devLoginResp.StatusCode);

        // Create room via room-sync and verify query-string ?hostKey= does not authorize /reports/{roomId}
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId = "rep-qs-check",
            clientId = "h1",
            clientToken = "ht1",
            username = "Host",
            hostKey = "secret-hk-99",
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/reports/rep-qs-check?hostKey=secret-hk-99")).StatusCode);

        // Header x-syncdev-host-key succeeds cleanly.
        var headerReq = new HttpRequestMessage(HttpMethod.Get, "/reports/rep-qs-check");
        headerReq.Headers.Add("x-syncdev-host-key", "secret-hk-99");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(headerReq)).StatusCode);
    }

    [Fact]
    public void ServiceTokenServiceSupportsPerServiceKeysAndDistinctCallerIdentity()
    {
        var env = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Production };
        var gatewayConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Services:CallerIdentity"] = "syncdev-gateway",
                ["Services:InternalAuthKey"] = "shared-fallback-key-32-bytes-long!!",
                ["Services:ServiceKeys:syncdev-gateway"] = "gateway-only-secret-key-32-bytes!!",
                ["Services:ServiceKeys:syncdev-intelligence"] = "intel-only-secret-key-32-bytes!!",
            })
            .Build();
        var intelConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Services:CallerIdentity"] = "syncdev-intelligence",
                ["Services:InternalAuthKey"] = "shared-fallback-key-32-bytes-long!!",
                ["Services:ServiceKeys:syncdev-gateway"] = "gateway-only-secret-key-32-bytes!!",
                ["Services:ServiceKeys:syncdev-intelligence"] = "intel-only-secret-key-32-bytes!!",
            })
            .Build();

        var gatewayTokens = new ServiceTokenService(gatewayConfig, env);
        var intelTokens = new ServiceTokenService(intelConfig, env);

        var token = gatewayTokens.IssueToken("syncdev-intelligence");
        Assert.True(intelTokens.TryValidateToken(token, "syncdev-intelligence", out _, out var subject));
        Assert.Equal("syncdev-gateway", subject);

        var rogueConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Services:CallerIdentity"] = "syncdev-rogue",
                ["Services:InternalAuthKey"] = "rogue-only-secret-key-32-bytes!!!!",
            })
            .Build();
        var rogueToken = new ServiceTokenService(rogueConfig, env).IssueToken("syncdev-intelligence");
        Assert.False(intelTokens.TryValidateToken(rogueToken, "syncdev-intelligence", out _, out _));
    }

    [Fact]
    public async Task StartRunRejectsSecondActiveRunForSameRoom()
    {
        // Use WebApplicationFactory with a unique InMemory database to avoid cross-scope issues.
        var dbName = $"intel-active-{Guid.NewGuid():N}";
        await using var factory = new WebApplicationFactory<IntelligenceEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Messaging:Transport", "InMemory");
                builder.UseSetting("ConnectionStrings:syncdev", "InMemory"); // Will be overridden below
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IDbContextOptionsConfiguration<IntelligenceDbContext>>();
                    services.RemoveAll<DbContextOptions<IntelligenceDbContext>>();
                    services.RemoveAll<IntelligenceDbContext>();
                    services.AddDbContext<IntelligenceDbContext>(o => o.UseInMemoryDatabase(dbName));
                });
            });

        // Seed an active run directly in the database
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
            db.AiRuns.Add(new AiRunEntity
            {
                AiRunId = Guid.NewGuid(),
                RoomId = "room-active-1",
                Workflow = "evidence-panel",
                PromptVersion = "v1",
                Status = "running",
                IdempotencyKey = "idem-existing-1",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using var httpClient = factory.CreateClient();
        using var channel = GrpcChannel.ForAddress(
            factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });
        var grpc = new IntelligenceGrpc.IntelligenceGrpcClient(channel);

        // Get a valid gateway service token
        var tokens = factory.Services.GetRequiredService<ServiceTokenService>();
        var validGatewayToken = tokens.IssueToken("syncdev-intelligence", subjectOverride: "gateway");

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.StartRunAsync(
                new StartAiRunRequest
                {
                    RoomId = "room-active-1",
                    WorkspaceId = "ws-active-1",
                    Workflow = "evidence-panel",
                },
                new Metadata { { "authorization", $"Bearer {validGatewayToken}" } }).ResponseAsync);
        Assert.Equal(StatusCode.ResourceExhausted, ex.StatusCode);
    }

    // Minimal stubs for direct service testing
    private sealed class StubProviderAdapter : IProviderAdapter
    {
        public Task<(bool Ok, string Message, IReadOnlyList<string> Models)> TestConnectionAsync(
            ProviderTarget target, CancellationToken ct) =>
            Task.FromResult<(bool, string, IReadOnlyList<string>)>((true, "OK", [target.ModelId]));

        public Task<ModelCompletionResult> CompleteAsync(
            ProviderTarget target, string systemPrompt, string userPrompt, CancellationToken ct) =>
            Task.FromResult(new ModelCompletionResult("stub", target.ModelId, target.ProviderType, 0, 0));
    }

    private sealed class StubAgentWorkflow : IAiRunWorkflow
    {
        public string Name => "stub";
        public Task ExecuteAsync(AiRunEntity run, CancellationToken ct) =>
            Task.CompletedTask;
    }
}
