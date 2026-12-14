using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly CoreDbContext _db;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly TimeProvider _timeProvider;

    public AuthController(
        CoreDbContext db,
        WorkspaceContextService workspaceContext,
        IHostEnvironment environment,
        IConfiguration configuration,
        IDataProtectionProvider dataProtection,
        TimeProvider timeProvider)
    {
        _db = db;
        _workspaceContext = workspaceContext;
        _environment = environment;
        _configuration = configuration;
        _dataProtection = dataProtection;
        _timeProvider = timeProvider;
    }

    public sealed record DevLoginRequest(string Email, string? DisplayName);

    private bool IsOidcConfigured =>
        !string.IsNullOrWhiteSpace(_configuration["Auth:Oidc:Authority"])
        && !string.IsNullOrWhiteSpace(_configuration["Auth:Oidc:ClientId"]);

    // Dev passwordless sign-in is strictly restricted to Development when OIDC is unconfigured.
    private bool IsDevAuthAllowed => _environment.IsDevelopment() && !IsOidcConfigured;

    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (User.Identity?.IsAuthenticated != true || userId is null)
        {
            var mfaRequired = TotpService.TryReadPendingMfaUserId(Request, _dataProtection, _timeProvider, out _);
            return Ok(UnauthenticatedPayload(mfaRequired));
        }

        var payload = await BuildAuthenticatedPayloadAsync(userId.Value, cancellationToken);
        return Ok(payload ?? UnauthenticatedPayload());
    }

    private object UnauthenticatedPayload(bool mfaRequired = false) => new
    {
        authenticated = false,
        mfaRequired,
        oidcConfigured = IsOidcConfigured,
        devAuthEnabled = IsDevAuthAllowed,
        user = (object?)null,
        workspaces = Array.Empty<object>(),
    };

    private async Task<object?> BuildAuthenticatedPayloadAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);

        if (user is null)
        {
            return null;
        }

        var memberships = await _db.WorkspaceMembers
            .AsNoTracking()
            .Where(m => m.UserId == user.UserId)
            .Include(m => m.Workspace)
            .OrderBy(m => m.Workspace.CreatedAt)
            .Select(m => new
            {
                workspaceId = m.WorkspaceId,
                slug = m.Workspace.Slug,
                name = m.Workspace.Name,
                plan = m.Workspace.Plan,
                role = m.Role,
                quota = PlanCatalog.GetQuota(m.Workspace.Plan),
            })
            .ToListAsync(cancellationToken);

        return new
        {
            authenticated = true,
            oidcConfigured = IsOidcConfigured,
            devAuthEnabled = IsDevAuthAllowed,
            user = new
            {
                userId = user.UserId,
                email = user.Email,
                displayName = user.DisplayName,
                provider = user.Provider,
            },
            workspaces = memberships,
        };
    }

    [HttpGet("login/oidc")]
    public IActionResult LoginOidc([FromQuery] string? returnUrl = "/")
    {
        if (!IsOidcConfigured)
        {
            return BadRequest(new { message = "OIDC identity provider is not configured." });
        }

        var target = !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/";
        return Challenge(
            new AuthenticationProperties { RedirectUri = target },
            OpenIdConnectDefaults.AuthenticationScheme);
    }

    [HttpPost("dev-login")]
    public async Task<IActionResult> DevLogin([FromBody] DevLoginRequest request, CancellationToken cancellationToken)
    {
        if (!IsDevAuthAllowed)
        {
            return NotFound();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Email) || !request.Email.Contains('@', StringComparison.Ordinal))
        {
            return BadRequest(new { message = "A valid email address is required." });
        }

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName)
            ? request.Email.Split('@')[0]
            : request.DisplayName.Trim();

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var user = await _workspaceContext.UpsertUserAndWorkspaceAsync(
            normalizedEmail,
            emailVerified: true,
            displayName,
            "dev",
            normalizedEmail,
            cancellationToken);

        if (user.TotpEnabled)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TotpService.IssuePendingMfaCookie(Response, _dataProtection, _timeProvider, user.UserId, Request.IsHttps);
            await _workspaceContext.RecordAuditAsync(
                "auth.mfa_required",
                user.UserId.ToString(),
                roomId: null,
                workspaceId: null,
                HttpContext.TraceIdentifier,
                "TOTP challenge required for dev-login",
                cancellationToken);
            return Ok(UnauthenticatedPayload(mfaRequired: true));
        }

        await _workspaceContext.RecordAuditAsync(
            "auth.dev_login",
            user.UserId.ToString(),
            roomId: null,
            workspaceId: null,
            HttpContext.TraceIdentifier,
            "Local development cookie session issued",
            cancellationToken);

        var claims = new List<Claim>
        {
            new(WorkspaceContextService.SyncDevUserIdClaim, user.UserId.ToString()),
            new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.DisplayName),
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });

        return Ok(await BuildAuthenticatedPayloadAsync(user.UserId, cancellationToken) ?? UnauthenticatedPayload());
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        TotpService.ClearPendingMfaCookie(Response);
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok(new { authenticated = false, mfaRequired = false });
    }
}
