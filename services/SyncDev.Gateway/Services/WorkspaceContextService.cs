using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;

namespace SyncDev.Gateway.Services;

public sealed partial class WorkspaceContextService
{
    public const string SyncDevUserIdClaim = "syncdev:uid";

    private readonly CoreDbContext _db;
    private readonly ITenantAccessor _tenantAccessor;
    private readonly TimeProvider _timeProvider;

    public WorkspaceContextService(
        CoreDbContext db,
        ITenantAccessor tenantAccessor,
        TimeProvider timeProvider)
    {
        _db = db;
        _tenantAccessor = tenantAccessor;
        _timeProvider = timeProvider;
    }

    public static Guid? TryGetUserId(ClaimsPrincipal? principal)
    {
        var raw = principal?.FindFirstValue(SyncDevUserIdClaim)
            ?? principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    public async Task<UserEntity> UpsertUserAndWorkspaceAsync(
        string email,
        string displayName,
        string provider,
        string providerSubject,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var normalizedName = string.IsNullOrWhiteSpace(displayName)
            ? normalizedEmail.Split('@')[0]
            : displayName.Trim();
        if (normalizedName.Length > 64)
        {
            normalizedName = normalizedName[..64];
        }

        var now = _timeProvider.GetUtcNow();
        var user = await _db.Users
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, cancellationToken);

        if (user is null)
        {
            user = new UserEntity
            {
                UserId = Guid.NewGuid(),
                Email = normalizedEmail,
                DisplayName = normalizedName,
                Provider = provider,
                ProviderSubject = providerSubject,
                CreatedAt = now,
            };
            _db.Users.Add(user);
            await _db.SaveChangesAsync(cancellationToken);
        }
        else if (!string.Equals(user.DisplayName, normalizedName, StringComparison.Ordinal))
        {
            user.DisplayName = normalizedName;
            await _db.SaveChangesAsync(cancellationToken);
        }

        var hasMembership = await _db.WorkspaceMembers
            .AnyAsync(m => m.UserId == user.UserId, cancellationToken);

        if (!hasMembership)
        {
            await CreateWorkspaceAsync(user.UserId, $"{normalizedName}'s Workspace", "free", cancellationToken);
        }

        return user;
    }

    public async Task<WorkspaceEntity> CreateWorkspaceAsync(
        Guid ownerUserId,
        string name,
        string plan,
        CancellationToken cancellationToken)
    {
        var trimmedName = string.IsNullOrWhiteSpace(name) ? "Workspace" : name.Trim();
        if (trimmedName.Length > 120)
        {
            trimmedName = trimmedName[..120];
        }

        var baseSlug = Slugify(trimmedName);
        var slug = baseSlug;
        var suffix = 1;
        while (await _db.Workspaces.AnyAsync(w => w.Slug == slug, cancellationToken))
        {
            suffix++;
            slug = $"{baseSlug}-{suffix}";
        }

        var workspace = new WorkspaceEntity
        {
            WorkspaceId = Guid.NewGuid(),
            Name = trimmedName,
            Slug = slug,
            Plan = PlanCatalog.ToWireValue(PlanCatalog.ParsePlan(plan)),
            OwnerUserId = ownerUserId,
            CreatedAt = _timeProvider.GetUtcNow(),
        };

        var member = new WorkspaceMemberEntity
        {
            WorkspaceId = workspace.WorkspaceId,
            UserId = ownerUserId,
            Role = "owner",
            JoinedAt = _timeProvider.GetUtcNow(),
        };

        _db.Workspaces.Add(workspace);
        _db.WorkspaceMembers.Add(member);
        await _db.SaveChangesAsync(cancellationToken);
        return workspace;
    }

    public async Task<(WorkspaceMemberEntity Membership, WorkspaceEntity Workspace)?> GetAuthorizedWorkspaceAsync(
        Guid workspaceId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var membership = await _db.WorkspaceMembers
            .Include(m => m.Workspace)
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId, cancellationToken);

        if (membership is null)
        {
            return null;
        }

        // Enforce EF Core global query filters for workspace-scoped entities (Problems, ProblemFiles, ProblemTests).
        _tenantAccessor.CurrentWorkspaceId = membership.WorkspaceId;
        return (membership, membership.Workspace);
    }

    public async Task<bool> IsRoomHostAsync(
        RoomEntity room,
        string? hostKey,
        Guid? userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(room);

        if (!string.IsNullOrWhiteSpace(hostKey) && SecretHasher.FixedTimeEquals(hostKey, room.HostKeyHash))
        {
            return true;
        }

        if (userId is null)
        {
            return false;
        }

        if (room.CreatedByUserId == userId)
        {
            return true;
        }

        if (room.WorkspaceId is { } workspaceId)
        {
            var membership = await _db.WorkspaceMembers
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId, cancellationToken);
            if (membership is not null && PlanCatalog.CanAuthorProblems(membership.Role))
            {
                return true;
            }
        }

        return false;
    }

    public static string Slugify(string value)
    {
        var clean = SlugInvalidCharsRegex().Replace(value.Trim().ToLowerInvariant(), "-").Trim('-');
        return string.IsNullOrWhiteSpace(clean)
            ? "workspace"
            : clean.Length > 64 ? clean[..64] : clean;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugInvalidCharsRegex();
}
