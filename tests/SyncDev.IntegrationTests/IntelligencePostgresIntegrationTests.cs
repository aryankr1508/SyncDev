using Microsoft.EntityFrameworkCore;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;
using Testcontainers.PostgreSql;
using Xunit;

namespace SyncDev.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class IntelligencePostgresIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("syncdev")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task IntelligenceMigrationsCreateAiSchemaAndTransactionalInboxWorks()
    {
        var options = new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseNpgsql(
                _postgres.GetConnectionString(),
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", IntelligenceDbContext.SchemaName))
            .UseSnakeCaseNamingConvention()
            .Options;

        await using var db = new IntelligenceDbContext(options);
        await db.Database.MigrateAsync();

        var inbox = new IntelligencePostgresInboxStore(db, TimeProvider.System);
        var count = 0;

        var first = await inbox.ExecuteInTransactionAsync(
            "ai-msg-1",
            "intelligence-workers",
            _ =>
            {
                count++;
                db.Budgets.Add(new AiBudgetEntity
                {
                    WorkspaceId = "ws-pg",
                    MonthlyTokenCap = 500_000,
                    RoomTokenCap = 50_000,
                    LocalModelsOnly = true,
                });
                return Task.CompletedTask;
            });

        var duplicate = await inbox.ExecuteInTransactionAsync(
            "ai-msg-1",
            "intelligence-workers",
            _ =>
            {
                count++;
                return Task.CompletedTask;
            });

        Assert.True(first);
        Assert.False(duplicate);
        Assert.Equal(1, count);
        Assert.True((await db.Budgets.SingleAsync(b => b.WorkspaceId == "ws-pg")).LocalModelsOnly);
    }
}
