namespace SyncDev.Domain.Primitives;

/// <summary>
/// Canonical session, payload, and retention limits enforced across all SyncDev services.
/// Mirrors <c>server/session-protocol.js</c> and <c>supabase/schema.sql</c>.
/// </summary>
public static class SessionLimits
{
    public const int RoomIdMaxLength = 128;
    public const int UsernameMaxLength = 32;
    public const int ClientIdMaxLength = 100;
    public const int TokenMaxLength = 256;
    public const int CodeMaxLength = 500_000;
    public const int EventCodeSnapshotMaxLength = 100_000;
    public const int ApiEventsLimit = 80;
    public const int DbEventsLimit = 120;
    public const int MaxTestsPerRoom = 40;
    public const int TestLabelMaxLength = 80;
    public const int TestStdinMaxLength = 20_000;
    public const int TestExpectedOutputMaxLength = 50_000;
    public const int RunOutputMetadataMaxLength = 5_000;
    public const int ExecutionSourceMaxLength = 100_000;
    public const int ExecutionOutputMaxLength = 50_000;
    public const int ExecutionMinTimeoutMs = 100;
    public const int ExecutionDefaultTimeoutMs = 4_000;
    public const int ExecutionMaxTimeoutMs = 10_000;
    public const int RoomRetentionDays = 7;
    public const int PresenceTtlSeconds = 30;
}
