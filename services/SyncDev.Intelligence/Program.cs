using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Security;
using SyncDev.Intelligence.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ApiKeyProtector>();
builder.Services.AddSingleton<SsrfUrlGuard>();
builder.Services.AddHttpClient("ai-provider", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(45);
    })
    .ConfigurePrimaryHttpMessageHandler(sp =>
        sp.GetRequiredService<SsrfUrlGuard>().CreateSafeSocketsHttpHandler());
builder.Services.AddScoped<IProviderAdapter, DefaultProviderAdapter>();
builder.Services.AddScoped<ModelRouterService>();
builder.Services.AddScoped<PatTokenService>();
builder.Services.AddScoped<IAiRunWorkflow, CopilotAgentWorkflow>();
builder.Services.AddScoped<IAiRunWorkflow, FixVerifyWorkflow>();
builder.Services.AddScoped<IAiRunWorkflow, EvidencePanelWorkflow>();
builder.Services.AddScoped<IAiRunWorkflow, InterviewerCopilotWorkflow>();
builder.Services.AddScoped<IAiRunWorkflow, ReplayChaptersWorkflow>();
builder.Services.AddScoped<IAiRunWorkflow, TutorWorkflow>();
builder.Services.AddScoped<IAiRunWorkflow, IncidentWriterWorkflow>();
builder.Services.AddHostedService<AiRunWorker>();

builder.Services.AddDbContext<IntelligenceDbContext>((sp, options) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var syncdevConn = config.GetConnectionString("syncdev");
    if (string.IsNullOrWhiteSpace(syncdevConn))
    {
        throw new InvalidOperationException("ConnectionStrings:syncdev must be configured.");
    }

    options.UseNpgsql(
            syncdevConn,
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", IntelligenceDbContext.SchemaName))
        .UseSnakeCaseNamingConvention();
});

builder.Services.AddDataProtection()
    .SetApplicationName("SyncDev.Intelligence")
    .PersistKeysToDbContext<IntelligenceDbContext>();

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("syncdev")))
{
    builder.EnrichNpgsqlDbContext<IntelligenceDbContext>();
}

builder.Services.AddScoped<IInboxStore, IntelligencePostgresInboxStore>();
builder.Services.AddGrpc();

builder.WebHost.ConfigureKestrel(options =>
{
    options.ConfigureEndpointDefaults(listen => listen.Protocols = HttpProtocols.Http1AndHttp2);
});

var app = builder.Build();

using (var validationScope = app.Services.CreateScope())
{
    _ = validationScope.ServiceProvider.GetRequiredService<DbContextOptions<IntelligenceDbContext>>();
}

var migrateOnly = args.Contains("--migrate-only", StringComparer.OrdinalIgnoreCase);
if (migrateOnly || app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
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
app.UseServiceJwtProtection("syncdev-intelligence");
app.MapGrpcService<IntelligenceGrpcService>();
app.MapGet("/mcp", () => Results.Ok(new
{
    service = "SyncDev.Intelligence",
    mcp = "phase5-ready",
    status = "ready",
}));
app.MapSyncDevDefaultEndpoints();

app.Run();

namespace SyncDev.Intelligence
{
    public sealed class IntelligenceEntryPoint;
}
