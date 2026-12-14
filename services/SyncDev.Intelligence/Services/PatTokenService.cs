using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;

namespace SyncDev.Intelligence.Services;

public sealed record PatCreated(Guid PatId, string Token, string TokenPrefix, DateTimeOffset ExpiresAt);

public sealed record PatValidation(bool IsValid, string? Failure, PatTokenEntity? Token);

/// <summary>
/// Issues and validates MCP personal access tokens. Tokens are 256-bit random values shown once;
/// only their SHA-256 hash is stored and comparisons are constant-time.
/// </summary>
public sealed class PatTokenService
{
    public const string TokenPrefixText = "sdpat_";
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(90);
    public static readonly IReadOnlyList<string> AllowedScopes =
    [
        "rooms:read", "rooms:run", "rooms:propose", "rooms:checkpoint", "knowledge:search",
    ];

    private readonly IntelligenceDbContext _db;
    private readonly TimeProvider _time;

    public PatTokenService(IntelligenceDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    public async Task<PatCreated> CreateAsync(
        string workspaceId,
        string ownerUserId,
        string name,
        IReadOnlyCollection<string> scopes,
        TimeSpan lifetime,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(workspaceId) || string.IsNullOrWhiteSpace(ownerUserId))
        {
            throw new ArgumentException("Workspace and owner are required.");
        }

        var cleanName = (name ?? string.Empty).Trim();
        if (cleanName.Length is < 1 or > 80)
        {
            throw new ArgumentException("Token name must be 1-80 characters.");
        }

        var cleanScopes = scopes.Select(s => s.Trim().ToLowerInvariant()).Distinct().ToList();
        if (cleanScopes.Count == 0 || cleanScopes.Any(s => !AllowedScopes.Contains(s)))
        {
            throw new ArgumentException("Scopes are missing or not allowed.");
        }

        if (lifetime <= TimeSpan.Zero || lifetime > MaxLifetime)
        {
            throw new ArgumentException("Lifetime must be between 1 second and 90 days.");
        }

        var token = TokenPrefixText + Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = _time.GetUtcNow();
        var entity = new PatTokenEntity
        {
            PatId = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            OwnerUserId = ownerUserId,
            Name = cleanName,
            TokenSha256 = SecretHasher.Hash(token),
            TokenPrefix = token[..(TokenPrefixText.Length + 4)],
            ScopesJson = JsonSerializer.Serialize(cleanScopes),
            ExpiresAt = now + lifetime,
            CreatedAt = now,
        };
        _db.PatTokens.Add(entity);
        await _db.SaveChangesAsync(ct);
        return new PatCreated(entity.PatId, token, entity.TokenPrefix, entity.ExpiresAt);
    }

    public async Task<PatValidation> ValidateAsync(string? token, string requiredScope, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128 || !token.StartsWith(TokenPrefixText, StringComparison.Ordinal))
        {
            return new PatValidation(false, "invalid", null);
        }

        var hash = SecretHasher.Hash(token);
        var entity = await _db.PatTokens.FirstOrDefaultAsync(t => t.TokenSha256 == hash, ct);
        if (entity is null || !SecretHasher.FixedTimeEquals(token, entity.TokenSha256))
        {
            return new PatValidation(false, "invalid", null);
        }

        var now = _time.GetUtcNow();
        if (entity.RevokedAt is not null)
        {
            return new PatValidation(false, "revoked", null);
        }

        if (entity.ExpiresAt <= now)
        {
            return new PatValidation(false, "expired", null);
        }

        var scopes = JsonSerializer.Deserialize<List<string>>(entity.ScopesJson) ?? [];
        if (!scopes.Contains(requiredScope, StringComparer.Ordinal))
        {
            return new PatValidation(false, "scope", null);
        }

        entity.LastUsedAt = now;
        await _db.SaveChangesAsync(ct);
        return new PatValidation(true, null, entity);
    }

    public async Task<bool> RevokeAsync(Guid patId, string workspaceId, CancellationToken ct)
    {
        var entity = await _db.PatTokens.FirstOrDefaultAsync(t => t.PatId == patId && t.WorkspaceId == workspaceId, ct);
        if (entity is null || entity.RevokedAt is not null)
        {
            return false;
        }

        entity.RevokedAt = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct);
        return true;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
