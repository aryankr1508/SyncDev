using SyncDev.Knowledge.Services;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddSyncDevServiceDefaults();
builder.Services.AddSyncDevMessaging(builder.Configuration);
builder.Services.AddGrpc();

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.MapGrpcService<KnowledgeGrpcService>();
app.MapSyncDevDefaultEndpoints();

app.Run();
