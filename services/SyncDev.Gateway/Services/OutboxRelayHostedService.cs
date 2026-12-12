using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Events.V1;
using SyncDev.Gateway.Data;
using SyncDev.Messaging;

namespace SyncDev.Gateway.Services;

internal static partial class GatewayWorkersLog
{
    [LoggerMessage(
        EventId = 2101,
        Level = LogLevel.Warning,
        Message = "Outbox relay failed for message {MessageId} (attempt {Attempts})")]
    public static partial void OutboxRelayFailed(ILogger logger, Exception exception, string messageId, int attempts);

    [LoggerMessage(
        EventId = 2102,
        Level = LogLevel.Information,
        Message = "Retention cleanup removed {ExpiredRooms} expired rooms and {StaleClients} stale clients")]
    public static partial void RetentionCleanupCompleted(ILogger logger, int expiredRooms, int staleClients);

    [LoggerMessage(
        EventId = 2103,
        Level = LogLevel.Warning,
        Message = "Retention cleanup iteration failed")]
    public static partial void RetentionCleanupFailed(ILogger logger, Exception exception);
}

public sealed class OutboxRelayHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMessageBus _messageBus;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OutboxRelayHostedService> _logger;

    public OutboxRelayHostedService(
        IServiceScopeFactory scopeFactory,
        IMessageBus messageBus,
        TimeProvider timeProvider,
        ILogger<OutboxRelayHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _messageBus = messageBus;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var dispatched = await RelayBatchAsync(stoppingToken);
            var delay = dispatched > 0 ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(1);
            try
            {
                await Task.Delay(delay, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public async Task<int> RelayBatchAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        var isNpgsql = db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        if (!isNpgsql)
        {
            return await RelayBatchCoreAsync(db, useLock: false, cancellationToken);
        }

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var count = await RelayBatchCoreAsync(db, useLock: true, cancellationToken);
            if (count > 0)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return count;
        });
    }

    private async Task<int> RelayBatchCoreAsync(CoreDbContext db, bool useLock, CancellationToken cancellationToken)
    {
        var pending = useLock
            ? await db.OutboxMessages
                .FromSqlRaw(
                    """
                    SELECT * FROM core.outbox_messages
                    WHERE processed_at_utc IS NULL AND attempts < 10
                    ORDER BY created_at_utc
                    LIMIT 50
                    FOR UPDATE SKIP LOCKED
                    """)
                .ToListAsync(cancellationToken)
            : await db.OutboxMessages
                .Where(m => m.ProcessedAtUtc == null && m.Attempts < 10)
                .OrderBy(m => m.CreatedAtUtc)
                .Take(50)
                .ToListAsync(cancellationToken);

        if (pending.Count == 0)
        {
            return 0;
        }

        foreach (var record in pending)
        {
            try
            {
                var envelope = EventEnvelopeV1.Parser.ParseFrom(record.Payload);
                await _messageBus.PublishAsync(record.Topic, envelope, cancellationToken);
                record.ProcessedAtUtc = _timeProvider.GetUtcNow();
                record.LastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                record.Attempts += 1;
                record.LastError = ex.Message.Length <= 2000 ? ex.Message : ex.Message[..2000];
                GatewayWorkersLog.OutboxRelayFailed(_logger, ex, record.MessageId, record.Attempts);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return pending.Count;
    }
}
