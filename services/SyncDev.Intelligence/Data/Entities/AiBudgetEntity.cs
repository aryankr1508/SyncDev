namespace SyncDev.Intelligence.Data.Entities;

public sealed class AiBudgetEntity
{
    public required string WorkspaceId { get; set; }
    public long MonthlyTokenCap { get; set; } = 2_000_000;
    public long RoomTokenCap { get; set; } = 150_000;
    public bool EnforceHardStop { get; set; } = true;
    public bool LocalModelsOnly { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
