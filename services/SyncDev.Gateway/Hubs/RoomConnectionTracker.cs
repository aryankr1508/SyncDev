using System.Collections.Concurrent;

namespace SyncDev.Gateway.Hubs;

public sealed record HubConnectionSession(
    string ConnectionId,
    string RoomId,
    string ClientId,
    string ClientToken,
    string Username);

public sealed class RoomConnectionTracker
{
    private readonly ConcurrentDictionary<string, HubConnectionSession> _connections = new();

    public void Track(HubConnectionSession session) =>
        _connections[session.ConnectionId] = session;

    public bool TryGet(string connectionId, out HubConnectionSession? session) =>
        _connections.TryGetValue(connectionId, out session);

    public bool TryRemove(string connectionId, out HubConnectionSession? session) =>
        _connections.TryRemove(connectionId, out session);

    public IReadOnlyList<HubConnectionSession> GetRoomConnections(string roomId) =>
        _connections.Values
            .Where(c => string.Equals(c.RoomId, roomId, StringComparison.Ordinal))
            .ToArray();
}
