using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Controllers;

[ApiController]
[Authorize]
[Route("api/auth/totp")]
public sealed class TotpController : ControllerBase
{
    private const string ProtectorPurpose = "SyncDev.Gateway.TotpSecret.v1";

    private readonly CoreDbContext _db;
    private readonly TotpService _totp;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly IDataProtector _protector;
    private readonly WorkspaceContextService _workspaceContext;
    private readonly TimeProvider _timeProvider;

    public TotpController(
        CoreDbContext db,
        TotpService totp,
        IDataProtectionProvider dataProtection,
        WorkspaceContextService workspaceContext,
        TimeProvider timeProvider)
    {
        _db = db;
        _totp = totp;
        _dataProtection = dataProtection;
        _protector = dataProtection.CreateProtector(ProtectorPurpose);
        _workspaceContext = workspaceContext;
        _timeProvider = timeProvider;
    }

    public sealed record TotpCodeRequest(string Code);

    [HttpPost("enroll")]
    public async Task<IActionResult> Enroll(CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();

        var user = await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId.Value, ct);
        if (user is null) return NotFound();

        if (user.TotpEnabled)
        {
            return Conflict(new { message = "TOTP is already enabled. Disable it with a valid code before re-enrolling." });
        }

        var secret = TotpService.GenerateBase32Secret();
        var (codes, hashedJson) = TotpService.GenerateRecoveryCodes();
        user.TotpSecretProtected = _protector.Protect(secret);
        user.RecoveryCodesHashJson = hashedJson;
        user.TotpEnabled = false; // Enabled once first code is verified
        await _db.SaveChangesAsync(ct);

        await _workspaceContext.RecordAuditAsync(
            "auth.totp_enrolled",
            user.UserId.ToString(),
            null,
            null,
            HttpContext.TraceIdentifier,
            "TOTP enrollment started",
            ct);

        var otpauthUri = $"otpauth://totp/SyncDev:{Uri.EscapeDataString(user.Email)}?secret={secret}&issuer=SyncDev";
        return Ok(new { secret, otpauthUri, recoveryCodes = codes });
    }

    [HttpPost("verify")]
    [EnableRateLimiting(RoomSyncController.ActionRateLimitPolicy)]
    public async Task<IActionResult> Verify([FromBody] TotpCodeRequest request, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();

        var user = await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId.Value, ct);
        if (user is null || string.IsNullOrWhiteSpace(user.TotpSecretProtected))
        {
            return BadRequest(new { message = "TOTP is not enrolled." });
        }

        var secret = _protector.Unprotect(user.TotpSecretProtected);
        var validTotp = _totp.VerifyCode(secret, request.Code);
        var updatedHashes = string.Empty;
        var usedRecovery = !validTotp && TotpService.TryConsumeRecoveryCode(user.RecoveryCodesHashJson, request.Code, out updatedHashes);

        if (!validTotp && !usedRecovery)
        {
            await _workspaceContext.RecordAuditAsync("auth.totp_failed", user.UserId.ToString(), null, null, HttpContext.TraceIdentifier, "Invalid TOTP code", ct);
            return Unauthorized(new { message = "Invalid verification code." });
        }

        if (usedRecovery)
        {
            user.RecoveryCodesHashJson = updatedHashes;
        }

        user.TotpEnabled = true;
        await _db.SaveChangesAsync(ct);
        await _workspaceContext.RecordAuditAsync("auth.totp_verified", user.UserId.ToString(), null, null, HttpContext.TraceIdentifier, "TOTP verified", ct);

        return Ok(new { verified = true, totpEnabled = true, usedRecoveryCode = usedRecovery });
    }

    [HttpPost("disable")]
    [EnableRateLimiting(RoomSyncController.ActionRateLimitPolicy)]
    public async Task<IActionResult> Disable([FromBody] TotpCodeRequest? request, CancellationToken ct)
    {
        var userId = WorkspaceContextService.TryGetUserId(User);
        if (userId is null) return Unauthorized();

        var user = await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId.Value, ct);
        if (user is null) return NotFound();

        if (user.TotpEnabled)
        {
            if (string.IsNullOrWhiteSpace(user.TotpSecretProtected) || string.IsNullOrWhiteSpace(request?.Code))
            {
                return Unauthorized(new { message = "Valid TOTP or recovery code is required to disable 2FA." });
            }

            var secret = _protector.Unprotect(user.TotpSecretProtected);
            var validTotp = _totp.VerifyCode(secret, request.Code);
            var validRecovery = !validTotp && TotpService.TryConsumeRecoveryCode(user.RecoveryCodesHashJson, request.Code, out _);
            if (!validTotp && !validRecovery)
            {
                return Unauthorized(new { message = "Invalid verification code." });
            }
        }

        user.TotpEnabled = false;
        user.TotpSecretProtected = null;
        user.RecoveryCodesHashJson = null;
        await _db.SaveChangesAsync(ct);

        await _workspaceContext.RecordAuditAsync("auth.totp_disabled", user.UserId.ToString(), null, null, HttpContext.TraceIdentifier, "TOTP disabled", ct);
        return Ok(new { totpEnabled = false });
    }

    [AllowAnonymous]
    [HttpPost("challenge")]
    [EnableRateLimiting(RoomSyncController.ActionRateLimitPolicy)]
    public async Task<IActionResult> Challenge([FromBody] TotpCodeRequest? request, CancellationToken ct)
    {
        if (!TotpService.TryReadPendingMfaUserId(Request, _dataProtection, _timeProvider, out var userId))
        {
            return Unauthorized(new { message = "MFA challenge session is missing or expired." });
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId, ct);
        if (user is null || !user.TotpEnabled || string.IsNullOrWhiteSpace(user.TotpSecretProtected))
        {
            return Unauthorized(new { message = "MFA is not active for this account." });
        }

        var secret = _protector.Unprotect(user.TotpSecretProtected);
        var validTotp = _totp.VerifyCode(secret, request?.Code);
        var updatedHashes = string.Empty;
        var usedRecovery = !validTotp && TotpService.TryConsumeRecoveryCode(user.RecoveryCodesHashJson, request?.Code, out updatedHashes);

        if (!validTotp && !usedRecovery)
        {
            await _workspaceContext.RecordAuditAsync("auth.totp_failed", user.UserId.ToString(), null, null, HttpContext.TraceIdentifier, "Invalid TOTP challenge code", ct);
            return Unauthorized(new { message = "Invalid verification code." });
        }

        if (usedRecovery)
        {
            user.RecoveryCodesHashJson = updatedHashes;
            await _db.SaveChangesAsync(ct);
        }

        TotpService.ClearPendingMfaCookie(Response);
        var claims = new List<Claim>
        {
            new(WorkspaceContextService.SyncDevUserIdClaim, user.UserId.ToString()),
            new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.DisplayName),
            new("amr", "mfa"),
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });

        await _workspaceContext.RecordAuditAsync("auth.mfa_passed", user.UserId.ToString(), null, null, HttpContext.TraceIdentifier, "TOTP MFA challenge passed", ct);
        return Ok(new { authenticated = true, mfaPassed = true, usedRecoveryCode = usedRecovery });
    }
}
