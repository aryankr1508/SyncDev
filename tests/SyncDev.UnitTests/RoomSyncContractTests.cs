using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SyncDev.Gateway;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Services;
using SyncDev.Integrations.Consumers;
using SyncDev.Messaging;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class RoomSyncContractTests : IClassFixture<RoomSyncContractTests.InMemoryGatewayFactory>
{
    private readonly InMemoryGatewayFactory _factory;

    public RoomSyncContractTests(InMemoryGatewayFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RejectsIncompleteRequestsBeforeDatabaseAccess()
    {
        using var client = _factory.CreateClient();

        var postInvalid = await client.PostAsJsonAsync("/api/room-sync", new { action = "join" });
        Assert.Equal(HttpStatusCode.BadRequest, postInvalid.StatusCode);

        var getInvalid = await client.GetAsync("/api/room-sync?roomId=room-1&clientId=client-1");
        Assert.Equal(HttpStatusCode.BadRequest, getInvalid.StatusCode);
    }

    [Fact]
    public async Task FullRoomLifecycleHiddenTestRedactionRolesRestoreAndOutboxWork()
    {
        using var client = _factory.CreateClient();
        var roomId = $"unit-room-{Guid.NewGuid():N}"[..24];
        var hostCreds = new { roomId, clientId = "host-1", clientToken = "host-tok-123" };
        var partCreds = new { roomId, clientId = "part-1", clientToken = "part-tok-456" };

        // 1. Health check
        var health = await client.GetAsync("/api/room-sync?health=1");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        // 2. Create requires hostKey
        var noHostKey = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            hostCreds.roomId,
            hostCreds.clientId,
            hostCreds.clientToken,
            username = "Host",
        });
        Assert.Equal(HttpStatusCode.BadRequest, noHostKey.StatusCode);

        // 3. Create succeeds
        var createdResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            hostCreds.roomId,
            hostCreds.clientId,
            hostCreds.clientToken,
            username = "Host",
            hostKey = "secret-host-key",
            mode = "interview",
        });
        Assert.Equal(HttpStatusCode.OK, createdResp.StatusCode);
        var created = await createdResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("host", created.GetProperty("currentUserRole").GetString());
        Assert.Equal("interview", created.GetProperty("mode").GetString());
        Assert.Equal("hints-only", created.GetProperty("aiPolicy").GetString());

        // 4. Duplicate create with wrong hostKey -> 409 Conflict
        var dupConflict = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            hostCreds.roomId,
            clientId = "intruder",
            clientToken = "intruder-tok",
            username = "Intruder",
            hostKey = "wrong-host-key",
        });
        Assert.Equal(HttpStatusCode.Conflict, dupConflict.StatusCode);

        // 5. Participant joins
        var joinResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "join",
            partCreds.roomId,
            partCreds.clientId,
            partCreds.clientToken,
            username = "Candidate",
        });
        Assert.Equal(HttpStatusCode.OK, joinResp.StatusCode);
        var joined = await joinResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("participant", joined.GetProperty("currentUserRole").GetString());
        Assert.Equal(2, joined.GetProperty("clients").GetArrayLength());

        // 6. Unauthorized token rejected with 401
        var unauth = await client.GetAsync($"/api/room-sync?roomId={roomId}&clientId=part-1&clientToken=bad-token");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // 7. Host adds visible and hidden test cases
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "test-upsert",
            hostCreds.roomId,
            hostCreds.clientId,
            hostCreds.clientToken,
            test = new { id = "t-vis", label = "Visible sample", stdin = "1", expectedOutput = "2", hidden = false },
        });
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "test-upsert",
            hostCreds.roomId,
            hostCreds.clientId,
            hostCreds.clientToken,
            test = new { id = "t-hid", label = "Hidden edge", stdin = "9", expectedOutput = "10", hidden = true },
        });

        // 8. Participant GET redacts hidden test while reporting hiddenTestCount=1
        var partState = await client.GetFromJsonAsync<JsonElement>(
            $"/api/room-sync?roomId={roomId}&clientId=part-1&clientToken=part-tok-456");
        Assert.Equal(1, partState.GetProperty("tests").GetArrayLength());
        Assert.Equal("t-vis", partState.GetProperty("tests")[0].GetProperty("id").GetString());
        Assert.Equal(1, partState.GetProperty("hiddenTestCount").GetInt32());

        // 9. Participant edits code & creates checkpoint
        var codeResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "code",
            partCreds.roomId,
            partCreds.clientId,
            partCreds.clientToken,
            code = "console.log(42);",
            revision = "rev-1",
            language = "javascript",
            eventId = "evt-code-1",
        });
        Assert.Equal(HttpStatusCode.OK, codeResp.StatusCode);

        var cpResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "checkpoint",
            partCreds.roomId,
            partCreds.clientId,
            partCreds.clientToken,
            title = "Working draft",
            note = "Handles base case",
            eventId = "evt-cp-1",
        });
        Assert.Equal(HttpStatusCode.OK, cpResp.StatusCode);

        // 10. Participant edits again, then host restores checkpoint
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "code",
            partCreds.roomId,
            partCreds.clientId,
            partCreds.clientToken,
            code = "broken();",
            revision = "rev-2",
            eventId = "evt-code-2",
        });
        var restoreResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "restore",
            hostCreds.roomId,
            hostCreds.clientId,
            hostCreds.clientToken,
            eventId = "evt-cp-1",
        });
        Assert.Equal(HttpStatusCode.OK, restoreResp.StatusCode);
        var restored = await restoreResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("console.log(42);", restored.GetProperty("code").GetString());

        // 11. Host switches participant to observer -> code edits return 403
        var roleResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "role",
            hostCreds.roomId,
            hostCreds.clientId,
            hostCreds.clientToken,
            targetClientId = "part-1",
            role = "observer",
        });
        Assert.Equal(HttpStatusCode.OK, roleResp.StatusCode);

        var observerBlocked = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "code",
            partCreds.roomId,
            partCreds.clientId,
            partCreds.clientToken,
            code = "console.log(99);",
            revision = "rev-3",
        });
        Assert.Equal(HttpStatusCode.Forbidden, observerBlocked.StatusCode);

        // 12. Outbox relay dispatches recorded room events to InMemory bus consumer
        using var scope = _factory.Services.CreateScope();
        var relay = scope.ServiceProvider.GetRequiredService<OutboxRelayHostedService>();
        await relay.RelayBatchAsync(CancellationToken.None);
        var audit = scope.ServiceProvider.GetRequiredService<SmokeEventAudit>();
        Assert.Contains(audit.Recent(), e => e.RoomId == roomId);

        // 13. Participant leaves
        var leaveResp = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "leave",
            partCreds.roomId,
            partCreds.clientId,
            partCreds.clientToken,
        });
        Assert.Equal(HttpStatusCode.OK, leaveResp.StatusCode);
    }

    [Fact]
    public async Task PreventsSessionTakeoverHostOnlyRunBypassEmptyRestoreAndGlobalEventCollisions()
    {
        using var client = _factory.CreateClient();
        var roomA = $"sec-a-{Guid.NewGuid():N}"[..20];
        var roomB = $"sec-b-{Guid.NewGuid():N}"[..20];

        // Create debugging room (defaults aiPolicy to copilot)
        var createA = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId = roomA,
            clientId = "host-a",
            clientToken = "host-a-secret",
            username = "HostA",
            hostKey = "room-a-host-key",
            mode = "debugging",
        });
        Assert.Equal(HttpStatusCode.OK, createA.StatusCode);
        var stateA = await createA.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("copilot", stateA.GetProperty("aiPolicy").GetString());
        var settingsEventId = stateA.GetProperty("events")[0].GetProperty("id").GetString();

        // Session takeover attempt on active host clientId with wrong clientToken -> 409 Conflict
        var takeover = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "join",
            roomId = roomA,
            clientId = "host-a",
            clientToken = "attacker-token",
            username = "Attacker",
        });
        Assert.Equal(HttpStatusCode.Conflict, takeover.StatusCode);

        // Host reconnect with matching clientToken preserves host role even without resending hostKey
        var hostReconnect = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "join",
            roomId = roomA,
            clientId = "host-a",
            clientToken = "host-a-secret",
            username = "HostA",
        });
        Assert.Equal(HttpStatusCode.OK, hostReconnect.StatusCode);
        var hostReconnected = await hostReconnect.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("host", hostReconnected.GetProperty("currentUserRole").GetString());

        // Participant joins roomA, host saves code & locks room to host-only
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "join",
            roomId = roomA,
            clientId = "part-a",
            clientToken = "part-a-secret",
            username = "PartA",
        });
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "code",
            roomId = roomA,
            clientId = "host-a",
            clientToken = "host-a-secret",
            code = "Console.WriteLine(42);",
            revision = "rev-safe",
            eventId = "shared-evt-1",
        });
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "settings",
            roomId = roomA,
            clientId = "host-a",
            clientToken = "host-a-secret",
            editPolicy = "host-only",
        });

        // Participant cannot overwrite room code via run when host-only
        var runBypass = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "run",
            roomId = roomA,
            clientId = "part-a",
            clientToken = "part-a-secret",
            source = "Console.WriteLine(999);",
            revision = "rev-bypass",
        });
        Assert.Equal(HttpStatusCode.Forbidden, runBypass.StatusCode);

        // Client cannot forge test-run results via public /api/room-sync action
        var forgedTestRun = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "test-run",
            roomId = roomA,
            clientId = "part-a",
            clientToken = "part-a-secret",
            passed = 40,
            total = 40,
        });
        Assert.Equal(HttpStatusCode.Forbidden, forgedTestRun.StatusCode);

        // Restoring a metadata-only settings event is rejected (400) and does not wipe code
        var badRestore = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "restore",
            roomId = roomA,
            clientId = "host-a",
            clientToken = "host-a-secret",
            eventId = settingsEventId,
        });
        Assert.Equal(HttpStatusCode.BadRequest, badRestore.StatusCode);

        var latestA = await client.GetFromJsonAsync<JsonElement>(
            $"/api/room-sync?roomId={roomA}&clientId=host-a&clientToken=host-a-secret");
        Assert.Equal("Console.WriteLine(42);", latestA.GetProperty("code").GetString());

        // Per-room eventId uniqueness: roomB can reuse eventId = "shared-evt-1"
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId = roomB,
            clientId = "host-b",
            clientToken = "host-b-secret",
            username = "HostB",
            hostKey = "room-b-host-key",
        });
        await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "code",
            roomId = roomB,
            clientId = "host-b",
            clientToken = "host-b-secret",
            code = "print(7)",
            revision = "rev-b",
            eventId = "shared-evt-1",
        });
        var latestB = await client.GetFromJsonAsync<JsonElement>(
            $"/api/room-sync?roomId={roomB}&clientId=host-b&clientToken=host-b-secret");
        Assert.Contains(latestB.GetProperty("events").EnumerateArray(), e => e.GetProperty("id").GetString() == "shared-evt-1");
    }

    [Fact]
    public async Task RotatingForwardedForHeaderDoesNotBypassCreateRateLimit()
    {
        await using var isolatedFactory = new InMemoryGatewayFactory();
        using var client = isolatedFactory.CreateClient();

        for (var i = 0; i < 12; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/room-sync")
            {
                Content = JsonContent.Create(new
                {
                    action = "create",
                    roomId = $"rl-{i}-{Guid.NewGuid():N}"[..20],
                    clientId = "host-rl",
                    clientToken = "tok-rl",
                    username = "Host",
                    hostKey = "key-rl",
                }),
            };
            req.Headers.TryAddWithoutValidation("X-Forwarded-For", $"203.0.113.{i + 1}");
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        var blocked = new HttpRequestMessage(HttpMethod.Post, "/api/room-sync")
        {
            Content = JsonContent.Create(new
            {
                action = "create",
                roomId = $"rl-13-{Guid.NewGuid():N}"[..20],
                clientId = "host-rl",
                clientToken = "tok-rl",
                username = "Host",
                hostKey = "key-rl",
            }),
        };
        blocked.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.99");
        var blockedResp = await client.SendAsync(blocked);
        Assert.Equal(HttpStatusCode.TooManyRequests, blockedResp.StatusCode);
    }

    public sealed class InMemoryGatewayFactory : WebApplicationFactory<GatewayEntryPoint>
    {
        private readonly string _dbName = $"syncdev-unit-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<CoreDbContext>>();
                services.RemoveAll<DbContextOptions<CoreDbContext>>();
                services.RemoveAll<CoreDbContext>();
                services.AddDbContext<CoreDbContext>(opts => opts.UseInMemoryDatabase(_dbName));
                services.AddSingleton<SmokeEventAudit>();
                services.AddSingleton<IIntegrationEventConsumer, RoomEventSmokeConsumer>();
                services.AddSingleton<OutboxRelayHostedService>();
            });
        }
    }
}
