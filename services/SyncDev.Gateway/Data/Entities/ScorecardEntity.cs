namespace SyncDev.Gateway.Data.Entities;

public sealed class ScorecardEntity
{
    public Guid ScorecardId { get; set; }
    public required string RoomId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public Guid? AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public string Recommendation { get; set; } = "yes";
    public int CorrectnessScore { get; set; } = 3;
    public int ProblemSolvingScore { get; set; } = 3;
    public int CommunicationScore { get; set; } = 3;
    public int CodeQualityScore { get; set; } = 3;
    public string Summary { get; set; } = string.Empty;
    public string CitedEventIdsJson { get; set; } = "[]";
    public bool SignedOff { get; set; }
    public DateTimeOffset? SignedOffAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public RoomEntity Room { get; set; } = null!;
}
