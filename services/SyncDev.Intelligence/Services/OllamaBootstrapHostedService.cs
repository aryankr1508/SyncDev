using OllamaSharp;

namespace SyncDev.Intelligence.Services;

/// <summary>
/// A fresh Ollama container has no models, so the built-in local fallback route can never answer. When
/// <c>AI:OllamaAutoPullModels</c> lists models, this service pulls the missing ones in the background after startup.
/// It never blocks or fails startup; problems are logged and the cloud/Model Hub routes keep working.
/// </summary>
public sealed partial class OllamaBootstrapHostedService : BackgroundService
{
    public const string HttpClientName = "ollama-bootstrap";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OllamaBootstrapHostedService> _logger;

    public OllamaBootstrapHostedService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<OllamaBootstrapHostedService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wanted = (_configuration.GetSection("AI:OllamaAutoPullModels").Get<string[]>() ?? [])
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (wanted.Length == 0
            || !Uri.TryCreate(_configuration["AI:OllamaUrl"], UriKind.Absolute, out var baseUri))
        {
            return;
        }

        try
        {
            var http = _httpClientFactory.CreateClient(HttpClientName);
            http.BaseAddress = baseUri;
            var ollama = new OllamaApiClient(http);

            var installed = await ListInstalledWithRetryAsync(ollama, stoppingToken);
            if (installed is null)
            {
                return;
            }

            foreach (var model in wanted.Where(m => !installed.Contains(m)))
            {
                await PullAsync(ollama, model, stoppingToken);
            }
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            LogBootstrapSkipped(_logger, ex);
        }
    }

    private async Task<HashSet<string>?> ListInstalledWithRetryAsync(OllamaApiClient ollama, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var models = await ollama.ListLocalModelsAsync(ct);
                return new HashSet<string>(models.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // The container is "started" before the Ollama server accepts connections, so retry for a while.
                if (attempt >= 6)
                {
                    LogBootstrapSkipped(_logger, ex);
                    return null;
                }

                await Task.Delay(TimeSpan.FromSeconds(attempt * 3), ct);
            }
        }
    }

    private async Task PullAsync(OllamaApiClient ollama, string model, CancellationToken ct)
    {
        LogPullStarted(_logger, model);
        try
        {
            string? lastStatus = null;
            await foreach (var progress in ollama.PullModelAsync(model, ct))
            {
                lastStatus = progress?.Status ?? lastStatus;
            }

            LogPullFinished(_logger, model, lastStatus ?? "unknown");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // One failed model must not prevent pulling the others.
            LogPullFailed(_logger, ex, model);
        }
    }

    [LoggerMessage(EventId = 5110, Level = LogLevel.Information, Message = "Pulling Ollama model {Model} in the background (first run can take several minutes).")]
    private static partial void LogPullStarted(ILogger logger, string model);

    [LoggerMessage(EventId = 5111, Level = LogLevel.Information, Message = "Ollama model {Model} pull finished with status {Status}.")]
    private static partial void LogPullFinished(ILogger logger, string model, string status);

    [LoggerMessage(EventId = 5112, Level = LogLevel.Warning, Message = "Could not pull Ollama model {Model}; the local fallback route will fail until it is available.")]
    private static partial void LogPullFailed(ILogger logger, Exception exception, string model);

    [LoggerMessage(EventId = 5113, Level = LogLevel.Warning, Message = "Ollama model bootstrap skipped (Ollama unreachable or misconfigured).")]
    private static partial void LogBootstrapSkipped(ILogger logger, Exception exception);
}
