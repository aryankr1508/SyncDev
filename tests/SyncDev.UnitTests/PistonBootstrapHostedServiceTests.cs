using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SyncDev.Execution.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class PistonBootstrapHostedServiceTests
{
    [Fact]
    public async Task PackageQueryTimeoutIsLoggedAfterFinalRetry()
    {
        var handler = new StubHttpHandler(_ => throw new TaskCanceledException("Piston timed out."));
        using var client = new HttpClient(handler);
        var logger = new RecordingLogger<PistonBootstrapHostedService>();
        using var service = CreateService(client, logger);

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;

        Assert.Equal(3, handler.RequestCount);
        Assert.Contains(logger.Entries, entry =>
            entry.EventId.Id == 4102 && entry.Exception is TaskCanceledException);
    }

    [Fact]
    public async Task PackageInstallTimeoutIsLoggedAndDoesNotAbortOtherRuntimes()
    {
        var postCount = 0;
        var handler = new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[]"),
                });
            }

            postCount++;
            throw new TaskCanceledException("Piston package installation timed out.");
        });
        using var client = new HttpClient(handler);
        var logger = new RecordingLogger<PistonBootstrapHostedService>();
        using var service = CreateService(client, logger);

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;

        Assert.Equal(10, postCount);
        Assert.Equal(10, logger.Entries.Count(entry =>
            entry.EventId.Id == 4102 && entry.Exception is TaskCanceledException));
    }

    private static PistonBootstrapHostedService CreateService(
        HttpClient client,
        ILogger<PistonBootstrapHostedService> logger)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Sandbox:AutoInstallRuntimes"] = "true",
            })
            .Build();

        return new PistonBootstrapHostedService(
            new StubHttpClientFactory(client),
            Options.Create(new SandboxOptions { PistonUrl = "http://piston.test" }),
            configuration,
            logger);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public StubHttpClientFactory(HttpClient client)
        {
            _client = client;
        }

        public HttpClient CreateClient(string name) => _client;
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;
        private int _requestCount;

        public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public int RequestCount => _requestCount;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            return _handler(request);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new LogEntry(eventId, exception));
        }
    }

    private sealed record LogEntry(EventId EventId, Exception? Exception);
}
