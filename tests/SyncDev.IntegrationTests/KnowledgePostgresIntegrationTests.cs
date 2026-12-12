using System.Data;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Knowledge;
using SyncDev.Knowledge.Data;
using SyncDev.ServiceDefaults;
using Testcontainers.PostgreSql;
using Xunit;

namespace SyncDev.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class KnowledgePostgresIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("syncdev")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task KnowledgeMigratesPgvectorIndexesEnforcesAuthAndPreFiltersBeforeRrf()
    {
        await using var factory = new PostgresKnowledgeFactory(_postgres.GetConnectionString());
        using var channel = GrpcChannel.ForAddress(
            factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });
        var client = new KnowledgeGrpc.KnowledgeGrpcClient(channel);

        // 1. Unauthenticated gRPC calls must be rejected.
        var unauthEx = await Assert.ThrowsAsync<RpcException>(() =>
            client.SearchAsync(new KnowledgeSearchRequest
            {
                WorkspaceId = "ws-alpha",
                CallerRole = "host",
                Query = "cache invalidation",
            }).ResponseAsync);
        Assert.Equal(StatusCode.Unauthenticated, unauthEx.StatusCode);

        // 2. Verify HNSW cosine & FTS GIN indexes exist after migration.
        await using (var conn = new NpgsqlConnection(_postgres.GetConnectionString()))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                """
                SELECT indexname
                FROM pg_indexes
                WHERE schemaname = 'knowledge' AND tablename = 'chunks'
                """,
                conn);
            var indexNames = new List<string>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                indexNames.Add(reader.GetString(0));
            }

            Assert.Contains("knowledge_chunks_embedding_hnsw_idx", indexNames);
            Assert.Contains("knowledge_chunks_content_fts_idx", indexNames);
        }

        // 3. Ingest public, host-only, and cross-tenant docs with valid Service JWT.
        var tokenService = factory.Services.GetRequiredService<ServiceTokenService>();
        var headers = new Metadata
        {
            { "Authorization", $"Bearer {tokenService.IssueToken("syncdev-knowledge")}" },
        };

        await client.IngestDocumentAsync(new IngestDocumentRequest
        {
            WorkspaceId = "ws-alpha",
            Scope = "workspace",
            Visibility = "all",
            SourceType = "docs",
            Title = "Postgres Outbox Pattern",
            Content = "## Transactional Outbox\nUse SELECT FOR UPDATE SKIP LOCKED when polling outbox rows across replicas.",
            FileName = "outbox.md",
        }, headers);

        await client.IngestDocumentAsync(new IngestDocumentRequest
        {
            WorkspaceId = "ws-alpha",
            Scope = "workspace",
            Visibility = "host-only",
            SourceType = "docs",
            Title = "Host Answer Rubric",
            Content = "## Reference Answer\nInterviewers verify FOR UPDATE SKIP LOCKED and execution strategy retries.",
            FileName = "rubric.md",
        }, headers);

        await client.IngestDocumentAsync(new IngestDocumentRequest
        {
            WorkspaceId = "ws-beta",
            Scope = "workspace",
            Visibility = "all",
            SourceType = "docs",
            Title = "Beta Secret Architecture",
            Content = "## Beta Outbox\nBeta tenant uses SKIP LOCKED internally as well.",
            FileName = "beta.md",
        }, headers);

        // 4. Participant search in ws-alpha must NOT see host-only rubric or ws-beta docs.
        var participantResp = await client.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "ws-alpha",
            CallerRole = "participant",
            Query = "SKIP LOCKED outbox",
            TopK = 5,
        }, headers);
        Assert.Single(participantResp.Hits);
        Assert.Equal("Postgres Outbox Pattern", participantResp.Hits[0].Title);

        // 5. Host search in ws-alpha sees both public and host-only docs, never ws-beta.
        var hostResp = await client.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "ws-alpha",
            CallerRole = "host",
            Query = "SKIP LOCKED outbox",
            TopK = 5,
        }, headers);
        Assert.Equal(2, hostResp.Hits.Count);
        Assert.DoesNotContain(hostResp.Hits, h => h.Title == "Beta Secret Architecture");

        // 6. Unrelated query returns 0 hits cleanly.
        var emptyResp = await client.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "ws-alpha",
            CallerRole = "host",
            Query = "nonexistent quantum entanglement compiler flag",
            TopK = 5,
        }, headers);
        Assert.Empty(emptyResp.Hits);
    }

    private sealed class PostgresKnowledgeFactory : WebApplicationFactory<KnowledgeEntryPoint>
    {
        private readonly string _connectionString;

        public PostgresKnowledgeFactory(string connectionString)
        {
            _connectionString = connectionString;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:syncdev", _connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.UseSetting("Services:InternalAuthKey", "integration-test-internal-jwt-signing-key-32bytes!");
        }
    }
}
