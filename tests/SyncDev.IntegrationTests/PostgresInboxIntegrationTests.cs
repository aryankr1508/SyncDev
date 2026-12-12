using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SyncDev.Contracts.Events.V1;
using SyncDev.Integrations.Consumers;
using SyncDev.Integrations.Data;
using Testcontainers.PostgreSql;
using Xunit;

namespace SyncDev.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class PostgresInboxIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("syncdev")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task TransactionalInboxRollsBackOnCrashAndDeduplicatesAfterCommit()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<IntegrationsDbContext>(options =>
            options.UseNpgsql(
                    _postgres.GetConnectionString(),
                    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", IntegrationsDbContext.SchemaName))
                .UseSnakeCaseNamingConvention());
        services.AddScoped<PostgresInboxStore>();
        services.AddSingleton<SmokeEventAudit>();

        await using var provider = services.BuildServiceProvider();

        using (var migrateScope = provider.CreateScope())
        {
            var db = migrateScope.ServiceProvider.GetRequiredService<IntegrationsDbContext>();
            await db.Database.MigrateAsync();
        }

        var envelope = new EventEnvelopeV1
        {
            MessageId = "pg-inbox-msg-1",
            RoomId = "pg-inbox-room",
            EventType = "syncdev.room.code.v1",
            SchemaVersion = 1,
            CorrelationId = "pg-inbox-corr",
        };

        // 1. Simulated crash mid-handler rolls back both audit row and inbox row.
        using (var crashScope = provider.CreateScope())
        {
            var db = crashScope.ServiceProvider.GetRequiredService<IntegrationsDbContext>();
            var inbox = crashScope.ServiceProvider.GetRequiredService<PostgresInboxStore>();
            var consumer = new RoomEventSmokeConsumer(
                crashScope.ServiceProvider.GetRequiredService<SmokeEventAudit>(),
                NullLogger<RoomEventSmokeConsumer>.Instance,
                db);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                inbox.ExecuteInTransactionAsync(envelope.MessageId, consumer.ConsumerGroup, async ct =>
                {
                    await consumer.ConsumeAsync(envelope, ct);
                    throw new InvalidOperationException("Simulated crash before commit");
                }));
        }

        using (var verifyRollbackScope = provider.CreateScope())
        {
            var db = verifyRollbackScope.ServiceProvider.GetRequiredService<IntegrationsDbContext>();
            Assert.Equal(0, await db.InboxMessages.CountAsync());
            Assert.Equal(0, await db.AuditEntries.CountAsync());
        }

        // 2. Retry succeeds and commits inbox + audit atomically; duplicate delivery is skipped.
        for (var i = 0; i < 2; i++)
        {
            using var runScope = provider.CreateScope();
            var db = runScope.ServiceProvider.GetRequiredService<IntegrationsDbContext>();
            var inbox = runScope.ServiceProvider.GetRequiredService<PostgresInboxStore>();
            var consumer = new RoomEventSmokeConsumer(
                runScope.ServiceProvider.GetRequiredService<SmokeEventAudit>(),
                NullLogger<RoomEventSmokeConsumer>.Instance,
                db);

            var executed = await inbox.ExecuteInTransactionAsync(
                envelope.MessageId,
                consumer.ConsumerGroup,
                ct => consumer.ConsumeAsync(envelope, ct));

            Assert.Equal(i == 0, executed);
        }

        using (var verifyCommitScope = provider.CreateScope())
        {
            var db = verifyCommitScope.ServiceProvider.GetRequiredService<IntegrationsDbContext>();
            Assert.Equal(1, await db.InboxMessages.CountAsync());
            Assert.Equal(1, await db.AuditEntries.CountAsync());
        }
    }
}
