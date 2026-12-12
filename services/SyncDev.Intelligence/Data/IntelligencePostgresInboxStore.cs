using Microsoft.EntityFrameworkCore;
using Npgsql;
using SyncDev.Intelligence.Data.Entities;
using SyncDev.Messaging;

namespace SyncDev.Intelligence.Data;

public sealed class IntelligencePostgresInboxStore : IInboxStore
{
    private readonly IntelligenceDbContext _db;
    private readonly TimeProvider _timeProvider;

    public IntelligencePostgresInboxStore(IntelligenceDbContext db, TimeProvider timeProvider)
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

        _db.InboxMessages.Add(new IntelligenceInboxMessageEntity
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
