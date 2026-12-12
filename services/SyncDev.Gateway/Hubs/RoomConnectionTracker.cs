using System.Collections.Concurrent;

namespace SyncDev.Gateway.Hubs;

public sealed record HubConnectionSession(
    string ConnectionId,
    string RoomId,
    string ClientId,
    string Username);

public sealed class RoomConnectionTracker
{
    private readonly ConcurrentDictionary<string, HubConnectionSession> _connections = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<long>> _rateWindows = new();

    public void Track(HubConnectionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _connections[session.ConnectionId] = session;
    }

    public bool TryGet(string connectionId, out HubConnectionSession? session) =>
        _connections.TryGetValue(connectionId, out session);

    public bool TryRemove(string connectionId, out HubConnectionSession? session)
    {
        _rateWindows.TryRemove(connectionId, out _);
        return _connections.TryRemove(connectionId, out session);
    }

    public bool TryConsumeRateLimit(string connectionId, long utcNowMs, int maxPerMinute = 240)
    {
        var window = _rateWindows.GetOrAdd(connectionId, _ => new ConcurrentQueue<long>());
        var cutoff = utcNowMs - 60_000;
        while (window.TryPeek(out var oldest) && oldest < cutoff)
        {
            window.TryDequeue(out _);
        }

        if (window.Count >= maxPerMinute)
        {
            return false;
        }

        window.Enqueue(utcNowMs);
        return true;
    }

    public IReadOnlyList<HubConnectionSession> GetRoomConnections(string roomId) =>
        _connections.Values
            .Where(c => string.Equals(c.RoomId, roomId, StringComparison.Ordinal))
            .ToArray();
}
