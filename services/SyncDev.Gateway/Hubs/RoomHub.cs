using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Services;

namespace SyncDev.Gateway.Hubs;

public sealed record JoinHubRequest(
    string? RoomId,
    string? Username,
    string? ClientId,
    string? ClientToken,
    string? HostKey,
    bool CreateRoom,
    string? Mode);

public sealed record CodeChangeHubRequest(
    string? RoomId,
    string? Code,
    string? Revision,
    string? Language,
    string? EventId);

public sealed class RoomHub : Hub
{
    public const string HubPath = "/hubs/room";

    private readonly RoomSyncService _roomSync;
    private readonly RoomConnectionTracker _tracker;
    private readonly TimeProvider _timeProvider;

    public RoomHub(
        RoomSyncService roomSync,
        RoomConnectionTracker tracker,
        TimeProvider? timeProvider = null)
    {
        _roomSync = roomSync;
        _tracker = tracker;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static string GroupName(string roomId) => $"room:{roomId}";

    private bool CheckRateLimit() =>
        _tracker.TryConsumeRateLimit(Context.ConnectionId, _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());

    public async Task JoinRoom(JoinHubRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CheckRateLimit())
        {
            await Clients.Caller.SendAsync("room-error", new { message = "Rate limit exceeded." }, Context.ConnectionAborted);
            return;
        }

        var roomId = RoomPolicies.Normalize(request.RoomId, SessionLimits.RoomIdMaxLength);
        var clientId = RoomPolicies.Normalize(request.ClientId, SessionLimits.ClientIdMaxLength);
        if (string.IsNullOrEmpty(clientId))
        {
            clientId = RoomPolicies.Normalize(Context.ConnectionId, SessionLimits.ClientIdMaxLength);
        }

        var clientToken = RoomPolicies.Normalize(request.ClientToken, SessionLimits.TokenMaxLength);
        var username = RoomPolicies.Normalize(request.Username, SessionLimits.UsernameMaxLength);
        var correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

        try
        {
            var result = await _roomSync.ExecuteActionAsync(
                new RoomSyncPostRequest
                {
                    Action = request.CreateRoom ? "create" : "join",
                    RoomId = roomId,
                    ClientId = clientId,
                    ClientToken = clientToken,
                    Username = username,
                    HostKey = request.HostKey,
                    Mode = request.Mode,
                },
                correlationId,
                Context.ConnectionAborted);

            if (result is not RoomStateDto state)
            {
                return;
            }

            // Never cache plaintext clientToken in memory; retain only authenticated clientId & room identity.
            var session = new HubConnectionSession(Context.ConnectionId, roomId, clientId, username);
            _tracker.Track(session);
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(roomId), Context.ConnectionAborted);

            if (!string.IsNullOrEmpty(state.Revision) || !string.IsNullOrEmpty(state.Code))
            {
                await Clients.Caller.SendAsync(
                    "code-change",
                    new { code = state.Code, revision = state.Revision },
                    Context.ConnectionAborted);
            }

            await Clients.Group(GroupName(roomId)).SendAsync(
                "joined",
                new { clients = state.Clients, username, socketId = clientId },
                Context.ConnectionAborted);

            await BroadcastPerMemberSessionStateAsync(roomId, Context.ConnectionAborted);
        }
        catch (RoomSyncException ex)
        {
            await Clients.Caller.SendAsync("room-error", new { message = ex.Message }, Context.ConnectionAborted);
        }
    }

    public async Task SendCodeChange(CodeChangeHubRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CheckRateLimit())
        {
            await Clients.Caller.SendAsync("room-error", new { message = "Too many code updates." }, Context.ConnectionAborted);
            return;
        }

        if (!_tracker.TryGet(Context.ConnectionId, out var session) || session is null)
        {
            await Clients.Caller.SendAsync("room-error", new { message = "Join the room before editing code." });
            return;
        }

        var correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        try
        {
            await _roomSync.ExecuteAuthenticatedHubActionAsync(
                session.RoomId,
                session.ClientId,
                new RoomSyncPostRequest
                {
                    Action = "code",
                    RoomId = session.RoomId,
                    ClientId = session.ClientId,
                    Code = request.Code,
                    Revision = request.Revision,
                    Language = request.Language,
                    EventId = request.EventId ?? request.Revision,
                },
                correlationId,
                Context.ConnectionAborted);

            // Broadcast lightweight delta directly rather than rebuilding full 80-event RoomState per keystroke.
            await Clients.OthersInGroup(GroupName(session.RoomId)).SendAsync(
                "code-change",
                new
                {
                    code = request.Code ?? string.Empty,
                    revision = request.Revision ?? string.Empty,
                    authorId = session.ClientId,
                    language = request.Language,
                },
                Context.ConnectionAborted);
        }
        catch (RoomSyncException ex)
        {
            await Clients.Caller.SendAsync("room-error", new { message = ex.Message }, Context.ConnectionAborted);
        }
    }

    public async Task SendSessionCommand(RoomSyncPostRequest command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!CheckRateLimit())
        {
            await Clients.Caller.SendAsync("room-error", new { message = "Session command rate limit exceeded." }, Context.ConnectionAborted);
            return;
        }

        if (!_tracker.TryGet(Context.ConnectionId, out var session) || session is null)
        {
            await Clients.Caller.SendAsync("room-error", new { message = "Join the room before using session controls." });
            return;
        }

        command.RoomId = session.RoomId;
        command.ClientId = session.ClientId;

        var correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        try
        {
            var result = await _roomSync.ExecuteAuthenticatedHubActionAsync(
                session.RoomId,
                session.ClientId,
                command,
                correlationId,
                Context.ConnectionAborted);

            if (string.Equals(command.Action, "restore", StringComparison.OrdinalIgnoreCase) && result is RoomStateDto restored)
            {
                await Clients.Group(GroupName(session.RoomId)).SendAsync(
                    "code-change",
                    new { code = restored.Code, revision = restored.Revision },
                    Context.ConnectionAborted);
            }

            await BroadcastPerMemberSessionStateAsync(session.RoomId, Context.ConnectionAborted);
        }
        catch (RoomSyncException ex)
        {
            await Clients.Caller.SendAsync("room-error", new { message = ex.Message }, Context.ConnectionAborted);
        }
    }

    public async Task Heartbeat()
    {
        if (!_tracker.TryGet(Context.ConnectionId, out var session) || session is null)
        {
            return;
        }

        try
        {
            await _roomSync.ExecuteAuthenticatedHubActionAsync(
                session.RoomId,
                session.ClientId,
                new RoomSyncPostRequest
                {
                    Action = "heartbeat",
                    RoomId = session.RoomId,
                    ClientId = session.ClientId,
                },
                Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"),
                Context.ConnectionAborted);
        }
        catch (RoomSyncException)
        {
            // Disconnection or auth expiration is surfaced on next command/state sync.
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (_tracker.TryRemove(Context.ConnectionId, out var session) && session is not null)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(session.RoomId));

            await Clients.Group(GroupName(session.RoomId)).SendAsync(
                "disconnected",
                new { socketId = session.ClientId, username = session.Username });

            await BroadcastPerMemberSessionStateAsync(session.RoomId, CancellationToken.None);
        }

        await base.OnDisconnectedAsync(exception);
    }

    internal async Task BroadcastPerMemberSessionStateAsync(string roomId, CancellationToken cancellationToken)
    {
        var connections = _tracker.GetRoomConnections(roomId);
        foreach (var member in connections)
        {
            try
            {
                var state = await _roomSync.GetRoomStateForMemberAsync(
                    member.RoomId,
                    member.ClientId,
                    cancellationToken);

                await Clients.Client(member.ConnectionId).SendAsync(
                    "session-state",
                    state,
                    cancellationToken);
            }
            catch (RoomSyncException)
            {
                // Skip unauthorized or departed connections safely.
            }
        }
    }
}
