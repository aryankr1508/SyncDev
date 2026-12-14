using Microsoft.EntityFrameworkCore;
using Npgsql;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;

namespace SyncDev.Seed;

public static class SeedGuard
{
    public static bool IsLocalConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            var host = (builder.Host ?? string.Empty).Trim().ToLowerInvariant();
            return host is "localhost" or "127.0.0.1" or "::1";
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var conn = Environment.GetEnvironmentVariable("ConnectionStrings__syncdev")
            ?? args.FirstOrDefault()
            ?? "Host=localhost;Port=5432;Database=syncdev;Username=postgres;Password=postgres";

        if (!SeedGuard.IsLocalConnectionString(conn))
        {
            Console.Error.WriteLine("REFUSED: SyncDev.Seed only runs against localhost/127.0.0.1/::1 PostgreSQL hosts.");
            return 1;
        }

        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseNpgsql(conn)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using var db = new CoreDbContext(options);
        await db.Database.MigrateAsync();

        var demoWsId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        if (!await db.Workspaces.AnyAsync(w => w.WorkspaceId == demoWsId))
        {
            db.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = demoWsId,
                Name = "SyncDev Demo Workspace",
                Slug = "syncdev-demo",
                Plan = "team",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        Console.WriteLine("Seeded local SyncDev demo workspace cleanly.");
        return 0;
    }
}
