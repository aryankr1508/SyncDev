namespace SyncDev.Domain.Primitives;

public enum WorkspacePlan
{
    Free,
    Pro,
    Team,
    Enterprise,
    Platform,
}

public enum WorkspaceRole
{
    Owner,
    Admin,
    Member,
    Interviewer,
    Viewer,
}

public sealed record PlanQuota(
    string PlanName,
    int MaxActiveRooms,
    int MaxProblems,
    int MaxTestsPerRoom,
    bool AllowShareableReports,
    bool AllowScorecards,
    int MaxConcurrentExecutions = 2,
    int MaxDailyExecutionSeconds = 600,
    int MaxDailyAiRuns = 50,
    bool AllowByoKeys = false,
    bool AllowAnalytics = false);

public static class PlanCatalog
{
    public static WorkspacePlan ParsePlan(string? raw)
    {
        return raw?.Trim().ToLowerInvariant() switch
        {
            "pro" => WorkspacePlan.Pro,
            "team" => WorkspacePlan.Team,
            "enterprise" => WorkspacePlan.Enterprise,
            "platform" => WorkspacePlan.Platform,
            _ => WorkspacePlan.Free,
        };
    }

    public static string ToWireValue(WorkspacePlan plan) => plan switch
    {
        WorkspacePlan.Pro => "pro",
        WorkspacePlan.Team => "team",
        WorkspacePlan.Enterprise => "enterprise",
        WorkspacePlan.Platform => "platform",
        _ => "free",
    };

    public static PlanQuota GetQuota(string? rawPlan) => GetQuota(ParsePlan(rawPlan));

    public static PlanQuota GetQuota(WorkspacePlan plan) => plan switch
    {
        WorkspacePlan.Pro => new PlanQuota("pro", 25, 100, SessionLimits.MaxTestsPerRoom, true, true, 5, 3600, 300, true, true),
        WorkspacePlan.Team => new PlanQuota("team", 100, 500, SessionLimits.MaxTestsPerRoom, true, true, 15, 18000, 2000, true, true),
        WorkspacePlan.Enterprise => new PlanQuota("enterprise", 1000, 5000, SessionLimits.MaxTestsPerRoom, true, true, 50, 86400, 10000, true, true),
        WorkspacePlan.Platform => new PlanQuota("platform", 5000, 5000, SessionLimits.MaxTestsPerRoom, true, true, 100, 200000, 50000, true, true),
        _ => new PlanQuota("free", 10, 25, SessionLimits.MaxTestsPerRoom, true, true, 2, 600, 50, false, false),
    };

    public static bool CanManageWorkspace(string? role) =>
        string.Equals(role, "owner", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase);

    public static bool CanAuthorProblems(string? role) =>
        CanManageWorkspace(role)
        || string.Equals(role, "member", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "interviewer", StringComparison.OrdinalIgnoreCase);
}
