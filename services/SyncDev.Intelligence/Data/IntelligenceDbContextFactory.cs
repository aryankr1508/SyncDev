using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SyncDev.Intelligence.Data;

public sealed class IntelligenceDbContextFactory : IDesignTimeDbContextFactory<IntelligenceDbContext>
{
    public IntelligenceDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<IntelligenceDbContext>()
            .UseNpgsql("Host=localhost;Database=syncdev;Username=postgres;Password=postgres", npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", IntelligenceDbContext.SchemaName))
            .UseSnakeCaseNamingConvention();

        return new IntelligenceDbContext(optionsBuilder.Options);
    }
}
