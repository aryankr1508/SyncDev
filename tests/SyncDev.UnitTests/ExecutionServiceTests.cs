using System.Net;
using System.Net.Http.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SyncDev.Contracts.Events.V1;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Execution;
using SyncDev.Execution.Data;
using SyncDev.Execution.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class ExecutionServiceTests
{
    [Fact]
    public async Task PistonRunnerSupportsCSharpJavaScriptJavaExtractionAndTimeouts()
    {
        string? capturedPayload = null;
        var handler = new StubHttpHandler(async req =>
        {
            capturedPayload = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    compile = new { stdout = "", stderr = "", code = 0 },
                    run = new { stdout = "Hello C#\n", stderr = "", code = 0 },
                }),
            };
        });

        using var httpClient = new HttpClient(handler);
        var runner = new PistonExecutionRunner(httpClient, Options.Create(new SandboxOptions()));

        Assert.True(runner.IsSupported("csharp"));
        Assert.True(runner.IsSupported("javascript"));
        Assert.True(runner.IsSupported("sql"));
        Assert.Equal("Solution.java", PistonExecutionRunner.ResolveJavaFileName("public class Solution { }"));

        var result = await runner.ExecuteAsync(
            new ExecutionRunInput("csharp", "Console.WriteLine(\"Hello C#\");", string.Empty, 4000),
            CancellationToken.None);

        Assert.Equal("success", result.Status);
        Assert.Equal("Hello C#\n", result.Stdout);
        Assert.Contains("csharp.net", capturedPayload, StringComparison.Ordinal);

        // Timeout via SIGKILL
        var timeoutHandler = new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                run = new { stdout = "", stderr = "", code = (int?)null, signal = "SIGKILL" },
            }),
        }));
        using var timeoutClient = new HttpClient(timeoutHandler);
        var timeoutRunner = new PistonExecutionRunner(timeoutClient, Options.Create(new SandboxOptions()));
        var timedOut = await timeoutRunner.ExecuteAsync(
            new ExecutionRunInput("python", "while True: pass", string.Empty, 500),
            CancellationToken.None);

        Assert.Equal("timeout", timedOut.Status);
        Assert.Equal(124, timedOut.ExitCode);
    }

    [Fact]
    public async Task GrpcRunAndEvaluatePersistLogsComputeSha256RedactHiddenTestsAndEmitOutbox()
    {
        await using var factory = new ExecutionGrpcFactory();
        using var channel = GrpcChannel.ForAddress(
            factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });
        var client = new ExecutionGrpc.ExecutionGrpcClient(channel);
        var tokenSvc = factory.Services.GetRequiredService<ServiceTokenService>();
        var authHeaders = new Metadata
        {
            { "authorization", $"Bearer {tokenSvc.IssueToken("syncdev-execution")}" },
        };

        var runReply = await client.RunAsync(new RunCodeRequest
        {
            RoomId = "exec-room-1",
            Revision = "rev-1",
            Language = "csharp",
            Source = "Console.WriteLine(42);",
            Stdin = string.Empty,
            TimeoutMs = 4000,
        }, authHeaders);
        Assert.Equal("success", runReply.Status);
        Assert.Equal("42\n", runReply.Stdout);

        var evalRequest = new EvaluateCodeRequest
        {
            RoomId = "exec-room-1",
            Revision = "rev-1",
            Language = "csharp",
            Source = "Console.WriteLine(Console.ReadLine());",
            TimeoutMs = 4000,
        };
        evalRequest.TestCases.Add(new EvaluationTestCase
        {
            TestId = "vis-1",
            Label = "Visible case",
            Stdin = "42",
            ExpectedOutput = "42",
            IsHidden = false,
        });
        evalRequest.TestCases.Add(new EvaluationTestCase
        {
            TestId = "hid-1",
            Label = "Secret edge case",
            Stdin = "99",
            ExpectedOutput = "99",
            IsHidden = true,
        });

        var evalReply = await client.EvaluateAsync(evalRequest, authHeaders);
        Assert.True(evalReply.Verified);
        Assert.Equal(2, evalReply.TotalCount);
        Assert.Equal(2, evalReply.PassedCount);
        Assert.Equal(64, evalReply.CodeSha256.Length);
        Assert.Equal(64, evalReply.TestsSha256.Length);

        var hiddenResult = evalReply.Results[1];
        Assert.Equal("Hidden test 2", hiddenResult.Label);
        Assert.Equal(string.Empty, hiddenResult.ActualOutputRedacted);
        Assert.Equal(string.Empty, hiddenResult.StderrRedacted);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExecutionDbContext>();
        Assert.Equal(1, await db.RunLogs.CountAsync());
        Assert.Equal(1, await db.Evaluations.CountAsync());
        Assert.Equal(2, await db.OutboxMessages.CountAsync());

        // Outbox relay publishes ExecutionCompletedV1
        var relay = scope.ServiceProvider.GetRequiredService<ExecutionOutboxRelayHostedService>();
        await relay.RelayBatchAsync(CancellationToken.None);
        var audit = scope.ServiceProvider.GetRequiredService<CapturedExecutionEvents>();
        Assert.Contains(audit.Events, e => e.ExecutionCompleted?.Verified == true && e.ExecutionCompleted.PassedCount == 2);
    }

    private sealed class ExecutionGrpcFactory : WebApplicationFactory<ExecutionEntryPoint>
    {
        private readonly string _dbName = $"exec-unit-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<ExecutionDbContext>>();
                services.RemoveAll<DbContextOptions<ExecutionDbContext>>();
                services.RemoveAll<ExecutionDbContext>();
                services.AddDbContext<ExecutionDbContext>(opts => opts.UseInMemoryDatabase(_dbName));

                services.RemoveAll<IExecutionRunner>();
                services.AddSingleton<IExecutionRunner, EchoFakeExecutionRunner>();
                services.AddSingleton<CapturedExecutionEvents>();
                services.AddScoped<IIntegrationEventConsumer, ExecutionEventCaptureConsumer>();
                services.AddSingleton<ExecutionOutboxRelayHostedService>();
            });
        }
    }

    private sealed class EchoFakeExecutionRunner : IExecutionRunner
    {
        public bool IsSupported(string language) => true;

        public Task<ExecutionRunOutput> ExecuteAsync(ExecutionRunInput input, CancellationToken cancellationToken)
        {
            var output = string.IsNullOrEmpty(input.Stdin) ? "42\n" : $"{input.Stdin}\n";
            return Task.FromResult(new ExecutionRunOutput("success", output, string.Empty, 0, 12, "fake-sandbox"));
        }
    }

    private sealed class CapturedExecutionEvents
    {
        public List<EventEnvelopeV1> Events { get; } = [];
    }

    private sealed class ExecutionEventCaptureConsumer : IIntegrationEventConsumer
    {
        private readonly CapturedExecutionEvents _capture;

        public ExecutionEventCaptureConsumer(CapturedExecutionEvents capture)
        {
            _capture = capture;
        }

        public string Topic => TopicNames.ExecutionResultsV1;
        public string ConsumerGroup => "test-execution-capture";

        public Task ConsumeAsync(EventEnvelopeV1 envelope, CancellationToken cancellationToken)
        {
            _capture.Events.Add(envelope);
            return Task.CompletedTask;
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request);
    }
}
