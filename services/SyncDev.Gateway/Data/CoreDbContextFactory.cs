using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SyncDev.Gateway.Data;

public sealed class CoreDbContextFactory : IDesignTimeDbContextFactory<CoreDbContext>
{
    public CoreDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<CoreDbContext>()
            .UseNpgsql("Host=localhost;Database=syncdev;Username=postgres;Password=postgres", npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", CoreDbContext.SchemaName))
            .UseSnakeCaseNamingConvention();

        return new CoreDbContext(optionsBuilder.Options);
    }
}
