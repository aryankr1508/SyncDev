using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Contracts.Events.V1;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using SyncDev.Knowledge.Consumers;
using SyncDev.Knowledge.Data;
using SyncDev.Knowledge.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class KnowledgeRagTests
{
    private static KnowledgeDbContext CreateKnowledgeDb()
    {
        var opts = new DbContextOptionsBuilder<KnowledgeDbContext>()
            .UseInMemoryDatabase($"know-{Guid.NewGuid():N}")
            .Options;
        return new KnowledgeDbContext(opts);
    }

    private sealed class StubEmbeddingService : IKnowledgeEmbeddingService
    {
        public Task<Pgvector.Vector> EmbedAsync(string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(OllamaKnowledgeEmbeddingService.CreateDeterministicVector(text));
    }

    private sealed class StubProviderAdapter : IProviderAdapter
    {
        private readonly string _reply;

        public StubProviderAdapter(string reply)
        {
            _reply = reply;
        }

        public Task<(bool Ok, string Message, IReadOnlyList<string> Models)> TestConnectionAsync(
            ProviderTarget target,
            CancellationToken cancellationToken) =>
            Task.FromResult<(bool, string, IReadOnlyList<string>)>((true, "OK", [target.ModelId]));

        public Task<ModelCompletionResult> CompleteAsync(
            ProviderTarget target,
            string systemPrompt,
            string userPrompt,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ModelCompletionResult(_reply, target.ModelId, target.ProviderType, 12, 8));
    }

    private sealed class CapturingChatStream : IServerStreamWriter<CopilotChatChunk>
    {
        public WriteOptions? WriteOptions { get; set; }
        public List<CopilotChatChunk> Chunks { get; } = [];

        public Task WriteAsync(CopilotChatChunk message)
        {
            Chunks.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingKnowledgeClient : KnowledgeGrpc.KnowledgeGrpcClient
    {
        public List<IngestDocumentRequest> IngestedRequests { get; } = [];

        public override AsyncUnaryCall<IngestDocumentResponse> IngestDocumentAsync(
            IngestDocumentRequest request,
            CallOptions options)
        {
            IngestedRequests.Add(request);
            return new AsyncUnaryCall<IngestDocumentResponse>(
                Task.FromResult(new IngestDocumentResponse
                {
                    DocumentId = Guid.NewGuid().ToString(),
                    ChunkCount = 1,
                    EmbeddingModel = KnowledgeDbContext.FixedEmbeddingModel,
                }),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    [Fact]
    public void DocumentChunkerUsesHeadingsSymbolsAndValidatesSafetyLimits()
    {
        var md = """
            # Algorithms
            ## Sliding Window
            Maintain left and right pointers cleanly over contiguous windows.
            """;
        var mdChunks = DocumentChunker.ChunkDocument(md, "guide.md", "docs");
        Assert.NotEmpty(mdChunks);
        Assert.Contains(mdChunks, c => c.HeadingPath.Contains("Sliding Window", StringComparison.Ordinal));

        var code = """
            public class Solver
            {
                public int Sum(int a, int b) => a + b;
            }
            """;
        var codeChunks = DocumentChunker.ChunkDocument(code, "Solver.cs", "code");
        Assert.NotEmpty(codeChunks);
        Assert.Contains(codeChunks, c => c.SymbolName == "Solver");

        Assert.False(DocumentChunker.ValidateDocumentInput("bad", "abc\0def", "bad.txt").Valid);
        Assert.False(DocumentChunker.ValidateDocumentInput("bad", "echo hi", "script.sh").Valid);
        Assert.False(DocumentChunker.ValidateDocumentInput("big", new string('a', DocumentChunker.MaxUploadBytes + 1), "big.md").Valid);
    }

    [Fact]
    public async Task HybridSearchEnforcesWorkspaceRoomVisibilityAndRelevanceCutoff()
    {
        await using var db = CreateKnowledgeDb();
        var search = new HybridSearchService(db, new StubEmbeddingService(), TimeProvider.System);

        await search.IngestAsync(new IngestDocumentRequest
        {
            WorkspaceId = "ws-a",
            Scope = "workspace",
            Visibility = "all",
            SourceType = "docs",
            Title = "Public Caching Guide",
            Content = "## Redis Cache Aside\nAlways invalidate cache keys cleanly after Postgres transaction commits.",
            FileName = "caching.md",
        }, CancellationToken.None);

        await search.IngestAsync(new IngestDocumentRequest
        {
            WorkspaceId = "ws-a",
            Scope = "workspace",
            Visibility = "host-only",
            SourceType = "docs",
            Title = "Host Rubric Answer Key",
            Content = "## Grading Solution\nThe canonical answer expects invalidate cache keys after Postgres transaction commits.",
            FileName = "rubric.md",
        }, CancellationToken.None);

        await search.IngestAsync(new IngestDocumentRequest
        {
            WorkspaceId = "ws-b",
            Scope = "workspace",
            Visibility = "all",
            SourceType = "docs",
            Title = "Tenant B Secret",
            Content = "Tenant B proprietary cache keys and Postgres transaction architecture.",
            FileName = "tenantb.md",
        }, CancellationToken.None);

        var participantHits = await search.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "ws-a",
            CallerRole = "participant",
            Query = "invalidate cache keys Postgres",
            TopK = 5,
        }, CancellationToken.None);

        Assert.Single(participantHits);
        Assert.Equal("Public Caching Guide", participantHits[0].Title);

        var hostHits = await search.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "ws-a",
            CallerRole = "host",
            Query = "invalidate cache keys Postgres",
            TopK = 5,
        }, CancellationToken.None);

        Assert.Equal(2, hostHits.Count);
        Assert.DoesNotContain(hostHits, h => h.Title == "Tenant B Secret");

        var unrelatedHits = await search.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "ws-a",
            CallerRole = "host",
            Query = "kubernetes helm ingress TLS certificate",
            TopK = 5,
        }, CancellationToken.None);

        Assert.Empty(unrelatedHits);
    }

    [Fact]
    public async Task RoomIngestionConsumerIndexesOnlyDebuggingCheckpointsNeverInterviews()
    {
        await using var db = CreateKnowledgeDb();
        var search = new HybridSearchService(db, new StubEmbeddingService(), TimeProvider.System);
        var consumer = new RoomEventIngestionConsumer(search, NullLogger<RoomEventIngestionConsumer>.Instance);

        var interviewEvent = new EventEnvelopeV1
        {
            MessageId = "m1",
            RoomId = "room-int",
            RoomEvent = new RoomEventV1
            {
                EventId = "e1",
                Kind = "checkpoint",
                Mode = "interview",
                ActorName = "Candidate",
                Revision = "r1",
            },
        };
        interviewEvent.RoomEvent.Metadata["summary"] = "Secret candidate checkpoint note";
        await consumer.ConsumeAsync(interviewEvent, CancellationToken.None);
        Assert.Equal(0, await db.Documents.CountAsync());

        var debugEvent = new EventEnvelopeV1
        {
            MessageId = "m2",
            RoomId = "room-dbg",
            RoomEvent = new RoomEventV1
            {
                EventId = "e2",
                Kind = "checkpoint",
                Mode = "debugging",
                ActorName = "Dev",
                Revision = "r2",
            },
        };
        debugEvent.RoomEvent.Metadata["title"] = "Deadlock Root Cause";
        debugEvent.RoomEvent.Metadata["summary"] = "Lock ordering inversion resolved in payment worker.";
        await consumer.ConsumeAsync(debugEvent, CancellationToken.None);

        Assert.Equal(1, await db.Documents.CountAsync());
        var roomHits = await search.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "some-ws",
            RoomId = "room-dbg",
            CallerRole = "participant",
            Query = "deadlock lock ordering payment",
            TopK = 5,
        }, CancellationToken.None);
        Assert.Single(roomHits);

        var otherRoomHits = await search.SearchAsync(new KnowledgeSearchRequest
        {
            WorkspaceId = "some-ws",
            RoomId = "other-room",
            CallerRole = "host",
            Query = "deadlock lock ordering payment",
            TopK = 5,
        }, CancellationToken.None);
        Assert.Empty(otherRoomHits);
    }

    [Fact]
    public async Task IntelligenceDocsChatRequiresCitationsAndReportsNotFoundWhenEmpty()
    {
        var dbOpts = new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"intel-rag-{Guid.NewGuid():N}")
            .Options;
        await using var db = new IntelligenceDbContext(dbOpts);

        var adapter = new StubProviderAdapter("Use cache-aside with transactional outbox [Source: Caching Guide].");
        var protector = new ApiKeyProtector(DataProtectionProvider.Create("SyncDev.Tests"));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AI:OllamaUrl"] = "http://localhost:11434" })
            .Build();
        var router = new ModelRouterService(
            db,
            adapter,
            protector,
            config,
            TimeProvider.System,
            NullLogger<ModelRouterService>.Instance);
        var grpc = new IntelligenceGrpcService(
            db,
            router,
            adapter,
            protector,
            new SsrfUrlGuard(config),
            TimeProvider.System,
            NullLogger<IntelligenceGrpcService>.Instance);

        var emptyStream = new CapturingChatStream();
        await grpc.Chat(new CopilotChatRequest
        {
            RoomId = "r1",
            ClientId = "c1",
            CallerRole = "host",
            AiPolicy = "copilot",
            CopilotMode = "ask",
            Prompt = "@docs unknown topic",
            DocsRequested = true,
            DocsContext = "[]",
        }, emptyStream, TestServerCallContext.Create());

        Assert.Contains(emptyStream.Chunks, c => c.Kind == "token" && c.Content.Contains("Not found in knowledge base", StringComparison.OrdinalIgnoreCase));

        var citedStream = new CapturingChatStream();
        var docsJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                chunkId = "chk-1",
                documentId = "doc-1",
                title = "Caching Guide",
                headingPath = "Patterns",
                sourceType = "docs",
                rrfScore = 0.032,
                content = "Use cache-aside after transaction commits.",
            },
        });
        await grpc.Chat(new CopilotChatRequest
        {
            RoomId = "r1",
            ClientId = "c1",
            CallerRole = "host",
            AiPolicy = "copilot",
            CopilotMode = "ask",
            Prompt = "@docs how should cache invalidation work?",
            DocsRequested = true,
            DocsContext = docsJson,
        }, citedStream, TestServerCallContext.Create());

        Assert.Contains(citedStream.Chunks, c => c.Kind == "citation" && c.ProposalJson.Contains("Caching Guide", StringComparison.Ordinal));
        Assert.Contains(citedStream.Chunks, c => c.Kind == "token" && c.Content.Contains("Sources:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IndexWorkspaceProblemsNeverSendsHiddenTestsToKnowledge()
    {
        var capturingClient = new CapturingKnowledgeClient();
        var dbName = $"gw-know-{Guid.NewGuid():N}";
        await using var factory = new WebApplicationFactory<GatewayEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Messaging:Transport", "InMemory");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IDbContextOptionsConfiguration<CoreDbContext>>();
                    services.RemoveAll<DbContextOptions<CoreDbContext>>();
                    services.RemoveAll<CoreDbContext>();
                    services.AddDbContext<CoreDbContext>(opts => opts.UseInMemoryDatabase(dbName));
                    services.RemoveAll<KnowledgeGrpc.KnowledgeGrpcClient>();
                    services.AddSingleton<KnowledgeGrpc.KnowledgeGrpcClient>(capturingClient);
                });
            });

        using var client = factory.CreateClient();

        // Sign in via dev-login in Development to establish workspace & cookie.
        var loginResp = await client.PostAsJsonAsync("/api/auth/dev-login", new { email = "host@syncdev.test", displayName = "Host" });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginJson = await loginResp.Content.ReadFromJsonAsync<JsonElement>();
        var workspaceId = loginJson.GetProperty("workspaces")[0].GetProperty("workspaceId").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            var prob = new ProblemEntity
            {
                ProblemId = Guid.NewGuid(),
                WorkspaceId = workspaceId,
                Slug = "two-sum-secret",
                Title = "Two Sum",
                Mode = "interview",
                Difficulty = "medium",
                DefaultLanguage = "python",
                DescriptionMd = "Find two indices adding up to target.",
            };
            prob.Files.Add(new ProblemFileEntity
            {
                ProblemFileId = Guid.NewGuid(),
                ProblemId = prob.ProblemId,
                Path = "main.py",
                Content = "def two_sum(nums, target):\n    pass\n",
                SortOrder = 0,
            });
            prob.Tests.Add(new ProblemTestEntity
            {
                ProblemTestId = Guid.NewGuid(),
                ProblemId = prob.ProblemId,
                Label = "Secret Edge",
                Stdin = "TOP_SECRET_HIDDEN_INPUT_9911",
                ExpectedOutput = "TOP_SECRET_HIDDEN_OUTPUT_8822",
                IsHidden = true,
            });
            db.Problems.Add(prob);
            await db.SaveChangesAsync();
        }

        var indexResp = await client.PostAsync($"/api/workspaces/{workspaceId}/knowledge/index-problems", null);
        Assert.Equal(HttpStatusCode.OK, indexResp.StatusCode);
        var doc = Assert.Single(capturingClient.IngestedRequests);
        Assert.DoesNotContain("TOP_SECRET_HIDDEN_INPUT_9911", doc.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("TOP_SECRET_HIDDEN_OUTPUT_8822", doc.Content, StringComparison.Ordinal);
        Assert.Contains("Find two indices", doc.Content, StringComparison.Ordinal);
    }

    private sealed class TestServerCallContext : ServerCallContext
    {
        private readonly Metadata _headers = [];
        private readonly CancellationToken _ct;

        private TestServerCallContext(CancellationToken ct) => _ct = ct;
        public static TestServerCallContext Create() => new(CancellationToken.None);
        protected override string MethodCore => "Test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "localhost";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(5);
        protected override Metadata RequestHeadersCore => _headers;
        protected override CancellationToken CancellationTokenCore => _ct;
        protected override Metadata ResponseTrailersCore => _headers;
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(string.Empty, []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => null!;
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
