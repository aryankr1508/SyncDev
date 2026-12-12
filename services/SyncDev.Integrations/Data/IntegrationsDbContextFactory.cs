using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SyncDev.Integrations.Data;

public sealed class IntegrationsDbContextFactory : IDesignTimeDbContextFactory<IntegrationsDbContext>
{
    public IntegrationsDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<IntegrationsDbContext>()
            .UseNpgsql("Host=localhost;Database=syncdev;Username=postgres;Password=postgres", npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", IntegrationsDbContext.SchemaName))
            .UseSnakeCaseNamingConvention();

        return new IntegrationsDbContext(optionsBuilder.Options);
    }
}
