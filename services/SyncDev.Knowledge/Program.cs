using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using SyncDev.Knowledge.Consumers;
using SyncDev.Knowledge.Data;
using SyncDev.Knowledge.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IKnowledgeEmbeddingService, OllamaKnowledgeEmbeddingService>();
builder.Services.AddHttpClient("azure-ai-search", client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddScoped<HybridSearchService>();
builder.Services.AddScoped<AzureAiSearchService>();
builder.Services.AddScoped<IKnowledgeSearch>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var provider = cfg["Knowledge:SearchProvider"];
    var localOnly = cfg.GetValue<bool>("AI:LocalModelsOnly");
    return !localOnly && string.Equals(provider, "AzureAiSearch", StringComparison.OrdinalIgnoreCase)
        ? sp.GetRequiredService<AzureAiSearchService>()
        : sp.GetRequiredService<HybridSearchService>();
});

builder.Services.AddDbContext<KnowledgeDbContext>((sp, options) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var syncdevConn = config.GetConnectionString("syncdev");
    if (string.IsNullOrWhiteSpace(syncdevConn))
    {
        throw new InvalidOperationException("ConnectionStrings:syncdev must be configured.");
    }

    options.UseNpgsql(
            syncdevConn,
            npgsql =>
            {
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", KnowledgeDbContext.SchemaName);
                npgsql.UseVector();
            })
        .UseSnakeCaseNamingConvention();
});

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("syncdev")))
{
    builder.EnrichNpgsqlDbContext<KnowledgeDbContext>();
}

builder.Services.AddScoped<IInboxStore, KnowledgePostgresInboxStore>();
builder.Services.AddScoped<IIntegrationEventConsumer, RoomEventIngestionConsumer>();
builder.Services.AddGrpc();

builder.WebHost.ConfigureKestrel(options =>
{
    options.ConfigureEndpointDefaults(listen => listen.Protocols = HttpProtocols.Http1AndHttp2);
});

var app = builder.Build();

using (var validationScope = app.Services.CreateScope())
{
    _ = validationScope.ServiceProvider.GetRequiredService<DbContextOptions<KnowledgeDbContext>>();
}

var migrateOnly = args.Contains("--migrate-only", StringComparer.OrdinalIgnoreCase);
if (migrateOnly || app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
    if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
    {
        await db.Database.MigrateAsync();
    }

    if (migrateOnly)
    {
        return;
    }
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseServiceJwtProtection("syncdev-knowledge");
app.MapGrpcService<KnowledgeGrpcService>();
app.MapSyncDevDefaultEndpoints();

app.Run();

namespace SyncDev.Knowledge
{
    public sealed class KnowledgeEntryPoint;
}
