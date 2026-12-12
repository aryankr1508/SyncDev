using Microsoft.EntityFrameworkCore;
using Npgsql;
using SyncDev.Contracts.Events.V1;
using SyncDev.Execution.Data;
using SyncDev.Messaging;

namespace SyncDev.Execution.Services;

internal static partial class ExecutionLog
{
    [LoggerMessage(
        EventId = 4001,
        Level = LogLevel.Warning,
        Message = "Execution outbox relay failed for {MessageId} (attempt {Attempts})")]
    public static partial void OutboxRelayFailed(ILogger logger, Exception exception, string messageId, int attempts);

    [LoggerMessage(
        EventId = 4002,
        Level = LogLevel.Information,
        Message = "Executed {Language} run {RunId} for room {RoomId} with status {Status} ({DurationMs}ms)")]
    public static partial void RunCompleted(ILogger logger, string language, string runId, string roomId, string status, long durationMs);

    [LoggerMessage(
        EventId = 4003,
        Level = LogLevel.Information,
        Message = "Evaluated {Language} suite {EvaluationId} for room {RoomId}: {Passed}/{Total} passed")]
    public static partial void EvaluationCompleted(ILogger logger, string language, string evaluationId, string roomId, int passed, int total);
}

public sealed class ExecutionPostgresInboxStore : IInboxStore
{
    private readonly ExecutionDbContext _db;
    private readonly TimeProvider _timeProvider;

    public ExecutionPostgresInboxStore(ExecutionDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<bool> ExecuteInTransactionAsync(
        string messageId,
        string consumerGroup,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (!_db.Database.IsRelational())
        {
            return await ExecuteCoreAsync(messageId, consumerGroup, action, cancellationToken);
        }

        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var executed = await ExecuteCoreAsync(messageId, consumerGroup, action, cancellationToken);
                if (executed)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return executed;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        });
    }

    private async Task<bool> ExecuteCoreAsync(
        string messageId,
        string consumerGroup,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken)
    {
        var alreadyProcessed = await _db.InboxMessages
            .AsNoTracking()
            .AnyAsync(x => x.MessageId == messageId && x.ConsumerGroup == consumerGroup, cancellationToken);

        if (alreadyProcessed)
        {
            return false;
        }

        _db.InboxMessages.Add(new ExecutionInboxMessageEntity
        {
            MessageId = messageId,
            ConsumerGroup = consumerGroup,
            ProcessedAtUtc = _timeProvider.GetUtcNow(),
        });

        await action(cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

public sealed class ExecutionOutboxRelayHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMessageBus _messageBus;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ExecutionOutboxRelayHostedService> _logger;

    public ExecutionOutboxRelayHostedService(
        IServiceScopeFactory scopeFactory,
        IMessageBus messageBus,
        TimeProvider timeProvider,
        ILogger<ExecutionOutboxRelayHostedService> logger)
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
            var count = await RelayBatchAsync(stoppingToken);
            var delay = count > 0 ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(1);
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
        var db = scope.ServiceProvider.GetRequiredService<ExecutionDbContext>();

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

    private async Task<int> RelayBatchCoreAsync(ExecutionDbContext db, bool useLock, CancellationToken cancellationToken)
    {
        var pending = useLock
            ? await db.OutboxMessages
                .FromSqlRaw(
                    """
                    SELECT * FROM execution.outbox_messages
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
                ExecutionLog.OutboxRelayFailed(_logger, ex, record.MessageId, record.Attempts);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return pending.Count;
    }
}
