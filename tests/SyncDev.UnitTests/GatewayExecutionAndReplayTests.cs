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
using SyncDev.Contracts.Execution.V1;
using SyncDev.Gateway;
using SyncDev.Gateway.Data;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class GatewayExecutionAndReplayTests : IClassFixture<GatewayExecutionAndReplayTests.GatewayWithMockExecutionFactory>
{
    private readonly GatewayWithMockExecutionFactory _factory;

    public GatewayExecutionAndReplayTests(GatewayWithMockExecutionFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ExecuteEndpointProxiesToExecutionGrpcAndValidatesInput()
    {
        using var client = _factory.CreateClient();

        // Unauthenticated execution requests are rejected.
        var anon = await client.PostAsJsonAsync("/api/execute", new { language = "csharp", source = "Console.WriteLine(7);" });
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        var roomId = $"exec-room-{Guid.NewGuid():N}"[..20];
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId,
            clientId = "exec-host",
            clientToken = "exec-host-tok",
            username = "Host",
            hostKey = "exec-hk",
        });

        var invalid = await client.PostAsJsonAsync("/api/execute", new
        {
            roomId,
            clientId = "exec-host",
            clientToken = "exec-host-tok",
            language = "brainfuck",
            source = "++",
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var okResp = await client.PostAsJsonAsync("/api/execute", new
        {
            roomId,
            clientId = "exec-host",
            clientToken = "exec-host-tok",
            language = "csharp",
            source = "Console.WriteLine(7);",
            stdin = string.Empty,
            timeout = 4000,
        });
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var body = await okResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("success", body.GetProperty("status").GetString());
        Assert.Equal("7\n", body.GetProperty("stdout").GetString());
    }

    [Fact]
    public async Task VerifiedEvaluationRedactsHiddenOutputsAndReplayReturnsTimeline()
    {
        using var client = _factory.CreateClient();
        var roomId = $"eval-room-{Guid.NewGuid():N}"[..20];

        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId,
            clientId = "host-1",
            clientToken = "host-tok",
            username = "Host",
            hostKey = "host-key",
            mode = "interview",
        });

        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "join",
            roomId,
            clientId = "part-1",
            clientToken = "part-tok",
            username = "Candidate",
        });

        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "test-upsert",
            roomId,
            clientId = "host-1",
            clientToken = "host-tok",
            test = new { id = "t1", label = "Visible", stdin = "1", expectedOutput = "1", hidden = false },
        });
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "test-upsert",
            roomId,
            clientId = "host-1",
            clientToken = "host-tok",
            test = new { id = "t2", label = "HiddenSecret", stdin = "99", expectedOutput = "99", hidden = true },
        });

        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "checkpoint",
            roomId,
            clientId = "part-1",
            clientToken = "part-tok",
            title = "Initial attempt",
            note = "Testing solution",
        });

        // Participant runs verified evaluation -> hidden case output/expected must be redacted
        var evalResp = await client.PostAsJsonAsync($"/api/rooms/{roomId}/evaluate", new
        {
            clientId = "part-1",
            clientToken = "part-tok",
            language = "csharp",
            source = "Console.WriteLine(Console.ReadLine());",
            revision = "rev-eval-1",
        });
        Assert.Equal(HttpStatusCode.OK, evalResp.StatusCode);
        var evalBody = await evalResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(evalBody.GetProperty("verified").GetBoolean());
        Assert.Equal(2, evalBody.GetProperty("total").GetInt32());
        Assert.Equal(2, evalBody.GetProperty("passed").GetInt32());
        Assert.Equal(1, evalBody.GetProperty("hiddenTotal").GetInt32());
        Assert.Equal(1, evalBody.GetProperty("hiddenPassed").GetInt32());
        Assert.Equal(string.Empty, evalBody.GetProperty("testsSha256").GetString());

        // Non-hosts receive ONLY visible per-test cases (never per-hidden-test pass/fail/duration).
        var resultsArray = evalBody.GetProperty("testResults").EnumerateArray().ToList();
        var visibleOnly = Assert.Single(resultsArray);
        Assert.Equal("Visible", visibleOnly.GetProperty("label").GetString());
        Assert.False(visibleOnly.GetProperty("hidden").GetBoolean());

        // Replay endpoint returns events, checkpoints, and recorded verified test-run
        var replay = await client.GetFromJsonAsync<JsonElement>(
            $"/api/rooms/{roomId}/replay?clientId=part-1&clientToken=part-tok");
        Assert.Equal(1, replay.GetProperty("checkpointCount").GetInt32());
        Assert.Equal(1, replay.GetProperty("runCount").GetInt32());
    }

    public sealed class GatewayWithMockExecutionFactory : WebApplicationFactory<GatewayEntryPoint>
    {
        private readonly string _dbName = $"gw-exec-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<CoreDbContext>>();
                services.RemoveAll<DbContextOptions<CoreDbContext>>();
                services.RemoveAll<CoreDbContext>();
                services.AddDbContext<CoreDbContext>(opts => opts.UseInMemoryDatabase(_dbName));

                services.RemoveAll<ExecutionGrpc.ExecutionGrpcClient>();
                services.AddSingleton<ExecutionGrpc.ExecutionGrpcClient>(new FakeExecutionGrpcClient());
            });
        }
    }

    private sealed class FakeExecutionGrpcClient : ExecutionGrpc.ExecutionGrpcClient
    {
        public override AsyncUnaryCall<RunCodeResponse> RunAsync(
            RunCodeRequest request,
            CallOptions options)
        {
            var response = new RunCodeResponse
            {
                Status = "success",
                Stdout = "7\n",
                Stderr = string.Empty,
                ExitCode = 0,
                DurationMs = 15,
                Provider = "piston",
            };
            return new AsyncUnaryCall<RunCodeResponse>(
                Task.FromResult(response),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => [],
                () => { });
        }

        public override AsyncUnaryCall<EvaluateCodeResponse> EvaluateAsync(
            EvaluateCodeRequest request,
            CallOptions options)
        {
            var response = new EvaluateCodeResponse
            {
                EvaluationId = "eval-123",
                CodeSha256 = new string('a', 64),
                TestsSha256 = new string('b', 64),
                Verified = true,
                PassedCount = request.TestCases.Count,
                TotalCount = request.TestCases.Count,
            };

            for (var i = 0; i < request.TestCases.Count; i++)
            {
                var tc = request.TestCases[i];
                response.Results.Add(new EvaluationCaseResult
                {
                    TestId = tc.TestId,
                    Label = tc.IsHidden ? $"Hidden test {i + 1}" : tc.Label,
                    IsHidden = tc.IsHidden,
                    Passed = true,
                    Status = "success",
                    ActualOutputRedacted = tc.IsHidden ? string.Empty : tc.ExpectedOutput,
                    StderrRedacted = string.Empty,
                    DurationMs = 10,
                });
            }

            return new AsyncUnaryCall<EvaluateCodeResponse>(
                Task.FromResult(response),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => [],
                () => { });
        }
    }
}
