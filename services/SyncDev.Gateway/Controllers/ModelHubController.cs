using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/ai")]
public sealed class ModelHubController : ControllerBase
{
    private readonly WorkspaceContextService _workspaceContext;
    private readonly IntelligenceGrpc.IntelligenceGrpcClient _intelligence;

    public ModelHubController(
        WorkspaceContextService workspaceContext,
        IntelligenceGrpc.IntelligenceGrpcClient intelligence)
    {
        _workspaceContext = workspaceContext;
        _intelligence = intelligence;
    }

    public sealed record SaveProviderDto(
        string ProviderType,
        string? DisplayName,
        string? BaseUrl,
        string? ApiKey,
        bool Enabled = true,
        string? Scope = "workspace");

    public sealed record TestProviderDto(
        string ProviderType,
        string? BaseUrl,
        string? ApiKey,
        string? ProviderConnectionId);

    public sealed record SaveRouteDto(
        string TaskRoute,
        string ProviderConnectionId,
        string ModelId,
        int FallbackOrder);

    public sealed record SaveBudgetDto(
        long MonthlyTokenCap,
        long RoomTokenCap,
        bool EnforceHardStop,
        bool LocalModelsOnly);

    [HttpGet]
    public async Task<IActionResult> GetConfig(Guid workspaceId, CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        if (await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken) is null)
        {
            return Forbid();
        }

        try
        {
            var reply = await _intelligence.ListModelHubAsync(
                new WorkspaceScopeRequest
                {
                    WorkspaceId = workspaceId.ToString(),
                    OwnerUserId = userId.Value.ToString(),
                },
                cancellationToken: cancellationToken);

            return Ok(new
            {
                providers = reply.Providers.Select(p => new
                {
                    providerConnectionId = p.ProviderConnectionId,
                    providerType = p.ProviderType,
                    displayName = p.DisplayName,
                    baseUrl = p.BaseUrl,
                    maskedKey = p.MaskedKey,
                    isLocal = p.IsLocal,
                    enabled = p.Enabled,
                    scope = p.Scope,
                }),
                routes = reply.Routes.Select(r => new
                {
                    taskRoute = r.TaskRoute,
                    providerConnectionId = r.ProviderConnectionId,
                    modelId = r.ModelId,
                    fallbackOrder = r.FallbackOrder,
                }),
                budget = reply.Budget is null
                    ? null
                    : new
                    {
                        monthlyTokenCap = reply.Budget.MonthlyTokenCap,
                        roomTokenCap = reply.Budget.RoomTokenCap,
                        monthlyTokensUsed = reply.Budget.MonthlyTokensUsed,
                        enforceHardStop = reply.Budget.EnforceHardStop,
                        localModelsOnly = reply.Budget.LocalModelsOnly,
                    },
            });
        }
        catch (RpcException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Intelligence service unavailable." });
        }
    }

    [HttpPost("providers")]
    public async Task<IActionResult> SaveProvider(
        Guid workspaceId,
        [FromBody] SaveProviderDto request,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !PlanCatalog.CanManageWorkspace(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        try
        {
            var saved = await _intelligence.SaveProviderAsync(
                new SaveProviderRequest
                {
                    WorkspaceId = workspaceId.ToString(),
                    OwnerUserId = userId.Value.ToString(),
                    ProviderType = request.ProviderType,
                    DisplayName = request.DisplayName ?? string.Empty,
                    BaseUrl = request.BaseUrl ?? string.Empty,
                    ApiKey = request.ApiKey ?? string.Empty,
                    Enabled = request.Enabled,
                    Scope = request.Scope ?? "workspace",
                },
                cancellationToken: cancellationToken);

            return Ok(new
            {
                providerConnectionId = saved.ProviderConnectionId,
                providerType = saved.ProviderType,
                displayName = saved.DisplayName,
                baseUrl = saved.BaseUrl,
                maskedKey = saved.MaskedKey,
                isLocal = saved.IsLocal,
                enabled = saved.Enabled,
                scope = saved.Scope,
            });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return BadRequest(new { message = ex.Status.Detail });
        }
    }

    [HttpDelete("providers/{providerId}")]
    public async Task<IActionResult> DeleteProvider(
        Guid workspaceId,
        string providerId,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !PlanCatalog.CanManageWorkspace(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        var ack = await _intelligence.DeleteProviderAsync(
            new DeleteProviderRequest
            {
                WorkspaceId = workspaceId.ToString(),
                ProviderConnectionId = providerId,
            },
            cancellationToken: cancellationToken);

        return ack.Ok ? NoContent() : NotFound(new { message = ack.Message });
    }

    [HttpPost("providers/test")]
    public async Task<IActionResult> TestProvider(
        Guid workspaceId,
        [FromBody] TestProviderDto request,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !PlanCatalog.CanManageWorkspace(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        var res = await _intelligence.TestProviderAsync(
            new TestProviderRequest
            {
                WorkspaceId = workspaceId.ToString(),
                ProviderType = request.ProviderType,
                BaseUrl = request.BaseUrl ?? string.Empty,
                ApiKey = request.ApiKey ?? string.Empty,
                ProviderConnectionId = request.ProviderConnectionId ?? string.Empty,
            },
            cancellationToken: cancellationToken);

        return Ok(new { ok = res.Ok, message = res.Message, models = res.Models });
    }

    [HttpPut("routes")]
    public async Task<IActionResult> SaveRoute(
        Guid workspaceId,
        [FromBody] SaveRouteDto request,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !PlanCatalog.CanManageWorkspace(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        var ack = await _intelligence.SaveModelRouteAsync(
            new SaveModelRouteRequest
            {
                WorkspaceId = workspaceId.ToString(),
                TaskRoute = request.TaskRoute,
                ProviderConnectionId = request.ProviderConnectionId,
                ModelId = request.ModelId,
                FallbackOrder = request.FallbackOrder,
            },
            cancellationToken: cancellationToken);

        return ack.Ok ? Ok(new { ok = true }) : BadRequest(new { message = ack.Message });
    }

    [HttpPut("budget")]
    public async Task<IActionResult> SaveBudget(
        Guid workspaceId,
        [FromBody] SaveBudgetDto request,
        CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null)
        {
            return Unauthorized();
        }

        var auth = await _workspaceContext.GetAuthorizedWorkspaceAsync(workspaceId, userId.Value, cancellationToken);
        if (auth is null || !PlanCatalog.CanManageWorkspace(auth.Value.Membership.Role))
        {
            return Forbid();
        }

        var ack = await _intelligence.SaveBudgetAsync(
            new SaveBudgetRequest
            {
                WorkspaceId = workspaceId.ToString(),
                MonthlyTokenCap = request.MonthlyTokenCap,
                RoomTokenCap = request.RoomTokenCap,
                EnforceHardStop = request.EnforceHardStop,
                LocalModelsOnly = request.LocalModelsOnly,
            },
            cancellationToken: cancellationToken);

        return Ok(new { ok = ack.Ok });
    }
}
