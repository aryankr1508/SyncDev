using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Domain.Primitives;

namespace SyncDev.Gateway.Controllers;

public sealed class ExecuteHttpRequest
{
    public string? RoomId { get; set; }
    public string? Revision { get; set; }
    public string? Language { get; set; }
    public string? Source { get; set; }
    public string? Stdin { get; set; }
    public int? Timeout { get; set; }
}

[ApiController]
[Route("api/execute")]
public sealed class ExecuteController : ControllerBase
{
    public const string ExecuteRateLimitPolicy = "execute-run";

    private static readonly HashSet<string> SupportedLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "java", "c", "cpp", "csharp", "go", "rust", "php", "ruby", "kotlin", "sql", "javascript",
    };

    private readonly ExecutionGrpc.ExecutionGrpcClient _executionClient;

    public ExecuteController(ExecutionGrpc.ExecutionGrpcClient executionClient)
    {
        _executionClient = executionClient;
    }

    [HttpPost]
    [EnableRateLimiting(ExecuteRateLimitPolicy)]
    public async Task<IActionResult> ExecuteAsync(
        [FromBody] ExecuteHttpRequest? request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var language = (request?.Language ?? string.Empty).Trim().ToLowerInvariant();
        var source = request?.Source;
        var stdin = request?.Stdin ?? string.Empty;
        var timeout = request?.Timeout ?? SessionLimits.ExecutionDefaultTimeoutMs;

        if (!SupportedLanguages.Contains(language)
            || source is null
            || source.Length > SessionLimits.ExecutionSourceMaxLength
            || stdin.Length > SessionLimits.TestStdinMaxLength
            || timeout < SessionLimits.ExecutionMinTimeoutMs
            || timeout > SessionLimits.ExecutionMaxTimeoutMs)
        {
            return BadRequest(new { message = "Invalid execution request." });
        }

        try
        {
            var reply = await _executionClient.RunAsync(
                new RunCodeRequest
                {
                    RoomId = RoomPolicies.Normalize(request?.RoomId, SessionLimits.RoomIdMaxLength),
                    Revision = RoomPolicies.Normalize(request?.Revision, 160),
                    Language = language,
                    Source = source,
                    Stdin = stdin,
                    TimeoutMs = timeout,
                },
                cancellationToken: cancellationToken);

            return Ok(new
            {
                stdout = reply.Stdout,
                stderr = reply.Stderr,
                exitCode = reply.ExitCode,
                duration = reply.DurationMs,
                status = reply.Status,
                provider = reply.Provider,
            });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return BadRequest(new { message = ex.Status.Detail });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.DeadlineExceeded)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "Execution provider timed out." });
        }
        catch (RpcException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "The isolated execution service is temporarily unavailable.",
            });
        }
    }
}
