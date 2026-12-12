using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class ProductCoreTests : IClassFixture<GatewaySmokeEndpointTests.GatewayFactory>
{
    private static readonly string[] CitedEventIds = ["cp-1"];
    private readonly GatewaySmokeEndpointTests.GatewayFactory _factory;

    public ProductCoreTests(GatewaySmokeEndpointTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    private HttpClient CreateCookieClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = true,
    });

    [Fact]
    public async Task EndToEndHostSignInProblemLaunchScorecardAndSignedRazorReportNeverLeaksHiddenTests()
    {
        using var hostClient = CreateCookieClient();

        // 1. Host signs in via local dev auth and receives default personal workspace.
        var loginResp = await hostClient.PostAsJsonAsync("/api/auth/dev-login", new
        {
            email = "interviewer@syncdev.test",
            displayName = "Aryan Host",
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        using var meDoc = JsonDocument.Parse(await loginResp.Content.ReadAsStringAsync());
        Assert.True(meDoc.RootElement.GetProperty("authenticated").GetBoolean());
        var workspaceId = meDoc.RootElement.GetProperty("workspaces")[0].GetProperty("workspaceId").GetString()!;

        // 2. Host creates a problem containing a visible test and a hidden test with sensitive expected output.
        var problemResp = await hostClient.PostAsJsonAsync($"/api/problems?workspaceId={workspaceId}", new
        {
            title = "Two Sum Verified",
            descriptionMd = "Find indices of two numbers adding up to target.",
            mode = "interview",
            defaultLanguage = "python",
            difficulty = "easy",
            starterCode = "def solve(nums, target):\n    return []\n",
            tests = new object[]
            {
                new { label = "Sample case", stdin = "[2,7,11,15]\n9", expectedOutput = "[0, 1]", isHidden = false },
                new { label = "Hidden boundary", stdin = "HIDDEN_INPUT_999", expectedOutput = "HIDDEN_SECRET_OUT", isHidden = true },
            },
        });
        Assert.Equal(HttpStatusCode.Created, problemResp.StatusCode);
        using var probDoc = JsonDocument.Parse(await problemResp.Content.ReadAsStringAsync());
        var problemId = probDoc.RootElement.GetProperty("problemId").GetString()!;

        // 3. Host launches a room directly from the problem library.
        var launchResp = await hostClient.PostAsJsonAsync($"/api/problems/{problemId}/launch-room?workspaceId={workspaceId}", new
        {
            hostName = "Aryan Host",
            editPolicy = "everyone",
        });
        Assert.Equal(HttpStatusCode.OK, launchResp.StatusCode);
        using var launchDoc = JsonDocument.Parse(await launchResp.Content.ReadAsStringAsync());
        var roomId = launchDoc.RootElement.GetProperty("roomId").GetString()!;
        var hostKey = launchDoc.RootElement.GetProperty("hostKey").GetString()!;

        // 4. Candidate joins anonymously and sees ONLY the visible test (hidden input/output redacted).
        using var candidateClient = CreateCookieClient();
        var joinResp = await candidateClient.PostAsJsonAsync("/api/room-sync", new
        {
            action = "join",
            roomId,
            username = "Candidate",
            clientId = "cand-1",
            clientToken = "cand-secret-token",
            createRoom = false,
        });
        Assert.Equal(HttpStatusCode.OK, joinResp.StatusCode);
        var joinJson = await joinResp.Content.ReadAsStringAsync();
        Assert.Contains("Sample case", joinJson, StringComparison.Ordinal);
        Assert.DoesNotContain("HIDDEN_SECRET_OUT", joinJson, StringComparison.Ordinal);
        Assert.DoesNotContain("HIDDEN_INPUT_999", joinJson, StringComparison.Ordinal);

        // 5. Host saves & signs off structured scorecard.
        var scorecardResp = await hostClient.PutAsJsonAsync($"/api/rooms/{roomId}/scorecard", new
        {
            hostKey,
            authorName = "Aryan Host",
            recommendation = "strong-yes",
            correctnessScore = 5,
            problemSolvingScore = 5,
            communicationScore = 4,
            codeQualityScore = 5,
            summary = "Clean O(n) hash map solution and thoughtful edge-case walkthrough.",
            citedEventIds = CitedEventIds,
            signedOff = true,
        });
        Assert.Equal(HttpStatusCode.OK, scorecardResp.StatusCode);

        // 6. Host generates expiring signed share URL.
        var shareResp = await hostClient.PostAsJsonAsync($"/api/rooms/{roomId}/report-share", new
        {
            hostKey,
            ttlHours = 24,
        });
        Assert.Equal(HttpStatusCode.OK, shareResp.StatusCode);
        using var shareDoc = JsonDocument.Parse(await shareResp.Content.ReadAsStringAsync());
        var shareUrl = shareDoc.RootElement.GetProperty("shareUrl").GetString()!;

        // 7. Unauthenticated anonymous access and tampered token access are rejected.
        using var anonClient = CreateCookieClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync($"/reports/{roomId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync($"/reports/{roomId}?token=tampered")).StatusCode);

        // 8. Valid signed share token renders Razor report HTML containing scorecard and zero hidden test leaks.
        var reportResp = await anonClient.GetAsync(shareUrl);
        Assert.Equal(HttpStatusCode.OK, reportResp.StatusCode);
        var html = await reportResp.Content.ReadAsStringAsync();
        Assert.Contains("Two Sum Verified", html, StringComparison.Ordinal);
        Assert.Contains("STRONG-YES", html, StringComparison.Ordinal);
        Assert.Contains("Clean O(n) hash map solution", html, StringComparison.Ordinal);
        Assert.DoesNotContain("HIDDEN_SECRET_OUT", html, StringComparison.Ordinal);
        Assert.DoesNotContain("HIDDEN_INPUT_999", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CrossWorkspaceProblemAccessIsBlockedByMembershipAndGlobalQueryFilter()
    {
        using var userAClient = CreateCookieClient();
        var loginA = await userAClient.PostAsJsonAsync("/api/auth/dev-login", new
        {
            email = "alice@tenant-a.test",
            displayName = "Alice",
        });
        using var docA = JsonDocument.Parse(await loginA.Content.ReadAsStringAsync());
        var wsA = docA.RootElement.GetProperty("workspaces")[0].GetProperty("workspaceId").GetString()!;

        var createProb = await userAClient.PostAsJsonAsync($"/api/problems?workspaceId={wsA}", new
        {
            title = "Tenant A Secret Problem",
            mode = "debugging",
            defaultLanguage = "csharp",
        });
        Assert.Equal(HttpStatusCode.Created, createProb.StatusCode);
        using var probDoc = JsonDocument.Parse(await createProb.Content.ReadAsStringAsync());
        var problemAId = probDoc.RootElement.GetProperty("problemId").GetString()!;

        using var userBClient = CreateCookieClient();
        var loginB = await userBClient.PostAsJsonAsync("/api/auth/dev-login", new
        {
            email = "bob@tenant-b.test",
            displayName = "Bob",
        });
        using var docB = JsonDocument.Parse(await loginB.Content.ReadAsStringAsync());
        var wsB = docB.RootElement.GetProperty("workspaces")[0].GetProperty("workspaceId").GetString()!;

        // Bob cannot access Alice's workspace directly.
        var forbidResp = await userBClient.GetAsync($"/api/problems/{problemAId}?workspaceId={wsA}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidResp.StatusCode);

        // Even querying with Bob's own workspaceId returns 404 due to EF Global Query Filter on WorkspaceId.
        var notFoundResp = await userBClient.GetAsync($"/api/problems/{problemAId}?workspaceId={wsB}");
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
    }
}
