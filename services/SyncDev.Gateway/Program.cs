using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Contracts.Intelligence.V1;
using SyncDev.Contracts.Knowledge.V1;
using SyncDev.Domain.Primitives;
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
builder.Services.AddSingleton<TotpService>();
builder.Services.AddScoped<IEntitlementService, PlanCatalogEntitlementService>();
builder.Services.AddHttpClient("syncdev-intelligence-mcp", client =>
{
    var intelUrl = builder.Configuration["Services:IntelligenceGrpcUrl"] ?? "https+http://syncdev-intelligence";
    client.BaseAddress = new Uri(intelUrl);
    client.Timeout = TimeSpan.FromSeconds(45);
});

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

var executionAddress = builder.Configuration["Services:ExecutionUrl"] ?? "https+http://syncdev-execution";
builder.Services.AddGrpcClient<ExecutionGrpc.ExecutionGrpcClient>(options =>
{
    options.Address = new Uri(executionAddress);
}).AddHttpMessageHandler(sp =>
    new ServiceJwtDelegatingHandler(sp.GetRequiredService<ServiceTokenService>(), "syncdev-execution"));

var intelligenceAddress = builder.Configuration["Services:IntelligenceUrl"] ?? "https+http://syncdev-intelligence";
builder.Services.AddGrpcClient<IntelligenceGrpc.IntelligenceGrpcClient>(options =>
{
    options.Address = new Uri(intelligenceAddress);
}).AddHttpMessageHandler(sp =>
    new ServiceJwtDelegatingHandler(sp.GetRequiredService<ServiceTokenService>(), "syncdev-intelligence"));

var knowledgeAddress = builder.Configuration["Services:KnowledgeUrl"] ?? "https+http://syncdev-knowledge";
builder.Services.AddGrpcClient<KnowledgeGrpc.KnowledgeGrpcClient>(options =>
{
    options.Address = new Uri(knowledgeAddress);
}).AddHttpMessageHandler(sp =>
    new ServiceJwtDelegatingHandler(sp.GetRequiredService<ServiceTokenService>(), "syncdev-knowledge"));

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

    options.AddPolicy(PublicController.PublicStatusRateLimitPolicy, httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            $"pub-status:{remoteIp}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    });

    // Copilot agent run rate limit: 5 runs/min per (authenticated client id + room id), never by IP
    options.AddPolicy("copilot-run", httpContext =>
    {
        var routeData = httpContext.GetRouteData();
        var roomId = routeData?.Values["roomId"]?.ToString() ?? "unknown";
        var clientId = httpContext.User?.FindFirst("client_id")?.Value
            ?? httpContext.Request.Headers["X-Client-Id"].FirstOrDefault()
            ?? "anonymous";
        var partitionKey = $"copilot-run:{clientId}:{roomId}";
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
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

builder.Services.AddDataProtection()
    .SetApplicationName("SyncDev.Gateway")
    .PersistKeysToDbContext<CoreDbContext>();

authBuilder.AddCookie(options =>
{
    options.Cookie.Name = "SyncDev.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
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
                var subject = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? ctx.Principal?.FindFirstValue("sub");
                if (string.IsNullOrWhiteSpace(subject))
                {
                    ctx.Fail("OIDC provider did not return a subject identifier.");
                    return;
                }

                var email = ctx.Principal?.FindFirstValue(ClaimTypes.Email);
                var emailVerifiedRaw = ctx.Principal?.FindFirstValue("email_verified");
                var emailVerified = string.Equals(emailVerifiedRaw, "true", StringComparison.OrdinalIgnoreCase);
                var name = ctx.Principal?.FindFirstValue(ClaimTypes.Name)
                    ?? ctx.Principal?.FindFirstValue("preferred_username")
                    ?? email?.Split('@')[0]
                    ?? "User";

                var svc = ctx.HttpContext.RequestServices.GetRequiredService<WorkspaceContextService>();
                var user = await svc.UpsertUserAndWorkspaceAsync(
                    email,
                    emailVerified,
                    name,
                    "oidc",
                    subject,
                    ctx.HttpContext.RequestAborted);
                if (user.TotpEnabled)
                {
                    var dp = ctx.HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>();
                    var tp = ctx.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
                    TotpService.IssuePendingMfaCookie(ctx.Response, dp, tp, user.UserId, ctx.Request.IsHttps);
                    await svc.RecordAuditAsync(
                        "auth.mfa_required",
                        user.UserId.ToString(),
                        roomId: null,
                        workspaceId: null,
                        ctx.HttpContext.TraceIdentifier,
                        "TOTP challenge required for OIDC login",
                        ctx.HttpContext.RequestAborted);
                    ctx.HandleResponse();
                    ctx.Response.Redirect("/?mfa=1");
                    return;
                }

                var identity = (ClaimsIdentity)ctx.Principal!.Identity!;
                identity.AddClaim(new Claim(WorkspaceContextService.SyncDevUserIdClaim, user.UserId.ToString()));
                await svc.RecordAuditAsync(
                    "auth.oidc_login",
                    user.UserId.ToString(),
                    roomId: null,
                    workspaceId: null,
                    ctx.HttpContext.TraceIdentifier,
                    "OIDC login validated",
                    ctx.HttpContext.RequestAborted);
            },
        };
    });
}

builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews();
builder.Services.AddProblemDetails();
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = SessionLimits.CodeMaxLength + (64 * 1024);
});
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
app.Use(async (context, next) =>
{
    var maintenance = context.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("Maintenance:ReadOnly");
    if (maintenance && (HttpMethods.IsPost(context.Request.Method)
        || HttpMethods.IsPut(context.Request.Method)
        || HttpMethods.IsPatch(context.Request.Method)
        || HttpMethods.IsDelete(context.Request.Method)))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            errorCode = "MAINTENANCE_READ_ONLY",
            message = "Service is temporarily in read-only maintenance mode.",
            correlationId = context.TraceIdentifier,
        });
        return;
    }

    await next();
});
app.UseExceptionHandler();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Enforce Origin matching for cookie-authenticated unsafe API requests beyond SameSite=Lax.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        && context.Request.Cookies.ContainsKey("SyncDev.Auth")
        && (HttpMethods.IsPost(context.Request.Method)
            || HttpMethods.IsPut(context.Request.Method)
            || HttpMethods.IsPatch(context.Request.Method)
            || HttpMethods.IsDelete(context.Request.Method)))
    {
        if (context.Request.Headers.TryGetValue("Origin", out var originValues)
            && Uri.TryCreate(originValues.ToString(), UriKind.Absolute, out var originUri)
            && !string.Equals(originUri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { message = "Cross-origin cookie request rejected." });
            return;
        }
    }

    await next();
});

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapControllers();
app.MapHub<RoomHub>(RoomHub.HubPath);
app.MapSyncDevDefaultEndpoints();

app.Map("/mcp", async (HttpContext ctx, IHttpClientFactory httpFactory, ServiceTokenService tokens, CancellationToken ct) =>
{
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsPost(ctx.Request.Method))
    {
        return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
    }

    var client = httpFactory.CreateClient("syncdev-intelligence-mcp");
    using var forward = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), "/mcp");
    forward.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.IssueToken("syncdev-intelligence"));
    var auth = ctx.Request.Headers.Authorization.ToString();
    if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        forward.Headers.TryAddWithoutValidation("X-SyncDev-Pat", auth["Bearer ".Length..].Trim());
    }

    if (HttpMethods.IsPost(ctx.Request.Method))
    {
        using var reader = new StreamReader(ctx.Request.Body);
        var body = await reader.ReadToEndAsync(ct);
        forward.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
    }

    using var resp = await client.SendAsync(forward, ct);
    var respText = await resp.Content.ReadAsStringAsync(ct);
    return Results.Content(respText, resp.Content.Headers.ContentType?.ToString() ?? "application/json", statusCode: (int)resp.StatusCode);
});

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
