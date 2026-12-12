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
using Xunit;

namespace SyncDev.UnitTests;

public sealed class GatewaySmokeEndpointTests : IClassFixture<GatewaySmokeEndpointTests.GatewayFactory>
{
    private readonly GatewayFactory _factory;

    public GatewaySmokeEndpointTests(GatewayFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthAndSmokeEventEndToEndWithCorrelationAndConsumer()
    {
        using var client = _factory.CreateClient();

        var health = await client.GetAsync("/api/platform/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.True(health.Headers.Contains(CorrelationIdMiddleware.HeaderName));

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/platform/smoke-event")
        {
            Content = JsonContent.Create(new { roomId = "phase0_room" }),
        };
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "phase0-corr-123");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("phase0-corr-123", response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());

        var audit = _factory.Services.GetRequiredService<SmokeEventAudit>();
        var consumed = Assert.Single(audit.Recent());
        Assert.Equal("phase0_room", consumed.RoomId);
        Assert.Equal("phase0-corr-123", consumed.CorrelationId);
    }

    [Fact]
    public async Task SmokeEndpointReturnsNotFoundOutsideDevelopment()
    {
        await using var prodFactory = GatewayFactory.ForEnvironment("Production");
        using var client = prodFactory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/platform/smoke-event", new { roomId = "prod-room" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UnknownBackendRoutesReturnNotFoundInsteadOfSpaHtml()
    {
        using var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/does-not-exist")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/hubs/does-not-exist")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/mcp/does-not-exist")).StatusCode);
    }

    [Fact]
    public async Task SpaFallbackServesIndexHtmlForClientRoutes()
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/editor/demo-room");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<div id=\"root\"></div>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FailsFastInProductionWhenConnectionStringMissing()
    {
        using var unconfiguredFactory = new WebApplicationFactory<GatewayEntryPoint>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Production"));

        Assert.ThrowsAny<Exception>(() => unconfiguredFactory.CreateClient());
    }

    public sealed class GatewayFactory : WebApplicationFactory<GatewayEntryPoint>
    {
        private readonly string _dbName = $"smoke-{Guid.NewGuid():N}";
        private readonly string _environment;

        public GatewayFactory()
            : this("Development")
        {
        }

        private GatewayFactory(string environment)
        {
            _environment = environment;
        }

        public static GatewayFactory ForEnvironment(string environment) => new(environment);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(_environment);
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Messaging:Transport"] = "InMemory",
                });
            });

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<CoreDbContext>>();
                services.RemoveAll<DbContextOptions<CoreDbContext>>();
                services.RemoveAll<CoreDbContext>();
                services.AddDbContext<CoreDbContext>(opts => opts.UseInMemoryDatabase(_dbName));
                services.AddSingleton<SmokeEventAudit>();
                services.AddScoped<IIntegrationEventConsumer, RoomEventSmokeConsumer>();
            });
        }
    }
}
