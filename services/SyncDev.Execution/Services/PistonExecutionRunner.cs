using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SyncDev.Domain.Primitives;

namespace SyncDev.Execution.Services;

public sealed partial class PistonExecutionRunner : IExecutionRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, PistonLanguageSpec> LanguageSpecs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["python"] = new("python", "*", "main.py"),
        ["javascript"] = new("javascript", "*", "main.js"),
        ["csharp"] = new("csharp.net", "*", "Program.cs"),
        ["c"] = new("c", "*", "main.c"),
        ["cpp"] = new("c++", "*", "main.cpp"),
        ["java"] = new("java", "*", "Main.java"),
        ["go"] = new("go", "*", "main.go"),
        ["rust"] = new("rust", "*", "main.rs"),
        ["php"] = new("php", "*", "main.php"),
        ["ruby"] = new("ruby", "*", "main.rb"),
        ["kotlin"] = new("kotlin", "*", "Main.kt"),
        ["sql"] = new("python", "*", "sql-runner.py"),
    };

    private const string SqlRunnerPythonScript = """
        import sqlite3
        import sys
        from pathlib import Path

        def split_statements(source):
            statement = ""
            for character in source:
                statement += character
                if character == ";" and sqlite3.complete_statement(statement):
                    if statement.strip():
                        yield statement.strip()
                    statement = ""
            if statement.strip():
                yield statement.strip()

        def display(value):
            if value is None:
                return "NULL"
            if isinstance(value, bytes):
                return value.hex()
            return str(value).replace("\r", "\\r").replace("\n", "\\n")

        def main():
            source = Path("main.sql").read_text(encoding="utf-8")
            connection = sqlite3.connect(":memory:")
            connection.execute("PRAGMA foreign_keys = ON")
            produced_output = False
            try:
                for statement in split_statements(source):
                    cursor = connection.execute(statement)
                    if cursor.description:
                        columns = [column[0] for column in cursor.description]
                        rows = cursor.fetchall()
                        if produced_output:
                            print()
                        print(" | ".join(columns))
                        print("-+-".join("-" * max(1, len(column)) for column in columns))
                        for row in rows:
                            print(" | ".join(display(value) for value in row))
                        produced_output = True
                connection.commit()
                if not produced_output:
                    print("SQL executed successfully.")
            finally:
                connection.close()

        try:
            main()
        except sqlite3.Error as error:
            print(f"SQL error: {error}", file=sys.stderr)
            raise SystemExit(1)
        """;

    private readonly HttpClient _httpClient;
    private readonly IOptions<SandboxOptions> _options;
    private readonly ILogger<PistonExecutionRunner> _logger;

    public PistonExecutionRunner(
        HttpClient httpClient,
        IOptions<SandboxOptions> options,
        ILogger<PistonExecutionRunner>? logger = null)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger ?? NullLogger<PistonExecutionRunner>.Instance;
    }

    private static readonly Action<ILogger, int, string, Exception?> LogPistonRejected =
        LoggerMessage.Define<int, string>(
            LogLevel.Warning,
            new EventId(1, nameof(LogPistonRejected)),
            "Piston returned {StatusCode} for language {Language} (runtime missing or request rejected)");

    private static readonly Action<ILogger, string, Exception?> LogPistonFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(2, nameof(LogPistonFailed)),
            "Piston sandbox call failed for language {Language}");

    public bool IsSupported(string language) =>
        !string.IsNullOrWhiteSpace(language) && LanguageSpecs.ContainsKey(language.Trim());

    public async Task<ExecutionRunOutput> ExecuteAsync(ExecutionRunInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        var language = input.Language.Trim().ToLowerInvariant();
        if (!LanguageSpecs.TryGetValue(language, out var spec))
        {
            return new ExecutionRunOutput(
                "error",
                string.Empty,
                $"Execution is not supported for '{input.Language}'.",
                1,
                0,
                "piston");
        }

        var timeoutMs = Math.Clamp(
            input.TimeoutMs > 0 ? input.TimeoutMs : _options.Value.DefaultTimeoutMs,
            SessionLimits.ExecutionMinTimeoutMs,
            _options.Value.MaxTimeoutMs);

        var files = BuildFiles(language, spec, input.Source);
        var payload = new PistonExecuteRequest(
            spec.PistonLanguage,
            spec.Version,
            files,
            input.Stdin,
            _options.Value.CompileTimeoutMs,
            timeoutMs,
            _options.Value.MemoryLimitBytes,
            _options.Value.MemoryLimitBytes);

        var startedAt = Stopwatch.GetTimestamp();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs + _options.Value.CompileTimeoutMs + 3000));

        try
        {
            var baseUri = new Uri(_options.Value.PistonUrl.TrimEnd('/') + "/");
            var endpoint = new Uri(baseUri, "api/v2/execute");
            using var response = await _httpClient.PostAsJsonAsync(endpoint, payload, JsonOptions, timeoutCts.Token);

            var durationMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            if (!response.IsSuccessStatusCode)
            {
                LogPistonRejected(_logger, (int)response.StatusCode, language, null);
                var detail = await TryReadErrorMessageAsync(response, timeoutCts.Token);
                var message = string.IsNullOrWhiteSpace(detail)
                    ? $"Isolated sandbox returned {(int)response.StatusCode}."
                    : $"Isolated sandbox returned {(int)response.StatusCode}: {detail}";
                return new ExecutionRunOutput(
                    "error",
                    string.Empty,
                    message,
                    1,
                    durationMs,
                    "piston");
            }

            var result = await response.Content.ReadFromJsonAsync<PistonExecuteResponse>(JsonOptions, timeoutCts.Token);
            if (result is null)
            {
                return new ExecutionRunOutput("error", string.Empty, "Empty response from execution sandbox.", 1, durationMs, "piston");
            }

            if (result.Compile is { Code: not 0 })
            {
                return new ExecutionRunOutput(
                    "error",
                    TruncateOutput(result.Compile.Stdout),
                    TruncateOutput(result.Compile.Stderr),
                    result.Compile.Code ?? 1,
                    durationMs,
                    "piston");
            }

            var run = result.Run ?? new PistonStageResult(string.Empty, string.Empty, 1, null, string.Empty);
            var timedOut = string.Equals(run.Signal, "SIGKILL", StringComparison.OrdinalIgnoreCase)
                || run.Code is 124 or 137;
            var exitCode = timedOut ? 124 : (run.Code ?? 1);
            var status = exitCode == 0 ? "success" : (timedOut ? "timeout" : "error");
            var stderr = TruncateOutput(run.Stderr);
            if (timedOut && string.IsNullOrWhiteSpace(stderr))
            {
                stderr = $"Execution timed out after {timeoutMs}ms.";
            }

            return new ExecutionRunOutput(
                status,
                TruncateOutput(run.Stdout),
                stderr,
                exitCode,
                durationMs,
                "piston");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ExecutionRunOutput(
                "timeout",
                string.Empty,
                $"Execution timed out after {timeoutMs}ms.",
                124,
                (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                "piston");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            LogPistonFailed(_logger, language, ex);
            return new ExecutionRunOutput(
                "error",
                string.Empty,
                "The isolated execution service is temporarily unavailable.",
                1,
                (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                "piston");
        }
    }

    private static IReadOnlyList<PistonFile> BuildFiles(string language, PistonLanguageSpec spec, string source)
    {
        if (language == "sql")
        {
            return
            [
                new PistonFile("sql-runner.py", SqlRunnerPythonScript),
                new PistonFile("main.sql", source),
            ];
        }

        var fileName = language == "java" ? ResolveJavaFileName(source) : spec.DefaultFileName;
        return [new PistonFile(fileName, source)];
    }

    public static string ResolveJavaFileName(string source)
    {
        var match = PublicJavaClassRegex().Match(source);
        if (!match.Success)
        {
            match = AnyJavaClassRegex().Match(source);
        }

        var className = match.Success ? match.Groups[1].Value : "Main";
        return $"{className}.java";
    }

    private static string TruncateOutput(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= SessionLimits.ExecutionOutputMaxLength
            ? value
            : value[..SessionLimits.ExecutionOutputMaxLength];
    }

    private static async Task<string?> TryReadErrorMessageAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var raw = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("message", out var msg)
                && msg.ValueKind == JsonValueKind.String)
            {
                var text = msg.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Length <= 200 ? text : text[..200];
                }
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Ignore malformed or unreadable error bodies from the sandbox.
        }

        return null;
    }

    [GeneratedRegex(@"\bpublic\s+(?:(?:abstract|final|sealed|strictfp)\s+)*class\s+([A-Za-z_$][\w$]*)", RegexOptions.CultureInvariant)]
    private static partial Regex PublicJavaClassRegex();

    [GeneratedRegex(@"\bclass\s+([A-Za-z_$][\w$]*)", RegexOptions.CultureInvariant)]
    private static partial Regex AnyJavaClassRegex();

    private sealed record PistonLanguageSpec(string PistonLanguage, string Version, string DefaultFileName);
    private sealed record PistonFile(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("content")] string Content);

    private sealed record PistonExecuteRequest(
        [property: JsonPropertyName("language")] string Language,
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("files")] IReadOnlyList<PistonFile> Files,
        [property: JsonPropertyName("stdin")] string Stdin,
        [property: JsonPropertyName("compile_timeout")] int CompileTimeout,
        [property: JsonPropertyName("run_timeout")] int RunTimeout,
        [property: JsonPropertyName("compile_memory_limit")] long CompileMemoryLimit,
        [property: JsonPropertyName("run_memory_limit")] long RunMemoryLimit);

    private sealed record PistonStageResult(
        [property: JsonPropertyName("stdout")] string? Stdout,
        [property: JsonPropertyName("stderr")] string? Stderr,
        [property: JsonPropertyName("code")] int? Code,
        [property: JsonPropertyName("signal")] string? Signal,
        [property: JsonPropertyName("output")] string? Output);

    private sealed record PistonExecuteResponse(
        [property: JsonPropertyName("compile")] PistonStageResult? Compile,
        [property: JsonPropertyName("run")] PistonStageResult? Run);
}
