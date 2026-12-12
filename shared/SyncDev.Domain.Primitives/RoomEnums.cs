namespace SyncDev.Domain.Primitives;

public enum RoomMode
{
    Interview,
    Training,
    Debugging,
}

public enum RoomRole
{
    Host,
    Participant,
    Observer,
}

public enum EditPolicy
{
    Everyone,
    HostOnly,
}

public enum AiPolicy
{
    Off,
    HintsOnly,
    Copilot,
    Agent,
}

public enum CopilotMode
{
    Ask,
    Edit,
    Agent,
}
