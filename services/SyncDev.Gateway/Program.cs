using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Gateway.Consumers;
using SyncDev.Gateway.Controllers;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Hubs;
using SyncDev.Gateway.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);

// Always register CoreDbContext and fail fast if ConnectionStrings:syncdev is missing at runtime.
builder.Services.AddDbContext<CoreDbContext>((sp, options) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var syncdevConn = config.GetConnectionString("syncdev");
    if (string.IsNullOrWhiteSpace(syncdevConn))
    {
        throw new InvalidOperationException("ConnectionStrings:syncdev must be configured.");
    }

    options.UseNpgsql(
            syncdevConn,
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", CoreDbContext.SchemaName))
        .UseSnakeCaseNamingConvention();
});

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("syncdev")))
{
    builder.EnrichNpgsqlDbContext<CoreDbContext>();
}

var executionAddress = builder.Configuration["Services:ExecutionUrl"] ?? "http://syncdev-execution";
builder.Services.AddGrpcClient<ExecutionGrpc.ExecutionGrpcClient>(options =>
{
    options.Address = new Uri(executionAddress);
});

var intelligenceAddress = builder.Configuration["Services:IntelligenceUrl"] ?? "http://syncdev-intelligence";
builder.Services.AddGrpcClient<IntelligenceGrpc.IntelligenceGrpcClient>(options =>
{
    options.Address = new Uri(intelligenceAddress);
});

var knownProxies = builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [];
var knownNetworks = builder.Configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [];
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();

    // Only trust explicitly configured proxies/CIDRs; raw X-Forwarded-For from arbitrary clients is ignored.
    foreach (var proxy in knownProxies)
    {
        if (IPAddress.TryParse(proxy, out var ip))
        {
            options.KnownProxies.Add(ip);
        }
    }

    foreach (var cidr in knownNetworks)
    {
        if (System.Net.IPNetwork.TryParse(cidr, out var network))
        {
            options.KnownIPNetworks.Add(network);
        }
    }
});

builder.Services.AddMemoryCache(options => options.SizeLimit = 10_000);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Too many room actions. Try again in a minute." },
            cancellationToken);
    };

    options.AddPolicy(RoomSyncController.ActionRateLimitPolicy, httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            remoteIp,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 180,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    });

    options.AddPolicy(ExecuteController.ExecuteRateLimitPolicy, httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            $"exec:{remoteIp}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 12,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    });
});

builder.Services.AddScoped<ITenantAccessor, ScopedTenantAccessor>();
builder.Services.AddScoped<WorkspaceContextService>();
builder.Services.AddSingleton<RoomConnectionTracker>();
builder.Services.AddScoped<RoomSyncService>();
builder.Services.AddScoped<IIntegrationEventConsumer, ExecutionResultsConsumer>();
builder.Services.AddHostedService<OutboxRelayHostedService>();
builder.Services.AddHostedService<RoomRetentionHostedService>();

var oidcAuthority = builder.Configuration["Auth:Oidc:Authority"];
var oidcClientId = builder.Configuration["Auth:Oidc:ClientId"];
var authBuilder = builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = !string.IsNullOrWhiteSpace(oidcAuthority) && !string.IsNullOrWhiteSpace(oidcClientId)
        ? OpenIdConnectDefaults.AuthenticationScheme
        : CookieAuthenticationDefaults.AuthenticationScheme;
});

authBuilder.AddCookie(options =>
{
    options.Cookie.Name = "SyncDev.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromDays(7);
    options.Events = new CookieAuthenticationEvents
    {
        OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }

            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        },
        OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        },
    };
});

if (!string.IsNullOrWhiteSpace(oidcAuthority) && !string.IsNullOrWhiteSpace(oidcClientId))
{
    authBuilder.AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, options =>
    {
        options.Authority = oidcAuthority;
        options.ClientId = oidcClientId;
        options.ClientSecret = builder.Configuration["Auth:Oidc:ClientSecret"];
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.SaveTokens = false;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.Scope.Add("email");
        options.Events = new OpenIdConnectEvents
        {
            OnTokenValidated = async ctx =>
            {
                var svc = ctx.HttpContext.RequestServices.GetRequiredService<WorkspaceContextService>();
                var email = ctx.Principal?.FindFirstValue(ClaimTypes.Email)
                    ?? ctx.Principal?.FindFirstValue("preferred_username")
                    ?? $"oidc-{Guid.NewGuid():N}@users.syncdev.local";
                var name = ctx.Principal?.FindFirstValue(ClaimTypes.Name) ?? email.Split('@')[0];
                var subject = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? email;
                var user = await svc.UpsertUserAndWorkspaceAsync(email, name, "oidc", subject, ctx.HttpContext.RequestAborted);
                var identity = (ClaimsIdentity)ctx.Principal!.Identity!;
                identity.AddClaim(new Claim(WorkspaceContextService.SyncDevUserIdClaim, user.UserId.ToString()));
            },
        };
    });
}

builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews();
builder.Services.AddProblemDetails();
builder.Services.AddSignalR();
builder.Services.AddOpenApi();
builder.Services.AddReverseProxy();

var app = builder.Build();

// Fail fast on startup if CoreDbContext cannot resolve its configuration (e.g. missing ConnectionStrings:syncdev).
using (var validationScope = app.Services.CreateScope())
{
    _ = validationScope.ServiceProvider.GetRequiredService<DbContextOptions<CoreDbContext>>();
}

var migrateOnly = args.Contains("--migrate-only", StringComparer.OrdinalIgnoreCase);

// Migrations run automatically only in Development or when explicitly enabled (e.g. integration tests);
// production deployments pass --migrate-only in a dedicated migration step before starting instances.
if (migrateOnly || app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
    if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
    {
        await db.Database.MigrateAsync();
    }

    if (migrateOnly)
    {
        return;
    }
}

if (knownProxies.Length > 0 || knownNetworks.Length > 0)
{
    app.UseForwardedHeaders();
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapControllers();
app.MapHub<RoomHub>(RoomHub.HubPath);
app.MapSyncDevDefaultEndpoints();

// Never serve SPA index.html for unknown /api, /hubs, or /mcp routes.
app.Map("/api/{**catchAll}", () => Results.NotFound());
app.Map("/hubs/{**catchAll}", () => Results.NotFound());
app.Map("/mcp/{**catchAll}", () => Results.NotFound());
app.MapFallbackToFile("index.html");

app.Run();

namespace SyncDev.Gateway
{
    public sealed class GatewayEntryPoint;
}
