using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SyncDev.Gateway;
using SyncDev.Gateway.Data;
using SyncDev.Integrations.Consumers;
using SyncDev.Messaging;
using SyncDev.ServiceDefaults;
using Testcontainers.Redpanda;
using Xunit;

namespace SyncDev.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class RedpandaMessagingIntegrationTests : IAsyncLifetime
{
    private readonly RedpandaContainer _redpanda = new RedpandaBuilder("docker.redpanda.com/redpandadata/redpanda:v24.3.1")
        .Build();

    public Task InitializeAsync() => _redpanda.StartAsync();

    public Task DisposeAsync() => _redpanda.DisposeAsync().AsTask();

    [Fact]
    public async Task GatewayPublishesToRedpandaAndConsumerProcessesWithCorrelation()
    {
        var bootstrapServers = _redpanda.GetBootstrapAddress();

        await using var factory = new RedpandaGatewayFactory(bootstrapServers);
        using var client = factory.CreateClient();

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/platform/smoke-event")
        {
            Content = JsonContent.Create(new { roomId = "redpanda-smoke-room" }),
        };
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "redpanda-corr-999");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        var audit = factory.Services.GetRequiredService<SmokeEventAudit>();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        ObservedSmokeEvent? observed = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            observed = audit.Recent().FirstOrDefault(e => e.RoomId == "redpanda-smoke-room");
            if (observed is not null)
            {
                break;
            }

            await Task.Delay(250);
        }

        Assert.NotNull(observed);
        Assert.Equal("redpanda-corr-999", observed.CorrelationId);
    }

    private sealed class RedpandaGatewayFactory : WebApplicationFactory<GatewayEntryPoint>
    {
        private readonly string _bootstrapServers;

        public RedpandaGatewayFactory(string bootstrapServers)
        {
            _bootstrapServers = bootstrapServers;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Messaging:Transport", "Kafka");
            builder.UseSetting("Messaging:BootstrapServers", _bootstrapServers);
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Messaging:Transport"] = "Kafka",
                    ["Messaging:BootstrapServers"] = _bootstrapServers,
                    ["Messaging:ClientId"] = "syncdev-integration-test",
                });
            });

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<CoreDbContext>>();
                services.RemoveAll<DbContextOptions<CoreDbContext>>();
                services.RemoveAll<CoreDbContext>();
                services.AddDbContext<CoreDbContext>(opts => opts.UseInMemoryDatabase($"redpanda-{Guid.NewGuid():N}"));
                services.AddSingleton<SmokeEventAudit>();
                services.AddScoped<IIntegrationEventConsumer, RoomEventSmokeConsumer>();
            });
        }
    }
}
