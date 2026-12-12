namespace SyncDev.Gateway.Services;

public sealed class RoomSyncException : Exception
{
    public RoomSyncException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}
