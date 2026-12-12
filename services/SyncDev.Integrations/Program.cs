using Microsoft.EntityFrameworkCore;
using SyncDev.Integrations.Consumers;
using SyncDev.Integrations.Data;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSingleton(TimeProvider.System);

if (builder.Configuration.GetConnectionString("syncdev") is { Length: > 0 } syncdevConn)
{
    builder.Services.AddDbContext<IntegrationsDbContext>(options =>
        options.UseNpgsql(
                syncdevConn,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", IntegrationsDbContext.SchemaName))
            .UseSnakeCaseNamingConvention());
    builder.EnrichNpgsqlDbContext<IntegrationsDbContext>();
    builder.Services.AddScoped<IInboxStore, PostgresInboxStore>();
}

builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddSingleton<SmokeEventAudit>();
builder.Services.AddScoped<IIntegrationEventConsumer, RoomEventSmokeConsumer>();

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/integrations/smoke-events", (SmokeEventAudit audit) => Results.Ok(audit.Recent()));
}

app.MapSyncDevDefaultEndpoints();

app.Run();
