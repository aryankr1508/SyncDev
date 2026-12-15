using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SyncDev.Gateway;
using SyncDev.Gateway.Data;
using Testcontainers.PostgreSql;
using Xunit;

namespace SyncDev.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class RoomSyncPostgresIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("syncdev")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task RoomSyncMigratesPostgresEnforcesTriggerPruningAndMatchesLegacyContract()
    {
        var connString = _postgres.GetConnectionString();
        await using var factory = new PostgresGatewayFactory(connString);
        using var client = factory.CreateClient();

        // 1. Health reports ok against migrated PostgreSQL
        var health = await client.GetFromJsonAsync<JsonElement>("/api/room-sync?health=1");
        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.Equal("dotnet-efcore", health.GetProperty("transport").GetString());

        var roomId = $"pg-room-{Guid.NewGuid():N}"[..24];
        var host = new { roomId, clientId = "pg-host", clientToken = "pg-host-token" };
        var participant = new { roomId, clientId = "pg-part", clientToken = "pg-part-token" };

        // 2. Host creates room & adds visible + hidden tests
        var createResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            host.roomId,
            host.clientId,
            host.clientToken,
            username = "PG Host",
            hostKey = "pg-host-secret",
            mode = "debugging",
        });
        Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);

        var testResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "test-upsert",
            host.roomId,
            host.clientId,
            host.clientToken,
            test = new
            {
                id = "hidden-1",
                label = "Hidden regression",
                stdin = "40",
                expectedOutput = "42",
                hidden = true,
            },
        });
        Assert.Equal(HttpStatusCode.OK, testResp.StatusCode);

        // 3. Participant joins & does not receive hidden tests
        var joinResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "join",
            participant.roomId,
            participant.clientId,
            participant.clientToken,
            username = "PG Dev",
        });
        Assert.Equal(HttpStatusCode.OK, joinResp.StatusCode);
        var partState = await joinResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, partState.GetProperty("tests").GetArrayLength());
        Assert.Equal(1, partState.GetProperty("hiddenTestCount").GetInt32());

        // 4. Host edits settings to host-only -> participant edit returns 403
        var settingsResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "settings",
            host.roomId,
            host.clientId,
            host.clientToken,
            editPolicy = "host-only",
            aiPolicy = "agent",
            language = "csharp",
        });
        Assert.Equal(HttpStatusCode.OK, settingsResp.StatusCode);

        var forbiddenEdit = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "code",
            participant.roomId,
            participant.clientId,
            participant.clientToken,
            code = "Console.WriteLine(1);",
            revision = "r-blocked",
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenEdit.StatusCode);

        // 5. Verify PostgreSQL trigger core.prune_syncdev_room_events() caps events at 120 per room
        for (var i = 0; i < 125; i++)
        {
            var r = await client.PostAsJsonAsync("/api/room-sync", new
            {
                action = "code",
                host.roomId,
                host.clientId,
                host.clientToken,
                code = $"// rev {i}",
                revision = $"rev-{i}",
                eventId = $"evt-{i}",
            });
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var storedEventCount = await db.RoomEvents.CountAsync(e => e.RoomId == roomId);
        Assert.Equal(120, storedEventCount);

        // API returns at most 80 events
        var hostState = await client.GetFromJsonAsync<JsonElement>(
            $"/api/room-sync?roomId={roomId}&clientId={host.clientId}&clientToken={host.clientToken}");
        Assert.Equal(80, hostState.GetProperty("events").GetArrayLength());
        Assert.Equal(1, hostState.GetProperty("tests").GetArrayLength());

        // 6. Verify ck_syncdev_room_events_type allows file-save, file-delete, and mcp-proposal
        var saveFileResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "save-file",
            host.roomId,
            host.clientId,
            host.clientToken,
            path = "src/helper.py",
            fileContent = "print(1)\n",
            language = "python",
        });
        Assert.Equal(HttpStatusCode.OK, saveFileResp.StatusCode);

        var deleteFileResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "delete-file",
            host.roomId,
            host.clientId,
            host.clientToken,
            path = "src/helper.py",
        });
        Assert.Equal(HttpStatusCode.OK, deleteFileResp.StatusCode);

        db.RoomEvents.Add(new SyncDev.Gateway.Data.Entities.RoomEventEntity
        {
            EventId = $"mcp-{Guid.NewGuid():N}",
            RoomId = roomId,
            EventType = "mcp-proposal",
            ActorId = host.clientId,
            ActorName = "MCP",
            Revision = "rev-mcp",
            MetadataJson = "{\"title\":\"MCP edit proposal\"}",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    private sealed class PostgresGatewayFactory : WebApplicationFactory<GatewayEntryPoint>
    {
        private readonly string _connectionString;

        public PostgresGatewayFactory(string connectionString)
        {
            _connectionString = connectionString;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:syncdev", _connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.UseSetting("Services:InternalAuthKey", "integration-test-internal-jwt-signing-key-32bytes!");
        }
    }
}
