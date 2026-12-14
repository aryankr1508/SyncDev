using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SyncDev.Execution.Services;

public sealed partial class PistonBootstrapHostedService : BackgroundService
{
    private static readonly (string Language, string Version)[] DefaultRuntimes =
    [
        ("python", "3.12.0"),
        ("node", "20.11.1"),
        ("gcc", "10.2.0"),
        ("java", "15.0.2"),
        ("dotnet", "5.0.201"),
        ("go", "1.16.2"),
        ("rust", "1.68.2"),
        ("sqlite3", "3.36.0"),
        ("php", "8.2.3"),
        ("ruby", "3.0.1"),
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptions<SandboxOptions> _options;
    private readonly IConfiguration _configuration;
    private readonly ILogger<PistonBootstrapHostedService> _logger;

    public PistonBootstrapHostedService(
        IHttpClientFactory httpClientFactory,
        IOptions<SandboxOptions> options,
        IConfiguration configuration,
        ILogger<PistonBootstrapHostedService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("Sandbox:AutoInstallRuntimes", defaultValue: false))
        {
            return;
        }

        var baseUrl = _options.Value.PistonUrl?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("piston-bootstrap");

            string? installedJson = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    installedJson = await client.GetStringAsync(new Uri($"{baseUrl}/api/v2/packages"), stoppingToken);
                    break;
                }
                catch (Exception) when (attempt < 3 && !stoppingToken.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3 * attempt), stoppingToken);
                }
            }

            if (string.IsNullOrWhiteSpace(installedJson))
            {
                return;
            }

            using var doc = JsonDocument.Parse(installedJson);
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var pkg in doc.RootElement.EnumerateArray())
                {
                    if (pkg.TryGetProperty("installed", out var inst) && inst.ValueKind == JsonValueKind.True
                        && pkg.TryGetProperty("language", out var lang) && lang.ValueKind == JsonValueKind.String)
                    {
                        installed.Add(lang.GetString()!);
                    }
                }
            }

            foreach (var (language, version) in DefaultRuntimes)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                if (installed.Contains(language))
                {
                    continue;
                }

                try
                {
                    using var resp = await client.PostAsJsonAsync(
                        $"{baseUrl}/api/v2/packages",
                        new { language, version },
                        stoppingToken);
                    LogPackageInstallAttempt(_logger, language, version, (int)resp.StatusCode);
                }
                catch (Exception ex) when (
                    ex is not OperationCanceledException ||
                    !stoppingToken.IsCancellationRequested)
                {
                    LogBootstrapSkipped(_logger, ex);
                }
            }
        }
        catch (Exception ex) when (
            ex is not OperationCanceledException ||
            !stoppingToken.IsCancellationRequested)
        {
            LogBootstrapSkipped(_logger, ex);
        }
    }

    [LoggerMessage(
        EventId = 4101,
        Level = LogLevel.Information,
        Message = "Piston runtime bootstrap {Language} {Version} returned HTTP {StatusCode}")]
    private static partial void LogPackageInstallAttempt(ILogger logger, string language, string version, int statusCode);

    [LoggerMessage(
        EventId = 4102,
        Level = LogLevel.Warning,
        Message = "Piston runtime bootstrap skipped cleanly (sandbox offline or unreachable)")]
    private static partial void LogBootstrapSkipped(ILogger logger, Exception exception);
}
