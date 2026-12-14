using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using SyncDev.Integrations;
using SyncDev.Integrations.Consumers;
using SyncDev.Integrations.Data;
using SyncDev.Integrations.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient("webhook-outbound", c => c.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => WebhookService.CreateSafeSocketsHttpHandler(builder.Environment.IsDevelopment()));

if (builder.Configuration.GetConnectionString("syncdev") is { Length: > 0 } syncdevConn)
{
    builder.Services.AddDbContext<IntegrationsDbContext>(options =>
        options.UseNpgsql(
                syncdevConn,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", IntegrationsDbContext.SchemaName))
            .UseSnakeCaseNamingConvention());
    builder.EnrichNpgsqlDbContext<IntegrationsDbContext>();
    builder.Services.AddScoped<IInboxStore, PostgresInboxStore>();
    builder.Services.AddDataProtection()
        .SetApplicationName("SyncDev.Integrations")
        .PersistKeysToDbContext<IntegrationsDbContext>();
}
else
{
    builder.Services.AddDataProtection().SetApplicationName("SyncDev.Integrations");
}

builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddSingleton<SmokeEventAudit>();
builder.Services.AddScoped<IIntegrationEventConsumer, RoomEventSmokeConsumer>();
builder.Services.AddScoped<WebhookService>();
builder.Services.AddSingleton<SlackIntegrationService>();
builder.Services.AddHostedService<WebhookDispatcherHostedService>();

var app = builder.Build();

var migrateOnly = args.Contains("--migrate-only", StringComparer.OrdinalIgnoreCase);
if (migrateOnly || app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetService<IntegrationsDbContext>();
    if (db is not null && db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
    {
        await db.Database.MigrateAsync();
    }

    if (migrateOnly)
    {
        return;
    }
}

app.UseMiddleware<CorrelationIdMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/integrations/smoke-events", (SmokeEventAudit audit) => Results.Ok(audit.Recent()));
}

app.MapPost("/api/integrations/slack/events", async (HttpContext ctx, IConfiguration cfg, IHostEnvironment env, SlackIntegrationService slack, CancellationToken ct) =>
{
    var signingSecret = cfg["Integrations:SlackSigningSecret"];
    if (string.IsNullOrWhiteSpace(signingSecret))
    {
        if (!env.IsDevelopment())
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    using var reader = new StreamReader(ctx.Request.Body);
    var rawBody = await reader.ReadToEndAsync(ct);
    if (!string.IsNullOrWhiteSpace(signingSecret))
    {
        var ts = ctx.Request.Headers["X-Slack-Request-Timestamp"].FirstOrDefault();
        var sig = ctx.Request.Headers["X-Slack-Signature"].FirstOrDefault();
        if (!slack.VerifySlackSignature(signingSecret, ts, sig, rawBody))
        {
            return Results.Unauthorized();
        }
    }

    if (ctx.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
    {
        using var doc = JsonDocument.Parse(rawBody);
        if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "url_verification"
            && doc.RootElement.TryGetProperty("challenge", out var ch))
        {
            return Results.Ok(new { challenge = ch.GetString() });
        }
    }

    var text = ctx.Request.HasFormContentType ? ctx.Request.Form["text"].FirstOrDefault() : null;
    var user = ctx.Request.HasFormContentType ? ctx.Request.Form["user_name"].FirstOrDefault() : null;
    return Results.Ok(slack.HandleSlashCommand(text, user));
});

app.MapGet("/api/integrations/workspaces/{workspaceId}/webhooks", async (
    string workspaceId,
    HttpContext ctx,
    ServiceTokenService tokens,
    IntegrationsDbContext db,
    CancellationToken ct) =>
{
    if (!IsAuthorized(ctx, tokens)) return Results.Unauthorized();
    var subs = await db.WebhookSubscriptions
        .AsNoTracking()
        .Where(s => s.WorkspaceId == workspaceId)
        .OrderByDescending(s => s.CreatedAtUtc)
        .Select(s => new { s.SubscriptionId, s.TargetUrl, s.SecretPrefix, s.EventsJson, s.Enabled, s.CreatedAtUtc })
        .ToListAsync(ct);
    return Results.Ok(new { subscriptions = subs });
});

app.MapPost("/api/integrations/workspaces/{workspaceId}/webhooks", async (
    string workspaceId,
    HttpContext ctx,
    ServiceTokenService tokens,
    WebhookService webhooks,
    IHostEnvironment env,
    CreateWebhookBody body,
    CancellationToken ct) =>
{
    if (!IsAuthorized(ctx, tokens)) return Results.Unauthorized();
    try
    {
        var created = await webhooks.CreateSubscriptionAsync(workspaceId, body.TargetUrl, body.Events, env.IsDevelopment(), ct);
        return Results.Ok(created);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { message = ex.Message });
    }
});

app.MapSyncDevDefaultEndpoints();

app.Run();

static bool IsAuthorized(HttpContext ctx, ServiceTokenService tokens)
{
    var auth = ctx.Request.Headers.Authorization.ToString();
    var bearer = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth["Bearer ".Length..].Trim() : null;
    return tokens.TryValidateToken(bearer, "syncdev-integrations", out _, out _);
}

namespace SyncDev.Integrations
{
    public sealed class IntegrationsEntryPoint;
    public sealed record CreateWebhookBody(string TargetUrl, List<string>? Events);
}
