using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Intelligence.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class OllamaBootstrapHostedServiceTests
{
    private const string TagsWithSmallModel =
        """{"models":[{"name":"qwen2.5-coder:1.5b","model":"qwen2.5-coder:1.5b","modified_at":"2026-12-01T00:00:00Z","size":1,"digest":"abc"}]}""";

    private static OllamaBootstrapHostedService CreateService(
        RecordingHandler handler,
        params string[] modelsToPull)
    {
        var settings = new Dictionary<string, string?> { ["AI:OllamaUrl"] = "http://ollama.test:11434" };
        for (var i = 0; i < modelsToPull.Length; i++)
        {
            settings[$"AI:OllamaAutoPullModels:{i}"] = modelsToPull[i];
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new OllamaBootstrapHostedService(
            new StubFactory(handler),
            configuration,
            NullLogger<OllamaBootstrapHostedService>.Instance);
    }

    private static async Task Run(OllamaBootstrapHostedService service)
    {
        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;
    }

    [Fact]
    public async Task PullsOnlyModelsThatAreMissing()
    {
        var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? Json(TagsWithSmallModel)
            : Json("{\"status\":\"pulling manifest\"}\n{\"status\":\"success\"}\n"));
        using var service = CreateService(handler, "qwen2.5-coder:1.5b", "qwen2.5-coder:7b");

        await Run(service);

        var pulls = handler.Bodies.Where(b => b.Method == HttpMethod.Post).ToList();
        Assert.Single(pulls);
        Assert.Contains("qwen2.5-coder:7b", pulls[0].Body);
    }

    [Fact]
    public async Task OneFailedPullDoesNotStopTheOthers()
    {
        var handler = new RecordingHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Json("""{"models":[]}""");
            }

            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return body.Contains("broken-model", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : Json("{\"status\":\"success\"}\n");
        });
        using var service = CreateService(handler, "broken-model", "qwen2.5-coder:1.5b");

        await Run(service);

        var pulls = handler.Bodies.Where(b => b.Method == HttpMethod.Post).ToList();
        Assert.Equal(2, pulls.Count);
        Assert.Contains(pulls, p => p.Body.Contains("qwen2.5-coder:1.5b", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DoesNothingWhenNoModelsConfigured()
    {
        var handler = new RecordingHandler(_ => Json("{}"));
        using var service = CreateService(handler);

        await Run(service);

        Assert.Empty(handler.Bodies);
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json"),
    };

    private sealed class StubFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubFactory(HttpMessageHandler handler)
        {
            _handler = handler;
        }

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public List<(HttpMethod Method, string Body)> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add((request.Method, body));
            return _respond(request);
        }
    }
}
