using Microsoft.EntityFrameworkCore;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;

namespace SyncDev.Gateway.Services;

public sealed class RoomRetentionHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RoomRetentionHostedService> _logger;

    public RoomRetentionHostedService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<RoomRetentionHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunCleanupOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                GatewayWorkersLog.RetentionCleanupFailed(_logger, ex);
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(15), _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public async Task<(int ExpiredRooms, int StaleClients)> RunCleanupOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var now = _timeProvider.GetUtcNow();
        var staleCutoff = now.AddSeconds(-SessionLimits.PresenceTtlSeconds);

        int expiredRooms;
        int staleClients;

        if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            expiredRooms = await db.Rooms
                .Where(r => r.ExpiresAt < now)
                .ExecuteDeleteAsync(cancellationToken);

            staleClients = await db.RoomClients
                .Where(c => c.SeenAt < staleCutoff)
                .ExecuteDeleteAsync(cancellationToken);
        }
        else
        {
            var expired = await db.Rooms.Where(r => r.ExpiresAt < now).ToListAsync(cancellationToken);
            expiredRooms = expired.Count;
            if (expiredRooms > 0)
            {
                db.Rooms.RemoveRange(expired);
            }

            var stale = await db.RoomClients.Where(c => c.SeenAt < staleCutoff).ToListAsync(cancellationToken);
            staleClients = stale.Count;
            if (staleClients > 0)
            {
                db.RoomClients.RemoveRange(stale);
            }

            if (expiredRooms > 0 || staleClients > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        if (expiredRooms > 0 || staleClients > 0)
        {
            GatewayWorkersLog.RetentionCleanupCompleted(_logger, expiredRooms, staleClients);
        }

        return (expiredRooms, staleClients);
    }
}
