using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SyncDev.Gateway.Services;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class RoomFilesTests : IClassFixture<RoomSyncContractTests.InMemoryGatewayFactory>
{
    private readonly RoomSyncContractTests.InMemoryGatewayFactory _factory;

    public RoomFilesTests(RoomSyncContractTests.InMemoryGatewayFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("main.py", true)]
    [InlineData("src/app/Program.cs", true)]
    [InlineData("a-b_c.d/e.txt", true)]
    [InlineData("", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("../secret.txt", false)]
    [InlineData("a/../b.txt", false)]
    [InlineData("a//b.txt", false)]
    [InlineData("a\\b.txt", false)]
    [InlineData("a b.txt", false)]
    [InlineData(".hidden", false)]
    public void FilePathValidationRejectsUnsafePaths(string path, bool expected)
    {
        Assert.Equal(expected, RoomSyncService.IsSafeFilePath(path));
    }

    [Fact]
    public async Task FilePathValidationRejectsOverlongPaths()
    {
        await Task.CompletedTask;
        Assert.False(RoomSyncService.IsSafeFilePath(new string('a', RoomSyncService.MaxFilePathLength + 1)));
    }

    [Fact]
    public async Task SaveListGetDeleteFileRoundTripWorks()
    {
        using var client = _factory.CreateClient();
        var roomId = await CreateRoomAsync(client, "host-f1", "host-f1-tok");

        var save = await Post(client, roomId, "host-f1", "host-f1-tok", "save-file", new { path = "src/main.py", fileContent = "print(1)", language = "python" });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var list = await Post(client, roomId, "host-f1", "host-f1-tok", "list-files");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listed = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, listed.GetProperty("files").GetArrayLength());
        Assert.Equal("src/main.py", listed.GetProperty("files")[0].GetProperty("path").GetString());

        var get = await Post(client, roomId, "host-f1", "host-f1-tok", "get-file", new { path = "src/main.py" });
        var got = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("print(1)", got.GetProperty("content").GetString());

        var overwrite = await Post(client, roomId, "host-f1", "host-f1-tok", "save-file", new { path = "src/main.py", fileContent = "print(2)", language = "python" });
        Assert.Equal(HttpStatusCode.OK, overwrite.StatusCode);
        var again = await (await Post(client, roomId, "host-f1", "host-f1-tok", "get-file", new { path = "src/main.py" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("print(2)", again.GetProperty("content").GetString());

        var delete = await Post(client, roomId, "host-f1", "host-f1-tok", "delete-file", new { path = "src/main.py" });
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
        var gone = await Post(client, roomId, "host-f1", "host-f1-tok", "get-file", new { path = "src/main.py" });
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task SaveFileRejectsUnsafePathAndOversizedContent()
    {
        using var client = _factory.CreateClient();
        var roomId = await CreateRoomAsync(client, "host-f2", "host-f2-tok");

        var traversal = await Post(client, roomId, "host-f2", "host-f2-tok", "save-file", new { path = "../x.txt", fileContent = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, traversal.StatusCode);

        var tooBig = await Post(client, roomId, "host-f2", "host-f2-tok", "save-file", new { path = "big.txt", fileContent = new string('x', RoomSyncService.MaxFileContentLength + 1) });
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);

        var missingContent = await Post(client, roomId, "host-f2", "host-f2-tok", "save-file", new { path = "none.txt" });
        Assert.Equal(HttpStatusCode.BadRequest, missingContent.StatusCode);
    }

    [Fact]
    public async Task SaveFileEnforcesMaximumFilesPerRoom()
    {
        using var client = _factory.CreateClient();
        var roomId = await CreateRoomAsync(client, "host-f3", "host-f3-tok");

        for (var i = 0; i < RoomSyncService.MaxFilesPerRoom; i++)
        {
            var ok = await Post(client, roomId, "host-f3", "host-f3-tok", "save-file", new { path = $"f{i}.txt", fileContent = "x" });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        var over = await Post(client, roomId, "host-f3", "host-f3-tok", "save-file", new { path = "one-too-many.txt", fileContent = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);

        var overwrite = await Post(client, roomId, "host-f3", "host-f3-tok", "save-file", new { path = "f0.txt", fileContent = "y" });
        Assert.Equal(HttpStatusCode.OK, overwrite.StatusCode);
    }

    [Fact]
    public async Task ObserverCannotSaveOrDeleteFilesAndOutsiderIsUnauthorized()
    {
        using var client = _factory.CreateClient();
        var roomId = await CreateRoomAsync(client, "host-f4", "host-f4-tok");
        await Post(client, roomId, "host-f4", "host-f4-tok", "save-file", new { path = "a.txt", fileContent = "x" });

        await client.PostAsJsonAsync("/api/room-sync", new { action = "join", roomId, clientId = "obs-f4", clientToken = "obs-f4-tok", username = "Obs" });
        var setRole = await Post(client, roomId, "host-f4", "host-f4-tok", "role", new { targetClientId = "obs-f4", role = "observer" });
        Assert.Equal(HttpStatusCode.OK, setRole.StatusCode);

        var save = await Post(client, roomId, "obs-f4", "obs-f4-tok", "save-file", new { path = "b.txt", fileContent = "x" });
        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        var delete = await Post(client, roomId, "obs-f4", "obs-f4-tok", "delete-file", new { path = "a.txt" });
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);

        var outsider = await Post(client, roomId, "obs-f4", "wrong-token", "list-files");
        Assert.Equal(HttpStatusCode.Unauthorized, outsider.StatusCode);
    }

    private static async Task<string> CreateRoomAsync(HttpClient client, string clientId, string token)
    {
        var roomId = $"files-{Guid.NewGuid():N}"[..24];
        var created = await client.PostAsJsonAsync("/api/room-sync", new
        {
            action = "create",
            roomId,
            clientId,
            clientToken = token,
            username = "Host",
            hostKey = "secret-host-key",
            mode = "training",
        });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return roomId;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string roomId, string clientId, string token, string action, object? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["action"] = action,
            ["roomId"] = roomId,
            ["clientId"] = clientId,
            ["clientToken"] = token,
        };
        if (extra is not null)
        {
            foreach (var p in extra.GetType().GetProperties())
            {
                body[p.Name] = p.GetValue(extra);
            }
        }

        return client.PostAsJsonAsync("/api/room-sync", body);
    }
}
