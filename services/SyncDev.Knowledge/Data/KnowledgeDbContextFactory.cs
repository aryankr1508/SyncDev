using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SyncDev.Knowledge.Data;

public sealed class KnowledgeDbContextFactory : IDesignTimeDbContextFactory<KnowledgeDbContext>
{
    public KnowledgeDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<KnowledgeDbContext>()
            .UseNpgsql("Host=localhost;Database=syncdev;Username=postgres;Password=postgres", npgsql =>
            {
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", KnowledgeDbContext.SchemaName);
                npgsql.UseVector();
            })
            .UseSnakeCaseNamingConvention();

        return new KnowledgeDbContext(optionsBuilder.Options);
    }
}
