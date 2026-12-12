using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SyncDev.Execution.Data;

public sealed class ExecutionDbContextFactory : IDesignTimeDbContextFactory<ExecutionDbContext>
{
    public ExecutionDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<ExecutionDbContext>()
            .UseNpgsql("Host=localhost;Database=syncdev;Username=postgres;Password=postgres", npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", ExecutionDbContext.SchemaName))
            .UseSnakeCaseNamingConvention();

        return new ExecutionDbContext(optionsBuilder.Options);
    }
}
