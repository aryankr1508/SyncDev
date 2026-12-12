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

        var isRelational = _db.Database.IsRelational();
        await using var transaction = isRelational
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;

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

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
            }

            return false;
        }
    }
}
