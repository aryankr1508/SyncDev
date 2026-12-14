using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class PatTokenServiceTests
{
    private sealed class MutableTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan span) => _now += span;
    }

    private static (PatTokenService Service, IntelligenceDbContext Db, MutableTime Time) Create()
    {
        var options = new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseInMemoryDatabase($"pat-{Guid.NewGuid():N}")
            .Options;
        var db = new IntelligenceDbContext(options);
        var time = new MutableTime();
        return (new PatTokenService(db, time), db, time);
    }

    [Fact]
    public async Task CreateStoresOnlyHashAndReturnsPrefixedToken()
    {
        var (service, db, _) = Create();
        var created = await service.CreateAsync("ws-1", "user-1", "CI", ["rooms:read"], TimeSpan.FromDays(7), CancellationToken.None);

        Assert.StartsWith(PatTokenService.TokenPrefixText, created.Token, StringComparison.Ordinal);
        var stored = await db.PatTokens.SingleAsync();
        Assert.NotEqual(created.Token, stored.TokenSha256);
        Assert.Equal(64, stored.TokenSha256.Length);
        Assert.DoesNotContain(created.Token, JsonSerializer.Serialize(stored), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidateAcceptsGoodTokenAndUpdatesLastUsed()
    {
        var (service, db, _) = Create();
        var created = await service.CreateAsync("ws-1", "user-1", "CI", ["rooms:read", "rooms:run"], TimeSpan.FromDays(7), CancellationToken.None);

        var ok = await service.ValidateAsync(created.Token, "rooms:run", CancellationToken.None);
        Assert.True(ok.IsValid);
        Assert.NotNull((await db.PatTokens.SingleAsync()).LastUsedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("sdpat_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task ValidateRejectsMalformedOrUnknownTokens(string? token)
    {
        var (service, _, _) = Create();
        var result = await service.ValidateAsync(token, "rooms:read", CancellationToken.None);
        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateRejectsTamperedExpiredRevokedAndWrongScopeTokens()
    {
        var (service, _, time) = Create();
        var created = await service.CreateAsync("ws-1", "user-1", "CI", ["rooms:read"], TimeSpan.FromHours(1), CancellationToken.None);

        var tampered = created.Token[..^1] + (created.Token[^1] == 'A' ? 'B' : 'A');
        Assert.False((await service.ValidateAsync(tampered, "rooms:read", CancellationToken.None)).IsValid);

        var wrongScope = await service.ValidateAsync(created.Token, "rooms:run", CancellationToken.None);
        Assert.False(wrongScope.IsValid);
        Assert.Equal("scope", wrongScope.Failure);

        time.Advance(TimeSpan.FromHours(2));
        var expired = await service.ValidateAsync(created.Token, "rooms:read", CancellationToken.None);
        Assert.Equal("expired", expired.Failure);

        var second = await service.CreateAsync("ws-1", "user-1", "CI2", ["rooms:read"], TimeSpan.FromHours(1), CancellationToken.None);
        Assert.True(await service.RevokeAsync(second.PatId, "ws-1", CancellationToken.None));
        var revoked = await service.ValidateAsync(second.Token, "rooms:read", CancellationToken.None);
        Assert.Equal("revoked", revoked.Failure);
    }

    [Fact]
    public async Task RevokeIsScopedToWorkspace()
    {
        var (service, _, _) = Create();
        var created = await service.CreateAsync("ws-1", "user-1", "CI", ["rooms:read"], TimeSpan.FromDays(1), CancellationToken.None);
        Assert.False(await service.RevokeAsync(created.PatId, "ws-other", CancellationToken.None));
        Assert.True((await service.ValidateAsync(created.Token, "rooms:read", CancellationToken.None)).IsValid);
    }

    [Theory]
    [InlineData("", new[] { "rooms:read" }, 3600)]
    [InlineData("ok", new string[0], 3600)]
    [InlineData("ok", new[] { "admin:all" }, 3600)]
    [InlineData("ok", new[] { "rooms:read" }, 0)]
    [InlineData("ok", new[] { "rooms:read" }, 99999999)]
    public async Task CreateRejectsInvalidInput(string name, string[] scopes, int lifetimeSeconds)
    {
        var (service, _, _) = Create();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateAsync("ws-1", "user-1", name, scopes, TimeSpan.FromSeconds(lifetimeSeconds), CancellationToken.None));
    }
}
