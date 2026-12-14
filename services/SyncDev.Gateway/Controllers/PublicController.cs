using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using SyncDev.Gateway.Data;

namespace SyncDev.Gateway.Controllers;

[AllowAnonymous]
[Route("public")]
public sealed class PublicController : Controller
{
    public const string PublicStatusRateLimitPolicy = "public-status";
    private const string DbProbeCacheKey = "public-status:db-ok";

    private readonly CoreDbContext _db;
    private readonly IConfiguration _config;
    private readonly TimeProvider _time;
    private readonly IMemoryCache _cache;

    public PublicController(
        CoreDbContext db,
        IConfiguration config,
        TimeProvider time,
        IMemoryCache cache)
    {
        _db = db;
        _config = config;
        _time = time;
        _cache = cache;
    }

    public sealed record PublicStatusViewModel(
        string Status,
        bool ReadOnlyMaintenance,
        bool DatabaseConnected,
        DateTimeOffset TimestampUtc);

    [HttpGet("status")]
    [EnableRateLimiting(PublicStatusRateLimitPolicy)]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (!_cache.TryGetValue(DbProbeCacheKey, out bool dbOk))
        {
            dbOk = await _db.Database.CanConnectAsync(ct);
            _cache.Set(DbProbeCacheKey, dbOk, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(15),
                Size = 1,
            });
        }

        var maintenance = _config.GetValue<bool>("Maintenance:ReadOnly");
        var status = dbOk ? (maintenance ? "Maintenance (Read-Only)" : "Operational") : "Degraded";
        return View(new PublicStatusViewModel(status, maintenance, dbOk, _time.GetUtcNow()));
    }
}
