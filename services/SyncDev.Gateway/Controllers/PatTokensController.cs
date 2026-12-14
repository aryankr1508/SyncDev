using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Gateway.Services;
using SyncDev.ServiceDefaults;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId}")]
public sealed class PatTokensController : ControllerBase
{
    private readonly IntelligenceGrpc.IntelligenceGrpcClient _intelligence;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly ServiceTokenService _tokens;

    public PatTokensController(
        IntelligenceGrpc.IntelligenceGrpcClient intelligence,
        WorkspaceContextService workspaceContext,
        ServiceTokenService tokens)
    {
        _intelligence = intelligence;
        _workspaceContext = workspaceContext;
        _tokens = tokens;
    }

    public sealed record CreatePatHttpRequest(string Name, List<string> Scopes, int? LifetimeDays);
    public sealed record UpsertMcpAllowlistHttpRequest(string Name, string BaseUrl, string? AuthMode, bool? Enabled);
    public sealed record InvokeRemoteMcpHttpRequest(string ServerNameOrId, string Method, string? ToolName, string? ArgumentsJson, bool? Approved);

    [HttpGet("pats")]
    public async Task<IActionResult> ListPats(string workspaceId, CancellationToken ct)
    {
        var auth = await AuthorizeWorkspaceAsync(workspaceId, requireAdmin: false, ct);
        if (auth is null) return Forbid();

        var reply = await _intelligence.ListPatsAsync(
            new WorkspaceScopeRequest { WorkspaceId = workspaceId },
            AuthMetadata(),
            cancellationToken: ct);
        return Ok(new { tokens = reply.Tokens });
    }

    [HttpPost("pats")]
    public async Task<IActionResult> CreatePat(string workspaceId, [FromBody] CreatePatHttpRequest request, CancellationToken ct)
    {
        var auth = await AuthorizeWorkspaceAsync(workspaceId, requireAdmin: false, ct);
        if (auth is null) return Forbid();

        try
        {
            var grpcReq = new CreatePatRequest
            {
                WorkspaceId = workspaceId,
                OwnerUserId = auth.Value.UserId.ToString(),
                Name = request.Name ?? string.Empty,
                LifetimeDays = request.LifetimeDays ?? 30,
            };
            if (request.Scopes is not null)
            {
                grpcReq.Scopes.AddRange(request.Scopes);
            }

            var reply = await _intelligence.CreatePatAsync(grpcReq, AuthMetadata(), cancellationToken: ct);
            await _workspaceContext.RecordAuditAsync(
                "mcp.pat_created",
                auth.Value.UserId.ToString(),
                roomId: null,
                auth.Value.WorkspaceId,
                HttpContext.TraceIdentifier,
                $"Created PAT {reply.TokenPrefix}",
                ct);
            return Ok(reply);
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return BadRequest(new { message = ex.Status.Detail });
        }
    }

    [HttpDelete("pats/{patId}")]
    public async Task<IActionResult> RevokePat(string workspaceId, string patId, CancellationToken ct)
    {
        var auth = await AuthorizeWorkspaceAsync(workspaceId, requireAdmin: false, ct);
        if (auth is null) return Forbid();

        var reply = await _intelligence.RevokePatAsync(
            new RevokePatRequest { WorkspaceId = workspaceId, PatId = patId },
            AuthMetadata(),
            cancellationToken: ct);
        return reply.Ok ? Ok(reply) : NotFound(reply);
    }

    [HttpGet("mcp-servers")]
    public async Task<IActionResult> ListMcpServers(string workspaceId, CancellationToken ct)
    {
        var auth = await AuthorizeWorkspaceAsync(workspaceId, requireAdmin: false, ct);
        if (auth is null) return Forbid();

        var reply = await _intelligence.ListMcpAllowlistAsync(
            new WorkspaceScopeRequest { WorkspaceId = workspaceId },
            AuthMetadata(),
            cancellationToken: ct);
        return Ok(new { servers = reply.Servers });
    }

    [HttpPost("mcp-servers")]
    public async Task<IActionResult> UpsertMcpServer(string workspaceId, [FromBody] UpsertMcpAllowlistHttpRequest request, CancellationToken ct)
    {
        var auth = await AuthorizeWorkspaceAsync(workspaceId, requireAdmin: true, ct);
        if (auth is null) return Forbid();

        try
        {
            var reply = await _intelligence.UpsertMcpAllowlistAsync(new UpsertMcpAllowlistRequest
            {
                WorkspaceId = workspaceId,
                Name = request.Name ?? string.Empty,
                BaseUrl = request.BaseUrl ?? string.Empty,
                AuthMode = auth.Value.UserId.ToString(),
                Enabled = request.Enabled ?? true,
            }, AuthMetadata(), cancellationToken: ct);
            return Ok(reply);
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return BadRequest(new { message = ex.Status.Detail });
        }
    }

    [HttpDelete("mcp-servers/{serverId}")]
    public async Task<IActionResult> DeleteMcpServer(string workspaceId, string serverId, CancellationToken ct)
    {
        var auth = await AuthorizeWorkspaceAsync(workspaceId, requireAdmin: true, ct);
        if (auth is null) return Forbid();

        var reply = await _intelligence.DeleteMcpAllowlistAsync(
            new DeleteMcpAllowlistRequest { WorkspaceId = workspaceId, ServerId = serverId },
            AuthMetadata(),
            cancellationToken: ct);
        return reply.Ok ? Ok(reply) : NotFound(reply);
    }

    [HttpPost("mcp/invoke")]
    public async Task<IActionResult> InvokeRemoteMcp(string workspaceId, [FromBody] InvokeRemoteMcpHttpRequest request, CancellationToken ct)
    {
        var auth = await AuthorizeWorkspaceAsync(workspaceId, requireAdmin: false, ct);
        if (auth is null) return Forbid();

        var reply = await _intelligence.InvokeRemoteMcpToolAsync(new InvokeRemoteMcpToolRequest
        {
            WorkspaceId = workspaceId,
            ServerNameOrId = request.ServerNameOrId ?? string.Empty,
            Method = request.Method ?? "tools/list",
            ToolName = request.ToolName ?? string.Empty,
            ArgumentsJson = request.ArgumentsJson ?? "{}",
            Approved = request.Approved ?? false,
        }, AuthMetadata(), cancellationToken: ct);

        return reply.Ok ? Ok(reply) : BadRequest(new { message = reply.Error });
    }

    private async Task<(Guid WorkspaceId, Guid UserId)?> AuthorizeWorkspaceAsync(
        string workspaceId,
        bool requireAdmin,
        CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null || !Guid.TryParse(workspaceId, out var wsGuid))
        {
            return null;
        }

        var access = await _workspaceContext.GetAuthorizedWorkspaceAsync(wsGuid, userId.Value, ct);
        if (access is null)
        {
            return null;
        }

        if (requireAdmin && access.Value.Membership.Role is not ("owner" or "admin"))
        {
            return null;
        }

        return (wsGuid, userId.Value);
    }

    private Metadata AuthMetadata() =>
        new() { { "authorization", $"Bearer {_tokens.IssueToken("syncdev-intelligence")}" } };
}
