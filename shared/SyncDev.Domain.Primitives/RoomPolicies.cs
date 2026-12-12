using System.Text.RegularExpressions;

namespace SyncDev.Domain.Primitives;

public static partial class RoomPolicies
{
    [GeneratedRegex("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeIdPattern();

    public static bool IsSafeId(string? value) =>
        !string.IsNullOrEmpty(value) && SafeIdPattern().IsMatch(value);

    public static string Normalize(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || maxLength <= 0)
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    public static bool IsEditorRole(RoomRole role) =>
        role is RoomRole.Host or RoomRole.Participant;

    public static bool IsAssignableRole(RoomRole role) =>
        role is RoomRole.Participant or RoomRole.Observer;

    public static bool CanEdit(RoomRole role, EditPolicy editPolicy) =>
        IsEditorRole(role) && (editPolicy != EditPolicy.HostOnly || role == RoomRole.Host);

    public static bool CanUseCopilotMode(RoomRole role, AiPolicy policy, CopilotMode requestedMode)
    {
        if (role == RoomRole.Host)
        {
            return true;
        }

        if (role == RoomRole.Observer)
        {
            return policy != AiPolicy.Off && requestedMode == CopilotMode.Ask;
        }

        return policy switch
        {
            AiPolicy.Off => false,
            AiPolicy.HintsOnly => requestedMode == CopilotMode.Ask,
            AiPolicy.Copilot => requestedMode is CopilotMode.Ask or CopilotMode.Edit,
            AiPolicy.Agent => true,
            _ => false,
        };
    }

    public static string SnapshotCode(string? code) =>
        code is not null && code.Length <= SessionLimits.EventCodeSnapshotMaxLength
            ? code
            : string.Empty;

    public static AiPolicy DefaultAiPolicyForMode(RoomMode mode) => mode switch
    {
        RoomMode.Interview => AiPolicy.HintsOnly,
        RoomMode.Training => AiPolicy.Copilot,
        RoomMode.Debugging => AiPolicy.Copilot,
        _ => AiPolicy.HintsOnly,
    };

    public static DateTimeOffset CreateExpiry(DateTimeOffset? utcNow = null) =>
        (utcNow ?? DateTimeOffset.UtcNow).AddDays(SessionLimits.RoomRetentionDays);

    public static string ToProtocolString(this RoomMode mode) => mode switch
    {
        RoomMode.Interview => "interview",
        RoomMode.Training => "training",
        RoomMode.Debugging => "debugging",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    public static string ToProtocolString(this RoomRole role) => role switch
    {
        RoomRole.Host => "host",
        RoomRole.Participant => "participant",
        RoomRole.Observer => "observer",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    public static string ToProtocolString(this EditPolicy policy) => policy switch
    {
        EditPolicy.Everyone => "everyone",
        EditPolicy.HostOnly => "host-only",
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, null),
    };

    public static string ToProtocolString(this AiPolicy policy) => policy switch
    {
        AiPolicy.Off => "off",
        AiPolicy.HintsOnly => "hints-only",
        AiPolicy.Copilot => "copilot",
        AiPolicy.Agent => "agent",
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, null),
    };

    public static bool TryParseRoomMode(string? value, out RoomMode mode)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "interview":
                mode = RoomMode.Interview;
                return true;
            case "training":
                mode = RoomMode.Training;
                return true;
            case "debugging":
                mode = RoomMode.Debugging;
                return true;
            default:
                mode = RoomMode.Interview;
                return false;
        }
    }

    public static bool TryParseRoomRole(string? value, out RoomRole role)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "host":
                role = RoomRole.Host;
                return true;
            case "participant":
                role = RoomRole.Participant;
                return true;
            case "observer":
                role = RoomRole.Observer;
                return true;
            default:
                role = RoomRole.Participant;
                return false;
        }
    }

    public static bool TryParseEditPolicy(string? value, out EditPolicy policy)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "everyone":
                policy = EditPolicy.Everyone;
                return true;
            case "host-only":
                policy = EditPolicy.HostOnly;
                return true;
            default:
                policy = EditPolicy.Everyone;
                return false;
        }
    }

    public static bool TryParseAiPolicy(string? value, out AiPolicy policy)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "off":
                policy = AiPolicy.Off;
                return true;
            case "hints-only":
                policy = AiPolicy.HintsOnly;
                return true;
            case "copilot":
                policy = AiPolicy.Copilot;
                return true;
            case "agent":
                policy = AiPolicy.Agent;
                return true;
            default:
                policy = AiPolicy.Copilot;
                return false;
        }
    }
}
