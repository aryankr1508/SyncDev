using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Execution;
using SyncDev.Execution.Data;
using SyncDev.Execution.Services;
using SyncDev.ServiceDefaults;
using Testcontainers.PostgreSql;
using Xunit;

namespace SyncDev.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class ExecutionPostgresIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("syncdev")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task ExecutionServiceMigratesPostgresAndPersistsVerifiedEvaluations()
    {
        await using var factory = new PostgresExecutionFactory(_postgres.GetConnectionString());
        using var channel = GrpcChannel.ForAddress(
            factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });
        var client = new ExecutionGrpc.ExecutionGrpcClient(channel);

        var evalRequest = new EvaluateCodeRequest
        {
            RoomId = "pg-exec-room",
            Revision = "r10",
            Language = "csharp",
            Source = "Console.WriteLine(42);",
            TimeoutMs = 4000,
        };
        evalRequest.TestCases.Add(new EvaluationTestCase
        {
            TestId = "t-1",
            Label = "Basic",
            Stdin = string.Empty,
            ExpectedOutput = "42",
            IsHidden = false,
        });

        var tokenService = factory.Services.GetRequiredService<ServiceTokenService>();
        var headers = new Metadata
        {
            { "Authorization", $"Bearer {tokenService.IssueToken("syncdev-execution")}" },
        };

        var reply = await client.EvaluateAsync(evalRequest, headers);
        Assert.True(reply.Verified);
        Assert.Equal(1, reply.PassedCount);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExecutionDbContext>();
        var saved = await db.Evaluations.SingleAsync();
        Assert.Equal("pg-exec-room", saved.RoomId);
        Assert.True(saved.Verified);
        Assert.Equal(1, await db.OutboxMessages.CountAsync());
    }

    private sealed class PostgresExecutionFactory : WebApplicationFactory<ExecutionEntryPoint>
    {
        private readonly string _connectionString;

        public PostgresExecutionFactory(string connectionString)
        {
            _connectionString = connectionString;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:syncdev", _connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.UseSetting("Services:InternalAuthKey", "integration-test-internal-jwt-signing-key-32bytes!");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IExecutionRunner>();
                services.AddSingleton<IExecutionRunner, DeterministicRunner>();
            });
        }
    }

    private sealed class DeterministicRunner : IExecutionRunner
    {
        public bool IsSupported(string language) => true;

        public Task<ExecutionRunOutput> ExecuteAsync(ExecutionRunInput input, CancellationToken cancellationToken) =>
            Task.FromResult(new ExecutionRunOutput("success", "42\n", string.Empty, 0, 8, "deterministic"));
    }
}
