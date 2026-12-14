using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncDev.Gateway.Services;

public sealed record RoomClientDto(
    [property: JsonPropertyName("socketId")] string SocketId,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("role")] string Role);

public sealed record RoomEventDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("revision")] string Revision,
    [property: JsonPropertyName("actorId")] string ActorId,
    [property: JsonPropertyName("actorName")] string ActorName,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("metadata")] Dictionary<string, JsonElement> Metadata,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt);

public sealed record RoomTestDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("stdin")] string Stdin,
    [property: JsonPropertyName("expectedOutput")] string ExpectedOutput,
    [property: JsonPropertyName("hidden")] bool Hidden,
    [property: JsonPropertyName("createdBy")] string CreatedBy,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt);

public sealed record RoomStateDto(
    [property: JsonPropertyName("clients")] IReadOnlyList<RoomClientDto> Clients,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("revision")] string Revision,
    [property: JsonPropertyName("authorId")] string AuthorId,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("editPolicy")] string EditPolicy,
    [property: JsonPropertyName("aiPolicy")] string AiPolicy,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("currentUserRole")] string CurrentUserRole,
    [property: JsonPropertyName("events")] IReadOnlyList<RoomEventDto> Events,
    [property: JsonPropertyName("tests")] IReadOnlyList<RoomTestDto> Tests,
    [property: JsonPropertyName("hiddenTestCount")] int HiddenTestCount,
    [property: JsonPropertyName("stateVersion")] string StateVersion);

public sealed class RoomTestInput
{
    public string? Id { get; set; }
    public string? Label { get; set; }
    public string? Stdin { get; set; }
    public string? ExpectedOutput { get; set; }
    public bool Hidden { get; set; }
}

public sealed class RoomSyncPostRequest
{
    public string? Action { get; set; }
    public string? RoomId { get; set; }
    public string? ClientId { get; set; }
    public string? ClientToken { get; set; }
    public string? Username { get; set; }
    public string? HostKey { get; set; }
    public string? Mode { get; set; }
    public string? EditPolicy { get; set; }
    public string? AiPolicy { get; set; }
    public string? Language { get; set; }
    public string? Code { get; set; }
    public string? Path { get; set; }
    public string? FileContent { get; set; }
    public string? Revision { get; set; }
    public string? EventId { get; set; }
    public string? Title { get; set; }
    public string? Note { get; set; }
    public string? TargetClientId { get; set; }
    public string? Role { get; set; }
    public RoomTestInput? Test { get; set; }
    public string? TestId { get; set; }
    public string? Source { get; set; }
    public string? Status { get; set; }
    public int? ExitCode { get; set; }
    public double? Duration { get; set; }
    public string? Stdout { get; set; }
    public string? Stderr { get; set; }
    public int? Total { get; set; }
    public int? Passed { get; set; }
}
