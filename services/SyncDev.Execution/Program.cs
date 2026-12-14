using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using SyncDev.Execution.Data;
using SyncDev.Execution.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<SandboxOptions>(builder.Configuration.GetSection(SandboxOptions.SectionName));

builder.Services.AddDbContext<ExecutionDbContext>((sp, options) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var syncdevConn = config.GetConnectionString("syncdev");
    if (string.IsNullOrWhiteSpace(syncdevConn))
    {
        throw new InvalidOperationException("ConnectionStrings:syncdev must be configured.");
    }

    options.UseNpgsql(
            syncdevConn,
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", ExecutionDbContext.SchemaName))
        .UseSnakeCaseNamingConvention();
});

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("syncdev")))
{
    builder.EnrichNpgsqlDbContext<ExecutionDbContext>();
}

builder.Services.AddScoped<IInboxStore, ExecutionPostgresInboxStore>();
builder.Services.AddHttpClient("piston-bootstrap", client =>
{
    client.Timeout = TimeSpan.FromMinutes(3);
}).AddStandardResilienceHandler(options =>
{
    options.AttemptTimeout.Timeout = TimeSpan.FromMinutes(2);
    options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(5);
    options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(5);
});
builder.Services.AddHttpClient<IExecutionRunner, PistonExecutionRunner>();
builder.Services.AddHostedService<ExecutionOutboxRelayHostedService>();
builder.Services.AddHostedService<PistonBootstrapHostedService>();
builder.Services.AddGrpc();

builder.WebHost.ConfigureKestrel(options =>
{
    // Allow HTTP/2 gRPC even on cleartext local/Aspire endpoints unless overridden.
    options.ConfigureEndpointDefaults(listen => listen.Protocols = HttpProtocols.Http1AndHttp2);
});

var app = builder.Build();

using (var validationScope = app.Services.CreateScope())
{
    _ = validationScope.ServiceProvider.GetRequiredService<DbContextOptions<ExecutionDbContext>>();
}

var migrateOnly = args.Contains("--migrate-only", StringComparer.OrdinalIgnoreCase);

if (migrateOnly || app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<ExecutionDbContext>();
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
app.UseServiceJwtProtection("syncdev-execution");
app.MapGrpcService<ExecutionGrpcService>();
app.MapSyncDevDefaultEndpoints();

app.Run();

namespace SyncDev.Execution
{
    public sealed class ExecutionEntryPoint;
}
