using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SyncDev.Gateway;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Hubs;
using SyncDev.Gateway.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class SignalRRoomHubTests
{
    // Signaled whenever a SignalR message is enqueued, so WaitUntilAsync wakes
    // deterministically on message arrival instead of polling with Task.Delay.
    private static readonly SemaphoreSlim _messageSignal = new(0, 1);
    [Fact]
    public async Task TwoClientsCollaborateViaSignalRWithHiddenTestRedactionAndTakeoverProtection()
    {
        await using var factory = new HubGatewayFactory();
        var server = factory.Server;
        var hubUri = new Uri(server.BaseAddress, RoomHub.HubPath);

        await using var hostConn = CreateConnection(hubUri, server.CreateHandler());
        await using var partConn = CreateConnection(hubUri, server.CreateHandler());

        var hostStates = new ConcurrentQueue<JsonElement>();
        var partStates = new ConcurrentQueue<JsonElement>();
        var partCodeChanges = new ConcurrentQueue<JsonElement>();
        var attackerErrors = new ConcurrentQueue<JsonElement>();

        hostConn.On<JsonElement>("session-state", s => { hostStates.Enqueue(s); _messageSignal.Release(); });
        partConn.On<JsonElement>("session-state", s => { partStates.Enqueue(s); _messageSignal.Release(); });
        partConn.On<JsonElement>("code-change", c => { partCodeChanges.Enqueue(c); _messageSignal.Release(); });

        await hostConn.StartAsync();
        await partConn.StartAsync();

        var roomId = $"hub-room-{Guid.NewGuid():N}"[..20];

        // 1. Host creates room
        await hostConn.InvokeAsync("JoinRoom", new
        {
            roomId,
            username = "Host",
            clientId = "hub-host",
            clientToken = "hub-host-tok",
            hostKey = "hub-secret-key",
            createRoom = true,
            mode = "interview",
        });

        await WaitUntilAsync(() => !hostStates.IsEmpty);

        // 2. Host adds a hidden test case
        await hostConn.InvokeAsync("SendSessionCommand", new RoomSyncPostRequest
        {
            Action = "test-upsert",
            Test = new RoomTestInput
            {
                Id = "hub-hid-1",
                Label = "Secret edge",
                Stdin = "10",
                ExpectedOutput = "20",
                Hidden = true,
            },
        });

        // 3. Participant joins -> must NOT see the hidden test in session-state
        await partConn.InvokeAsync("JoinRoom", new
        {
            roomId,
            username = "Candidate",
            clientId = "hub-part",
            clientToken = "hub-part-tok",
            createRoom = false,
        });

        await WaitUntilAsync(() =>
            partStates.LastOrDefault() is { ValueKind: JsonValueKind.Object } latest
            && latest.GetProperty("hiddenTestCount").GetInt32() == 1);

        var latestPartState = partStates.Last();
        Assert.Equal("participant", latestPartState.GetProperty("currentUserRole").GetString());
        Assert.Equal(0, latestPartState.GetProperty("tests").GetArrayLength());
        Assert.Equal(1, latestPartState.GetProperty("hiddenTestCount").GetInt32());

        var latestHostState = hostStates.Last();
        Assert.Equal(1, latestHostState.GetProperty("tests").GetArrayLength());

        // 4. Host sends code change -> participant receives real-time code-change
        await hostConn.InvokeAsync("SendCodeChange", new
        {
            roomId,
            code = "Console.WriteLine(20);",
            revision = "hub-rev-1",
            language = "csharp",
            eventId = "hub-evt-1",
        });

        await WaitUntilAsync(() =>
            partCodeChanges.Any(c => c.GetProperty("code").GetString() == "Console.WriteLine(20);"));

        // 5. Attacker connection tries session takeover with Host's clientId -> receives room-error
        await using var attackerConn = CreateConnection(hubUri, server.CreateHandler());
        attackerConn.On<JsonElement>("room-error", e => { attackerErrors.Enqueue(e); _messageSignal.Release(); });
        await attackerConn.StartAsync();

        await attackerConn.InvokeAsync("JoinRoom", new
        {
            roomId,
            username = "Attacker",
            clientId = "hub-host",
            clientToken = "wrong-tok",
            createRoom = false,
        });

        await WaitUntilAsync(() => !attackerErrors.IsEmpty);
        Assert.Contains("already active", attackerErrors.First().GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    private static HubConnection CreateConnection(Uri hubUri, HttpMessageHandler handler) =>
        new HubConnectionBuilder()
            .WithUrl(hubUri, options => options.HttpMessageHandlerFactory = _ => handler)
            .Build();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(5);
        while (!condition() && TimeProvider.System.GetUtcNow() < deadline)
        {
            var remaining = deadline - TimeProvider.System.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }
            // Wake immediately when a SignalR message arrives instead of fixed polling.
            await _messageSignal.WaitAsync(remaining);
        }

        Assert.True(condition(), "Timed out waiting for SignalR hub message.");
    }

    private sealed class HubGatewayFactory : WebApplicationFactory<GatewayEntryPoint>
    {
        private readonly string _dbName = $"hub-unit-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Messaging:Transport", "InMemory");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<CoreDbContext>>();
                services.RemoveAll<DbContextOptions<CoreDbContext>>();
                services.RemoveAll<CoreDbContext>();
                services.AddDbContext<CoreDbContext>(opts => opts.UseInMemoryDatabase(_dbName));
            });
        }
    }
}
