namespace SyncDev.Execution.Services;

public sealed record ExecutionRunInput(
    string Language,
    string Source,
    string Stdin,
    int TimeoutMs);

public sealed record ExecutionRunOutput(
    string Status,
    string Stdout,
    string Stderr,
    int ExitCode,
    long DurationMs,
    string Provider);

public interface IExecutionRunner
{
    bool IsSupported(string language);
    Task<ExecutionRunOutput> ExecuteAsync(ExecutionRunInput input, CancellationToken cancellationToken);
}

public sealed class SandboxOptions
{
    public const string SectionName = "Sandbox";

    public string PistonUrl { get; set; } = "http://localhost:2000";
    public int DefaultTimeoutMs { get; set; } = 4_000;
    public int MaxTimeoutMs { get; set; } = 10_000;
    public int CompileTimeoutMs { get; set; } = 10_000;
    public long MemoryLimitBytes { get; set; } = 256L * 1024 * 1024;
}
