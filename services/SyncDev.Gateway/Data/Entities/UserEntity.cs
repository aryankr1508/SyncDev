namespace SyncDev.Gateway.Data.Entities;

public sealed class UserEntity
{
    public Guid UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Provider { get; set; } = "dev";
    public string ProviderSubject { get; set; } = string.Empty;
    public bool TotpEnabled { get; set; }
    public string? TotpSecretProtected { get; set; }
    public string? RecoveryCodesHashJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<WorkspaceMemberEntity> Memberships { get; } = [];
}
