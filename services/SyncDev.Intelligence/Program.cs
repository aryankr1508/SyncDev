using SyncDev.Intelligence.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddGrpc();

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.MapGrpcService<IntelligenceGrpcService>();
app.MapGet("/mcp", () => Results.Ok(new
{
    service = "SyncDev.Intelligence",
    mcp = "phase0-skeleton",
    status = "ready",
}));
app.MapSyncDevDefaultEndpoints();

app.Run();
