using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SyncDev.Gateway.Data;

namespace SyncDev.Gateway.Controllers;

[AllowAnonymous]
[Route("public")]
public sealed class PublicController : Controller
{
    private readonly CoreDbContext _db;
    private readonly IConfiguration _config;
    private readonly TimeProvider _time;

    public PublicController(CoreDbContext db, IConfiguration config, TimeProvider time)
    {
        _db = db;
        _config = config;
        _time = time;
    }

    public sealed record PublicStatusViewModel(
        string Status,
        bool ReadOnlyMaintenance,
        bool DatabaseConnected,
        DateTimeOffset TimestampUtc);

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var dbOk = await _db.Database.CanConnectAsync(ct);
        var maintenance = _config.GetValue<bool>("Maintenance:ReadOnly");
        var status = dbOk ? (maintenance ? "Maintenance (Read-Only)" : "Operational") : "Degraded";
        return View(new PublicStatusViewModel(status, maintenance, dbOk, _time.GetUtcNow()));
    }
}
