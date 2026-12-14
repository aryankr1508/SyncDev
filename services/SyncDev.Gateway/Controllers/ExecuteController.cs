using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

public sealed class ExecuteHttpRequest
{
    public string? RoomId { get; set; }
    public string? ClientId { get; set; }
    public string? ClientToken { get; set; }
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
    private readonly RoomSyncService _roomSync;
    private readonly IEntitlementService? _entitlements;
    private readonly CoreDbContext? _db;

    public ExecuteController(
        ExecutionGrpc.ExecutionGrpcClient executionClient,
        RoomSyncService roomSync,
        IEntitlementService? entitlements = null,
        CoreDbContext? db = null)
    {
        _executionClient = executionClient;
        _roomSync = roomSync;
        _entitlements = entitlements;
        _db = db;
    }

    [HttpPost]
    [EnableRateLimiting(ExecuteRateLimitPolicy)]
    public async Task<IActionResult> ExecuteAsync(
        [FromBody] ExecuteHttpRequest? request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var normalizedRoomId = RoomPolicies.Normalize(request?.RoomId, SessionLimits.RoomIdMaxLength);
        if (User.Identity?.IsAuthenticated != true)
        {
            if (string.IsNullOrWhiteSpace(normalizedRoomId)
                || string.IsNullOrWhiteSpace(request?.ClientId)
                || string.IsNullOrWhiteSpace(request?.ClientToken))
            {
                return Unauthorized(new { message = "Room credentials or workspace sign-in required to execute code." });
            }

            try
            {
                var (_, client) = await _roomSync.AuthenticateRoomMemberAsync(
                    normalizedRoomId,
                    request.ClientId.Trim(),
                    request.ClientToken.Trim(),
                    cancellationToken);

                if (string.Equals(client.Role, RoomRole.Observer.ToProtocolString(), StringComparison.Ordinal))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = "Observers cannot execute code." });
                }
            }
            catch (RoomSyncException ex)
            {
                return StatusCode(ex.StatusCode, new { message = ex.Message });
            }
        }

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

        IDisposable? slotLease = null;
        Guid? workspaceId = null;
        if (_entitlements is not null && _db is not null && !string.IsNullOrWhiteSpace(normalizedRoomId))
        {
            workspaceId = await _db.Rooms.AsNoTracking()
                .Where(r => r.RoomId == normalizedRoomId)
                .Select(r => r.WorkspaceId)
                .FirstOrDefaultAsync(cancellationToken);
            if (workspaceId.HasValue)
            {
                var check = await _entitlements.CheckExecutionAllowedAsync(workspaceId.Value, cancellationToken);
                if (!check.Allowed)
                {
                    return StatusCode(StatusCodes.Status429TooManyRequests, new { message = check.Reason });
                }

                slotLease = _entitlements.TryAcquireExecutionSlot(workspaceId.Value, check.Quota);
                if (slotLease is null)
                {
                    return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Concurrent execution limit reached for workspace." });
                }
            }
        }

        try
        {
            var reply = await _executionClient.RunAsync(
                new RunCodeRequest
                {
                    RoomId = normalizedRoomId,
                    Revision = RoomPolicies.Normalize(request?.Revision, 160),
                    Language = language,
                    Source = source,
                    Stdin = stdin,
                    TimeoutMs = timeout,
                },
                cancellationToken: cancellationToken);

            if (_entitlements is not null && workspaceId.HasValue)
            {
                await _entitlements.RecordExecutionUsageAsync(workspaceId.Value, reply.DurationMs, isEvaluation: false, cancellationToken);
            }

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
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.PermissionDenied)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Status.Detail });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.ResourceExhausted)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = ex.Status.Detail });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.FailedPrecondition)
        {
            return UnprocessableEntity(new { message = ex.Status.Detail });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.DeadlineExceeded)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new { message = "Execution timed out in sandbox." });
        }
        catch (RpcException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = string.IsNullOrWhiteSpace(ex.Status.Detail)
                    ? "The isolated execution service is temporarily unavailable."
                    : $"Execution service unavailable: {ex.Status.Detail}",
            });
        }
        finally
        {
            slotLease?.Dispose();
        }
    }
}
