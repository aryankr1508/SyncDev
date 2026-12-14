using System.Diagnostics;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using SyncDev.Contracts.Events.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Gateway.Data;
using SyncDev.Gateway.Data.Entities;
using SyncDev.Messaging;

namespace SyncDev.Gateway.Services;

public sealed class RoomSyncService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly CoreDbContext _db;
    private readonly TimeProvider _timeProvider;

    public RoomSyncService(CoreDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<RoomStateDto> GetAuthenticatedRoomStateAsync(
        string roomId,
        string clientId,
        string clientToken,
        CancellationToken cancellationToken)
    {
        var client = await AuthenticateClientAsync(roomId, clientId, clientToken, cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    public async Task<RoomStateDto> GetRoomStateForMemberAsync(
        string roomId,
        string clientId,
        CancellationToken cancellationToken)
    {
        var client = await _db.RoomClients
            .FirstOrDefaultAsync(c => c.RoomId == roomId && c.ClientId == clientId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status401Unauthorized, "Your room session is no longer authorized.");

        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    public async Task<object> ExecuteAuthenticatedHubActionAsync(
        string roomId,
        string clientId,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var client = await _db.RoomClients
            .FirstOrDefaultAsync(c => c.RoomId == roomId && c.ClientId == clientId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status401Unauthorized, "Your room session is no longer authorized.");

        var action = RoomPolicies.Normalize(request.Action, 30);
        return await DispatchClientActionAsync(action, roomId, client, request, correlationId, cancellationToken);
    }

    public async Task<(RoomEntity Room, RoomClientEntity Client)> AuthenticateRoomMemberAsync(
        string roomId,
        string clientId,
        string clientToken,
        CancellationToken cancellationToken)
    {
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");
        var client = await AuthenticateClientAsync(roomId, clientId, clientToken, cancellationToken);
        return (room, client);
    }

    public async Task<(RoomStateDto State, int? AnchoredLine)> ApplyAiPatchAsync(
        string roomId,
        string clientId,
        string clientToken,
        string proposalId,
        IReadOnlyList<EditHunk> hunks,
        string? summary,
        string correlationId,
        CancellationToken cancellationToken,
        string? expectedCodeSha256 = null)
    {
        var (room, client) = await AuthenticateRoomMemberAsync(roomId, clientId, clientToken, cancellationToken);
        if (!CanClientEdit(client.Role, room.EditPolicy))
        {
            throw new RoomSyncException(StatusCodes.Status403Forbidden, "Your role cannot modify code in this room.");
        }

        if (hunks.Count == 0)
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "At least one edit hunk is required.");
        }

        var prePatchCode = room.Code;
        var applyResult = SnippetAnchor.TryApplyHunks(prePatchCode, hunks);
        if (!applyResult.Applied)
        {
            throw new RoomSyncException(
                StatusCodes.Status409Conflict,
                applyResult.Error ?? "Proposal is stale and could not be anchored.");
        }

        if (applyResult.UpdatedCode.Length > SessionLimits.CodeMaxLength)
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "Patched code exceeds maximum allowed length.");
        }

        // If expected hash provided, validate BEFORE saving
        if (!string.IsNullOrEmpty(expectedCodeSha256))
        {
            var actualSha256 = ComputeSha256(applyResult.UpdatedCode);
            if (!string.Equals(actualSha256, expectedCodeSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new RoomSyncException(
                    StatusCodes.Status409Conflict,
                    "Room code has changed since verification; proposal is stale.");
            }
        }

        var now = _timeProvider.GetUtcNow();
        var nextRevision = $"ai-{now.ToUnixTimeMilliseconds()}-{Guid.NewGuid().ToString("N")[..6]}";
        room.Code = applyResult.UpdatedCode;
        room.Revision = nextRevision;
        room.AuthorId = client.ClientId;
        room.UpdatedAt = now;
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);

        await AppendEventWithOutboxAsync(
            room,
            "ai-patch",
            nextRevision,
            client,
            RoomPolicies.SnapshotCode(prePatchCode),
            new
            {
                proposalId,
                hunkCount = hunks.Count,
                anchoredLine = applyResult.AnchoredStartLine,
                summary = Truncate(summary, 300),
            },
            $"ai-{proposalId}-{nextRevision}",
            correlationId,
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        var state = await BuildRoomStateAsync(roomId, client, cancellationToken);
        return (state, applyResult.AnchoredStartLine);
    }

    public static string ComputeSha256(string input)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(input);
        var hash = System.Security.Cryptography.SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<object> ExecuteActionAsync(
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var action = RoomPolicies.Normalize(request.Action, 30);
        var roomId = RoomPolicies.Normalize(request.RoomId, SessionLimits.RoomIdMaxLength);
        var clientId = RoomPolicies.Normalize(request.ClientId, SessionLimits.ClientIdMaxLength);
        var clientToken = RoomPolicies.Normalize(request.ClientToken, SessionLimits.TokenMaxLength);

        if (string.IsNullOrEmpty(roomId)
            || string.IsNullOrEmpty(clientId)
            || string.IsNullOrEmpty(clientToken)
            || !RoomPolicies.IsSafeId(roomId)
            || !RoomPolicies.IsSafeId(clientId))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "Room ID, client ID, and session token are required.");
        }

        if (action is "create" or "join")
        {
            var username = RoomPolicies.Normalize(request.Username, SessionLimits.UsernameMaxLength);
            if (string.IsNullOrEmpty(username))
            {
                throw new RoomSyncException(StatusCodes.Status400BadRequest, "Username is required.");
            }

            var hostKey = RoomPolicies.Normalize(request.HostKey, SessionLimits.TokenMaxLength);
            var client = action == "create"
                ? await CreateRoomAsync(roomId, clientId, username, clientToken, hostKey, request.Mode, correlationId, cancellationToken)
                : await JoinRoomAsync(roomId, clientId, username, clientToken, hostKey, cancellationToken);

            return await BuildRoomStateAsync(roomId, client, cancellationToken);
        }

        var authenticatedClient = await AuthenticateClientAsync(roomId, clientId, clientToken, cancellationToken);
        return await DispatchClientActionAsync(action, roomId, authenticatedClient, request, correlationId, cancellationToken);
    }

    private async Task<object> DispatchClientActionAsync(
        string action,
        string roomId,
        RoomClientEntity authenticatedClient,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (string.Equals(action, "test-run", StringComparison.Ordinal))
        {
            throw new RoomSyncException(
                StatusCodes.Status403Forbidden,
                "Test suite evaluations must be executed by the server via POST /api/rooms/{roomId}/evaluate.");
        }

        return action switch
        {
            "heartbeat" => await HeartbeatAsync(authenticatedClient, cancellationToken),
            "code" => await UpdateCodeAsync(roomId, authenticatedClient, request, correlationId, cancellationToken),
            "checkpoint" => await CreateCheckpointAsync(roomId, authenticatedClient, request, correlationId, cancellationToken),
            "save-file" => await SaveFileAsync(roomId, authenticatedClient, request, correlationId, cancellationToken),
            "delete-file" => await DeleteFileAsync(roomId, authenticatedClient, request, correlationId, cancellationToken),
            "list-files" => await ListFilesAsync(roomId, cancellationToken),
            "get-file" => await GetFileAsync(roomId, request, cancellationToken),
            "restore" => await RestoreSnapshotAsync(roomId, authenticatedClient, request, correlationId, cancellationToken),
            "settings" => await UpdateSettingsAsync(roomId, authenticatedClient, request, correlationId, cancellationToken),
            "role" => await UpdateRoleAsync(roomId, authenticatedClient, request, correlationId, cancellationToken),
            "test-upsert" => await UpsertTestAsync(roomId, authenticatedClient, request, cancellationToken),
            "test-delete" => await DeleteTestAsync(roomId, authenticatedClient, request, cancellationToken),
            "run" => await RecordRunAsync(roomId, authenticatedClient, "run", request, correlationId, cancellationToken),
            "leave" => await LeaveRoomAsync(roomId, authenticatedClient, cancellationToken),
            _ => throw new RoomSyncException(StatusCodes.Status400BadRequest, "Unknown room action."),
        };
    }

    private async Task<RoomEntity?> GetActiveRoomAsync(string roomId, CancellationToken cancellationToken)
    {
        var room = await _db.Rooms.FirstOrDefaultAsync(r => r.RoomId == roomId, cancellationToken);
        if (room is null)
        {
            return null;
        }

        if (room.ExpiresAt < _timeProvider.GetUtcNow())
        {
            _db.Rooms.Remove(room);
            await _db.SaveChangesAsync(cancellationToken);
            return null;
        }

        return room;
    }

    private async Task<RoomClientEntity> AuthenticateClientAsync(
        string roomId,
        string clientId,
        string clientToken,
        CancellationToken cancellationToken)
    {
        var client = await _db.RoomClients
            .FirstOrDefaultAsync(c => c.RoomId == roomId && c.ClientId == clientId, cancellationToken);

        if (client is null || !SecretHasher.FixedTimeEquals(clientToken, client.TokenHash))
        {
            throw new RoomSyncException(StatusCodes.Status401Unauthorized, "Your room session is no longer authorized.");
        }

        return client;
    }

    private async Task<RoomClientEntity> CreateRoomAsync(
        string roomId,
        string clientId,
        string username,
        string clientToken,
        string hostKey,
        string? rawMode,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(hostKey))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "A host credential is required to create a room.");
        }

        var now = _timeProvider.GetUtcNow();
        var existing = await GetActiveRoomAsync(roomId, cancellationToken);
        if (existing is not null && !SecretHasher.FixedTimeEquals(hostKey, existing.HostKeyHash))
        {
            throw new RoomSyncException(StatusCodes.Status409Conflict, "A room with this ID already exists.");
        }

        var parsedMode = RoomPolicies.TryParseRoomMode(rawMode, out var modeValue)
            ? modeValue
            : RoomMode.Interview;
        var mode = parsedMode.ToProtocolString();
        var defaultAiPolicy = RoomPolicies.DefaultAiPolicyForMode(parsedMode).ToProtocolString();

        var isNew = existing is null;
        if (existing is null)
        {
            existing = new RoomEntity
            {
                RoomId = roomId,
                HostKeyHash = SecretHasher.Hash(hostKey),
                Mode = mode,
                AiPolicy = defaultAiPolicy,
                CreatedAt = now,
                ExpiresAt = RoomPolicies.CreateExpiry(now),
                UpdatedAt = now,
            };
            _db.Rooms.Add(existing);
        }
        else
        {
            existing.ExpiresAt = RoomPolicies.CreateExpiry(now);
            existing.UpdatedAt = now;
        }

        var host = await UpsertClientSafelyAsync(
            roomId,
            clientId,
            username,
            RoomRole.Host.ToProtocolString(),
            hasValidHostKey: true,
            clientToken,
            now,
            cancellationToken);

        if (isNew)
        {
            await AppendEventWithOutboxAsync(
                existing,
                eventType: "settings",
                revision: string.Empty,
                actor: host,
                codeSnapshot: string.Empty,
                metadata: new { action = "created", mode = existing.Mode, aiPolicy = existing.AiPolicy },
                explicitEventId: null,
                correlationId: correlationId,
                cancellationToken: cancellationToken);
        }

        await _db.SaveChangesAsync(cancellationToken);
        return host;
    }

    private async Task<RoomClientEntity> JoinRoomAsync(
        string roomId,
        string clientId,
        string username,
        string clientToken,
        string hostKey,
        CancellationToken cancellationToken)
    {
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "Room not found. Ask the host to create it before joining.");

        var hasValidHostKey = !string.IsNullOrEmpty(hostKey) && SecretHasher.FixedTimeEquals(hostKey, room.HostKeyHash);
        var defaultRole = hasValidHostKey
            ? RoomRole.Host.ToProtocolString()
            : RoomRole.Participant.ToProtocolString();

        var now = _timeProvider.GetUtcNow();
        var client = await UpsertClientSafelyAsync(
            roomId,
            clientId,
            username,
            defaultRole,
            hasValidHostKey,
            clientToken,
            now,
            cancellationToken);

        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken);
        return client;
    }

    private async Task<RoomClientEntity> UpsertClientSafelyAsync(
        string roomId,
        string clientId,
        string username,
        string requestedRole,
        bool hasValidHostKey,
        string clientToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var staleCutoff = now.AddSeconds(-SessionLimits.PresenceTtlSeconds);
        var client = await _db.RoomClients
            .FirstOrDefaultAsync(c => c.RoomId == roomId && c.ClientId == clientId, cancellationToken);

        if (client is null)
        {
            client = new RoomClientEntity
            {
                RoomId = roomId,
                ClientId = clientId,
                Username = username,
                Role = requestedRole,
                TokenHash = SecretHasher.Hash(clientToken),
                SeenAt = now,
            };
            _db.RoomClients.Add(client);
            return client;
        }

        var isActive = client.SeenAt >= staleCutoff;
        var tokenMatches = SecretHasher.FixedTimeEquals(clientToken, client.TokenHash);

        // Prevent active session takeover/impersonation via visible clientId.
        if (isActive && !tokenMatches)
        {
            throw new RoomSyncException(
                StatusCodes.Status409Conflict,
                "This client ID is already active in the room.");
        }

        // Preserve existing role on authenticated reconnect (including host, preventing self-demotion)
        // unless promoted by a valid hostKey or replacing an expired/stale client slot.
        if (isActive && tokenMatches)
        {
            client.Role = hasValidHostKey || string.Equals(client.Role, RoomRole.Host.ToProtocolString(), StringComparison.Ordinal)
                ? RoomRole.Host.ToProtocolString()
                : client.Role;
        }
        else
        {
            client.Role = requestedRole;
            client.TokenHash = SecretHasher.Hash(clientToken);
        }

        client.Username = username;
        client.SeenAt = now;
        return client;
    }

    private async Task<object> HeartbeatAsync(RoomClientEntity client, CancellationToken cancellationToken)
    {
        client.SeenAt = _timeProvider.GetUtcNow();
        await _db.SaveChangesAsync(cancellationToken);
        return new { ok = true };
    }

    private async Task<object> UpdateCodeAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        if (!CanClientEdit(client.Role, room.EditPolicy))
        {
            throw new RoomSyncException(StatusCodes.Status403Forbidden, "The host has made this room read-only for you.");
        }

        if (request.Code is null || request.Code.Length > SessionLimits.CodeMaxLength)
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "Code payload is invalid or too large.");
        }

        var now = _timeProvider.GetUtcNow();
        var revision = RoomPolicies.Normalize(request.Revision, 160);
        if (string.IsNullOrEmpty(revision))
        {
            revision = Guid.NewGuid().ToString();
        }

        var language = RoomPolicies.Normalize(request.Language, 40);
        if (!string.IsNullOrEmpty(language))
        {
            room.Language = language;
        }

        room.Code = request.Code;
        room.Revision = revision;
        room.AuthorId = client.ClientId;
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        var eventId = string.IsNullOrEmpty(request.EventId) ? revision : request.EventId;
        await AppendEventWithOutboxAsync(
            room,
            eventType: "code",
            revision: revision,
            actor: client,
            codeSnapshot: RoomPolicies.SnapshotCode(request.Code),
            metadata: new { },
            explicitEventId: eventId,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return new { ok = true, revision };
    }

    public const int MaxFilesPerRoom = 20;
    public const int MaxFileContentLength = 100_000;
    public const int MaxFilePathLength = 260;

    private static readonly System.Text.RegularExpressions.Regex SafeFilePath = new(
        @"^[A-Za-z0-9_][A-Za-z0-9_.\-]*(/[A-Za-z0-9_][A-Za-z0-9_.\-]*)*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    public static bool IsSafeFilePath(string? path) =>
        !string.IsNullOrEmpty(path)
        && path.Length <= MaxFilePathLength
        && !path.Contains("..", StringComparison.Ordinal)
        && SafeFilePath.IsMatch(path);

    private async Task<object> SaveFileAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        if (!CanClientEdit(client.Role, room.EditPolicy))
        {
            throw new RoomSyncException(StatusCodes.Status403Forbidden, "The host has made this room read-only for you.");
        }

        var path = request.Path?.Trim();
        if (!IsSafeFilePath(path))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "File path is invalid.");
        }

        if (request.FileContent is null || request.FileContent.Length > MaxFileContentLength)
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "File content is invalid or too large.");
        }

        var now = _timeProvider.GetUtcNow();
        var language = RoomPolicies.Normalize(request.Language, 40);
        if (string.IsNullOrEmpty(language))
        {
            language = "plaintext";
        }

        var file = await _db.RoomFiles.FirstOrDefaultAsync(f => f.RoomId == roomId && f.Path == path, cancellationToken);
        if (file is null)
        {
            var count = await _db.RoomFiles.CountAsync(f => f.RoomId == roomId, cancellationToken);
            if (count >= MaxFilesPerRoom)
            {
                throw new RoomSyncException(StatusCodes.Status400BadRequest, "This room has reached the maximum number of files.");
            }

            file = new RoomFileEntity
            {
                RoomFileId = Guid.NewGuid(),
                RoomId = roomId,
                Path = path!,
                Content = request.FileContent,
                Language = language,
                UpdatedAt = now,
            };
            _db.RoomFiles.Add(file);
        }
        else
        {
            file.Content = request.FileContent;
            file.Language = language;
            file.UpdatedAt = now;
        }

        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        var revision = Guid.NewGuid().ToString();
        await AppendEventWithOutboxAsync(
            room,
            eventType: "file-save",
            revision: revision,
            actor: client,
            codeSnapshot: RoomPolicies.SnapshotCode(room.Code),
            metadata: new { path },
            explicitEventId: revision,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return new { ok = true, path, updatedAt = now };
    }

    private async Task<object> DeleteFileAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        if (!CanClientEdit(client.Role, room.EditPolicy))
        {
            throw new RoomSyncException(StatusCodes.Status403Forbidden, "The host has made this room read-only for you.");
        }

        var path = request.Path?.Trim();
        if (!IsSafeFilePath(path))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "File path is invalid.");
        }

        var file = await _db.RoomFiles.FirstOrDefaultAsync(f => f.RoomId == roomId && f.Path == path, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "File was not found.");

        _db.RoomFiles.Remove(file);
        var now = _timeProvider.GetUtcNow();
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        var revision = Guid.NewGuid().ToString();
        await AppendEventWithOutboxAsync(
            room,
            eventType: "file-delete",
            revision: revision,
            actor: client,
            codeSnapshot: RoomPolicies.SnapshotCode(room.Code),
            metadata: new { path },
            explicitEventId: revision,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return new { ok = true, path };
    }

    private async Task<object> ListFilesAsync(string roomId, CancellationToken cancellationToken)
    {
        _ = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        var files = await _db.RoomFiles
            .AsNoTracking()
            .Where(f => f.RoomId == roomId)
            .OrderBy(f => f.Path)
            .Select(f => new { path = f.Path, language = f.Language, updatedAt = f.UpdatedAt })
            .ToListAsync(cancellationToken);
        return new { ok = true, files };
    }

    private async Task<object> GetFileAsync(string roomId, RoomSyncPostRequest request, CancellationToken cancellationToken)
    {
        var path = request.Path?.Trim();
        if (!IsSafeFilePath(path))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "File path is invalid.");
        }

        var file = await _db.RoomFiles.AsNoTracking()
            .FirstOrDefaultAsync(f => f.RoomId == roomId && f.Path == path, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "File was not found.");
        return new { ok = true, path = file.Path, language = file.Language, content = file.Content, updatedAt = file.UpdatedAt };
    }

    private async Task<RoomStateDto> CreateCheckpointAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        RequireRole(client, RoomRole.Host, RoomRole.Participant);
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        var title = RoomPolicies.Normalize(request.Title, 80);
        if (string.IsNullOrEmpty(title))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "Checkpoint title is required.");
        }

        var now = _timeProvider.GetUtcNow();
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        await AppendEventWithOutboxAsync(
            room,
            eventType: "checkpoint",
            revision: room.Revision,
            actor: client,
            codeSnapshot: RoomPolicies.SnapshotCode(room.Code),
            metadata: new
            {
                title,
                note = RoomPolicies.Normalize(request.Note, 500),
            },
            explicitEventId: request.EventId,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    private async Task<RoomStateDto> RestoreSnapshotAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        RequireRole(client, RoomRole.Host);
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        var targetEventId = RoomPolicies.Normalize(request.EventId, 160);
        var target = await _db.RoomEvents
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.RoomId == roomId && e.EventId == targetEventId, cancellationToken);

        if (target is null)
        {
            throw new RoomSyncException(StatusCodes.Status404NotFound, "Replay snapshot was not found.");
        }

        if (target.EventType is not ("code" or "checkpoint" or "restore" or "ai-patch")
            || (target.EventType != "code" && string.IsNullOrEmpty(target.Code)))
        {
            throw new RoomSyncException(
                StatusCodes.Status400BadRequest,
                "Selected event does not contain a restorable code snapshot.");
        }

        var now = _timeProvider.GetUtcNow();
        var revision = Guid.NewGuid().ToString();
        room.Code = target.Code;
        room.Revision = revision;
        room.AuthorId = client.ClientId;
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        await AppendEventWithOutboxAsync(
            room,
            eventType: "restore",
            revision: revision,
            actor: client,
            codeSnapshot: RoomPolicies.SnapshotCode(target.Code),
            metadata: new
            {
                sourceEventId = target.EventId,
                restoredRevision = target.Revision,
            },
            explicitEventId: null,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    private async Task<RoomStateDto> UpdateSettingsAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        RequireRole(client, RoomRole.Host);
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        if (RoomPolicies.TryParseRoomMode(request.Mode, out var mode))
        {
            room.Mode = mode.ToProtocolString();
        }

        if (RoomPolicies.TryParseEditPolicy(request.EditPolicy, out var editPolicy))
        {
            room.EditPolicy = editPolicy.ToProtocolString();
        }

        if (RoomPolicies.TryParseAiPolicy(request.AiPolicy, out var aiPolicy))
        {
            room.AiPolicy = aiPolicy.ToProtocolString();
        }

        var language = RoomPolicies.Normalize(request.Language, 40);
        if (!string.IsNullOrEmpty(language))
        {
            room.Language = language;
        }

        var now = _timeProvider.GetUtcNow();
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        await AppendEventWithOutboxAsync(
            room,
            eventType: "settings",
            revision: room.Revision,
            actor: client,
            codeSnapshot: string.Empty,
            metadata: new
            {
                mode = room.Mode,
                editPolicy = room.EditPolicy,
                aiPolicy = room.AiPolicy,
                language = room.Language,
            },
            explicitEventId: null,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    private async Task<RoomStateDto> UpdateRoleAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        RequireRole(client, RoomRole.Host);
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        var targetClientId = RoomPolicies.Normalize(request.TargetClientId, SessionLimits.ClientIdMaxLength);
        if (string.IsNullOrEmpty(targetClientId)
            || !RoomPolicies.TryParseRoomRole(request.Role, out var parsedRole)
            || !RoomPolicies.IsAssignableRole(parsedRole))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "A valid participant role is required.");
        }

        var target = await _db.RoomClients
            .FirstOrDefaultAsync(c => c.RoomId == roomId && c.ClientId == targetClientId, cancellationToken);

        if (target is null || string.Equals(target.Role, RoomRole.Host.ToProtocolString(), StringComparison.Ordinal))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "The host role cannot be reassigned here.");
        }

        target.Role = parsedRole.ToProtocolString();
        var now = _timeProvider.GetUtcNow();
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        await AppendEventWithOutboxAsync(
            room,
            eventType: "role",
            revision: room.Revision,
            actor: client,
            codeSnapshot: string.Empty,
            metadata: new { username = target.Username, role = target.Role },
            explicitEventId: null,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    private async Task<RoomStateDto> UpsertTestAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        CancellationToken cancellationToken)
    {
        RequireRole(client, RoomRole.Host);
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        var testInput = request.Test ?? new RoomTestInput();
        var testId = RoomPolicies.Normalize(testInput.Id, 160);
        if (string.IsNullOrEmpty(testId))
        {
            testId = Guid.NewGuid().ToString();
        }

        var label = RoomPolicies.Normalize(testInput.Label, SessionLimits.TestLabelMaxLength);
        if (string.IsNullOrEmpty(label))
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "Test label is required.");
        }

        var existing = await _db.RoomTests
            .FirstOrDefaultAsync(t => t.RoomId == roomId && t.TestId == testId, cancellationToken);

        if (existing is null)
        {
            var currentCount = await _db.RoomTests.CountAsync(t => t.RoomId == roomId, cancellationToken);
            if (currentCount >= SessionLimits.MaxTestsPerRoom)
            {
                throw new RoomSyncException(
                    StatusCodes.Status409Conflict,
                    $"A room can contain up to {SessionLimits.MaxTestsPerRoom} evaluation cases.");
            }

            existing = new RoomTestEntity
            {
                RoomId = roomId,
                TestId = testId,
                Label = label,
                Stdin = Truncate(testInput.Stdin, SessionLimits.TestStdinMaxLength),
                ExpectedOutput = Truncate(testInput.ExpectedOutput, SessionLimits.TestExpectedOutputMaxLength),
                IsHidden = testInput.Hidden,
                CreatedBy = client.ClientId,
                CreatedAt = _timeProvider.GetUtcNow(),
            };
            _db.RoomTests.Add(existing);
        }
        else
        {
            existing.Label = label;
            existing.Stdin = Truncate(testInput.Stdin, SessionLimits.TestStdinMaxLength);
            existing.ExpectedOutput = Truncate(testInput.ExpectedOutput, SessionLimits.TestExpectedOutputMaxLength);
            existing.IsHidden = testInput.Hidden;
            existing.CreatedBy = client.ClientId;
        }

        var now = _timeProvider.GetUtcNow();
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    private async Task<RoomStateDto> DeleteTestAsync(
        string roomId,
        RoomClientEntity client,
        RoomSyncPostRequest request,
        CancellationToken cancellationToken)
    {
        RequireRole(client, RoomRole.Host);
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        var testId = RoomPolicies.Normalize(request.TestId, 160);
        var existing = await _db.RoomTests
            .FirstOrDefaultAsync(t => t.RoomId == roomId && t.TestId == testId, cancellationToken);

        if (existing is not null)
        {
            _db.RoomTests.Remove(existing);
        }

        var now = _timeProvider.GetUtcNow();
        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    private async Task<RoomStateDto> RecordRunAsync(
        string roomId,
        RoomClientEntity client,
        string action,
        RoomSyncPostRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        RequireRole(client, RoomRole.Host, RoomRole.Participant);
        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        if (request.Source is not null && request.Source.Length > SessionLimits.CodeMaxLength)
        {
            throw new RoomSyncException(StatusCodes.Status400BadRequest, "Code payload is invalid or too large.");
        }

        var canEditRoom = CanClientEdit(client.Role, room.EditPolicy);
        if (request.Source is not null
            && !string.Equals(request.Source, room.Code, StringComparison.Ordinal)
            && !canEditRoom)
        {
            throw new RoomSyncException(StatusCodes.Status403Forbidden, "The host has made this room read-only for you.");
        }

        var source = request.Source is not null && canEditRoom ? request.Source : room.Code;

        var revision = RoomPolicies.Normalize(request.Revision, 160);
        if (string.IsNullOrEmpty(revision))
        {
            revision = room.Revision;
        }

        var language = RoomPolicies.Normalize(request.Language, 40);
        if (string.IsNullOrEmpty(language))
        {
            language = room.Language;
        }

        var now = _timeProvider.GetUtcNow();
        if (canEditRoom
            && (!string.Equals(source, room.Code, StringComparison.Ordinal)
                || !string.Equals(revision, room.Revision, StringComparison.Ordinal)))
        {
            room.Code = source;
            room.Revision = revision;
            room.AuthorId = client.ClientId;
            room.Language = language;
        }

        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        var metadata = new
        {
            language,
            status = RoomPolicies.Normalize(request.Status, 20),
            exitCode = request.ExitCode,
            duration = request.Duration is { } d && double.IsFinite(d) ? Math.Max(0, d) : (double?)null,
            stdout = Truncate(request.Stdout, SessionLimits.RunOutputMetadataMaxLength),
            stderr = Truncate(request.Stderr, SessionLimits.RunOutputMetadataMaxLength),
        };

        await AppendEventWithOutboxAsync(
            room,
            eventType: action,
            revision: revision,
            actor: client,
            codeSnapshot: RoomPolicies.SnapshotCode(source),
            metadata: metadata,
            explicitEventId: request.EventId,
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    public async Task<RoomStateDto> RecordVerifiedEvaluationAsync(
        string roomId,
        string clientId,
        string clientToken,
        string? requestSource,
        string language,
        string revision,
        string evaluationId,
        string codeSha256,
        string testsSha256,
        int visiblePassed,
        int visibleTotal,
        int hiddenPassed,
        int hiddenTotal,
        int passedCount,
        int totalCount,
        long durationMs,
        string summaryStdout,
        string? explicitEventId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var (room, client) = await AuthenticateRoomMemberAsync(roomId, clientId, clientToken, cancellationToken);
        RequireRole(client, RoomRole.Host, RoomRole.Participant);

        var canEditRoom = CanClientEdit(client.Role, room.EditPolicy);
        if (requestSource is not null
            && !string.Equals(requestSource, room.Code, StringComparison.Ordinal)
            && !canEditRoom)
        {
            throw new RoomSyncException(StatusCodes.Status403Forbidden, "The host has made this room read-only for you.");
        }

        var source = requestSource is not null && canEditRoom ? requestSource : room.Code;
        var effectiveRevision = string.IsNullOrEmpty(revision) ? room.Revision : revision;
        var effectiveLanguage = string.IsNullOrEmpty(language) ? room.Language : language;
        var now = _timeProvider.GetUtcNow();

        if (canEditRoom
            && (!string.Equals(source, room.Code, StringComparison.Ordinal)
                || !string.Equals(effectiveRevision, room.Revision, StringComparison.Ordinal)))
        {
            room.Code = source;
            room.Revision = effectiveRevision;
            room.AuthorId = client.ClientId;
            room.Language = effectiveLanguage;
        }

        room.ExpiresAt = RoomPolicies.CreateExpiry(now);
        room.UpdatedAt = now;

        var passedAll = passedCount == totalCount;
        var metadata = new
        {
            language = effectiveLanguage,
            status = passedAll ? "success" : "error",
            exitCode = passedAll ? 0 : 1,
            duration = (double)Math.Max(0, durationMs),
            stdout = Truncate(summaryStdout, SessionLimits.RunOutputMetadataMaxLength),
            stderr = string.Empty,
            total = Math.Max(0, totalCount),
            passed = Math.Max(0, passedCount),
            totalCount = Math.Max(0, totalCount),
            passedCount = Math.Max(0, passedCount),
            visiblePassed,
            visibleTotal,
            hiddenPassed,
            hiddenTotal,
            verified = true,
            evaluationId,
            codeSha256,
            testsSha256,
        };

        await AppendEventWithOutboxAsync(
            room,
            eventType: "test-run",
            revision: effectiveRevision,
            actor: client,
            codeSnapshot: RoomPolicies.SnapshotCode(source),
            metadata: metadata,
            explicitEventId: explicitEventId ?? $"eval-{evaluationId}",
            correlationId: correlationId,
            cancellationToken: cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return await BuildRoomStateAsync(roomId, client, cancellationToken);
    }

    private async Task<object> LeaveRoomAsync(
        string roomId,
        RoomClientEntity client,
        CancellationToken cancellationToken)
    {
        _db.RoomClients.Remove(client);
        var room = await _db.Rooms.FirstOrDefaultAsync(r => r.RoomId == roomId, cancellationToken);
        if (room is not null)
        {
            var now = _timeProvider.GetUtcNow();
            room.ExpiresAt = RoomPolicies.CreateExpiry(now);
            room.UpdatedAt = now;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return new { ok = true };
    }

    private async Task<RoomStateDto> BuildRoomStateAsync(
        string roomId,
        RoomClientEntity currentClient,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var staleCutoff = now.AddSeconds(-SessionLimits.PresenceTtlSeconds);

        var staleClients = await _db.RoomClients
            .Where(c => c.RoomId == roomId && c.SeenAt < staleCutoff)
            .ToListAsync(cancellationToken);

        if (staleClients.Count > 0)
        {
            _db.RoomClients.RemoveRange(staleClients);
            await _db.SaveChangesAsync(cancellationToken);
        }

        var room = await GetActiveRoomAsync(roomId, cancellationToken)
            ?? throw new RoomSyncException(StatusCodes.Status404NotFound, "This room does not exist or has expired.");

        var clients = await _db.RoomClients
            .AsNoTracking()
            .Where(c => c.RoomId == roomId)
            .OrderBy(c => c.SeenAt)
            .Select(c => new RoomClientDto(c.ClientId, c.Username, c.Role))
            .ToListAsync(cancellationToken);

        var latestEventsDesc = await _db.RoomEvents
            .AsNoTracking()
            .Where(e => e.RoomId == roomId)
            .OrderByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.EventId)
            .Take(SessionLimits.ApiEventsLimit)
            .ToListAsync(cancellationToken);

        var isHost = string.Equals(currentClient.Role, RoomRole.Host.ToProtocolString(), StringComparison.Ordinal);

        latestEventsDesc.Reverse();
        var orderedEvents = latestEventsDesc
            .Select(e =>
            {
                var meta = ParseMetadata(e.MetadataJson);
                if (!isHost)
                {
                    meta.Remove("testsSha256");
                }

                return new RoomEventDto(
                    e.EventId,
                    e.EventType,
                    e.Revision,
                    e.ActorId,
                    e.ActorName,
                    e.Code,
                    meta,
                    e.CreatedAt);
            })
            .ToList();

        var allTests = await _db.RoomTests
            .AsNoTracking()
            .Where(t => t.RoomId == roomId)
            .OrderBy(t => t.CreatedAt)
            .Take(SessionLimits.MaxTestsPerRoom)
            .ToListAsync(cancellationToken);

        var visibleTests = allTests
            .Where(t => isHost || !t.IsHidden)
            .Select(t => new RoomTestDto(
                t.TestId,
                t.Label,
                t.Stdin,
                t.ExpectedOutput,
                t.IsHidden,
                t.CreatedBy,
                t.CreatedAt))
            .ToList();

        var hiddenTestCount = allTests.Count(t => t.IsHidden);
        var latestEventId = orderedEvents.Count > 0 ? orderedEvents[^1].Id : string.Empty;
        var clientVersion = string.Join('|', clients.Select(c => $"{c.SocketId}:{c.Role}"));
        var testVersion = string.Join('|', visibleTests.Select(t => t.Id));
        var stateVersion = $"{room.UpdatedAt:O}:{latestEventId}:{clientVersion}:{testVersion}";

        return new RoomStateDto(
            clients,
            room.Code,
            room.Revision,
            room.AuthorId,
            room.Mode,
            room.EditPolicy,
            room.AiPolicy,
            room.Language,
            room.CreatedAt,
            room.ExpiresAt,
            currentClient.Role,
            orderedEvents,
            visibleTests,
            hiddenTestCount,
            stateVersion);
    }

    private async Task AppendEventWithOutboxAsync(
        RoomEntity room,
        string eventType,
        string revision,
        RoomClientEntity actor,
        string codeSnapshot,
        object metadata,
        string? explicitEventId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var eventId = RoomPolicies.Normalize(explicitEventId, 160);
        if (string.IsNullOrEmpty(eventId))
        {
            eventId = Guid.NewGuid().ToString();
        }

        // Uniqueness is scoped per room so client-generated eventIds in one room never collide with another room.
        var alreadyExists = await _db.RoomEvents
            .AsNoTracking()
            .AnyAsync(e => e.RoomId == room.RoomId && e.EventId == eventId, cancellationToken);

        if (alreadyExists)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var normalizedRevision = RoomPolicies.Normalize(revision, 160);

        _db.RoomEvents.Add(new RoomEventEntity
        {
            EventId = eventId,
            RoomId = room.RoomId,
            EventType = eventType,
            Revision = normalizedRevision,
            ActorId = actor.ClientId,
            ActorName = actor.Username,
            Code = codeSnapshot,
            MetadataJson = JsonSerializer.Serialize(metadata, JsonOptions),
            CreatedAt = now,
        });

        // If running on non-Npgsql (e.g. InMemory test provider), prune excess events in-app;
        // on PostgreSQL the core.prune_syncdev_room_events() trigger enforces the 120-event cap.
        if (_db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true)
        {
            var overflow = await _db.RoomEvents
                .Where(e => e.RoomId == room.RoomId)
                .OrderByDescending(e => e.CreatedAt)
                .ThenByDescending(e => e.EventId)
                .Skip(SessionLimits.DbEventsLimit - 1)
                .ToListAsync(cancellationToken);

            if (overflow.Count > 0)
            {
                _db.RoomEvents.RemoveRange(overflow);
            }
        }

        var outboxMessageId = Guid.NewGuid().ToString("N");
        var envelope = new EventEnvelopeV1
        {
            MessageId = outboxMessageId,
            RoomId = room.RoomId,
            EventType = $"syncdev.room.{eventType}.v1",
            SchemaVersion = 1,
            CorrelationId = correlationId,
            TraceParent = Activity.Current?.Id ?? string.Empty,
            OccurredAtUnixMs = now.ToUnixTimeMilliseconds(),
            RoomEvent = new RoomEventV1
            {
                EventId = eventId,
                RoomId = room.RoomId,
                Kind = eventType,
                Revision = normalizedRevision,
                ActorId = actor.ClientId,
                ActorName = actor.Username,
                Language = room.Language,
                Mode = room.Mode,
            },
        };

        _db.OutboxMessages.Add(new OutboxMessageEntity
        {
            MessageId = outboxMessageId,
            Topic = TopicNames.RoomEventsV1,
            PartitionKey = room.RoomId,
            Payload = envelope.ToByteArray(),
            CorrelationId = correlationId,
            TraceParent = envelope.TraceParent,
            CreatedAtUtc = now,
        });
    }

    private static void RequireRole(RoomClientEntity client, params RoomRole[] allowedRoles)
    {
        if (!RoomPolicies.TryParseRoomRole(client.Role, out var parsed) || !allowedRoles.Contains(parsed))
        {
            throw new RoomSyncException(StatusCodes.Status403Forbidden, "Your room role does not allow this action.");
        }
    }

    public static bool CanClientEdit(string rawRole, string rawEditPolicy)
    {
        if (!RoomPolicies.TryParseRoomRole(rawRole, out var role))
        {
            return false;
        }

        var editPolicy = RoomPolicies.TryParseEditPolicy(rawEditPolicy, out var parsed)
            ? parsed
            : EditPolicy.Everyone;

        return RoomPolicies.CanEdit(role, editPolicy);
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private static Dictionary<string, JsonElement> ParseMetadata(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<string?> GetCodeAtRevisionAsync(string roomId, string revision, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(revision))
        {
            return null;
        }

        var roomEvent = await _db.RoomEvents
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.RoomId == roomId && e.Revision == revision && !string.IsNullOrEmpty(e.Code), cancellationToken);

        return roomEvent?.Code;
    }

    public async Task<List<RoomTestEntity>> GetAllTestsForVerificationAsync(string roomId, CancellationToken cancellationToken)
    {
        return await _db.RoomTests
            .AsNoTracking()
            .Where(t => t.RoomId == roomId)
            .OrderBy(t => t.CreatedAt)
            .ToListAsync(cancellationToken);
    }
}
