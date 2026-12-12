using SyncDev.Domain.Primitives;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class DomainPrimitivesTests
{
    [Fact]
    public void SecretHasherMatchesSha256LowercaseHexAndFixedTimeEquals()
    {
        // Matches Node: crypto.createHash('sha256').update('host-secret').digest('hex')
        const string expected = "736340e6842adca333b34d6beca003ab19f13a13ccc70573114996ae6627b2f2";

        var actual = SecretHasher.Hash("host-secret");

        Assert.Equal(expected, actual);
        Assert.True(SecretHasher.FixedTimeEquals("host-secret", expected));
        Assert.False(SecretHasher.FixedTimeEquals("wrong-secret", expected));
        Assert.False(SecretHasher.FixedTimeEquals(string.Empty, expected));
        Assert.False(SecretHasher.FixedTimeEquals("host-secret", string.Empty));
    }

    [Theory]
    [InlineData("room-1_A", true)]
    [InlineData("abc", true)]
    [InlineData("", false)]
    [InlineData("room/1", false)]
    [InlineData("room 1", false)]
    public void IsSafeIdEnforcesUrlSafeCharacters(string input, bool expected)
    {
        Assert.Equal(expected, RoomPolicies.IsSafeId(input));
    }

    [Theory]
    [InlineData(RoomRole.Host, EditPolicy.HostOnly, true)]
    [InlineData(RoomRole.Participant, EditPolicy.HostOnly, false)]
    [InlineData(RoomRole.Participant, EditPolicy.Everyone, true)]
    [InlineData(RoomRole.Observer, EditPolicy.Everyone, false)]
    public void CanEditEnforcesRoleAndEditPolicy(RoomRole role, EditPolicy policy, bool expected)
    {
        Assert.Equal(expected, RoomPolicies.CanEdit(role, policy));
    }

    [Theory]
    [InlineData(RoomRole.Host, AiPolicy.Off, CopilotMode.Agent, true)]
    [InlineData(RoomRole.Participant, AiPolicy.Off, CopilotMode.Ask, false)]
    [InlineData(RoomRole.Participant, AiPolicy.HintsOnly, CopilotMode.Ask, true)]
    [InlineData(RoomRole.Participant, AiPolicy.HintsOnly, CopilotMode.Edit, false)]
    [InlineData(RoomRole.Participant, AiPolicy.Copilot, CopilotMode.Edit, true)]
    [InlineData(RoomRole.Participant, AiPolicy.Copilot, CopilotMode.Agent, false)]
    [InlineData(RoomRole.Participant, AiPolicy.Agent, CopilotMode.Agent, true)]
    [InlineData(RoomRole.Observer, AiPolicy.Agent, CopilotMode.Edit, false)]
    [InlineData(RoomRole.Observer, AiPolicy.HintsOnly, CopilotMode.Ask, true)]
    public void CanUseCopilotModeRespectsAiPolicyAndRole(
        RoomRole role,
        AiPolicy policy,
        CopilotMode requestedMode,
        bool expected)
    {
        Assert.Equal(expected, RoomPolicies.CanUseCopilotMode(role, policy, requestedMode));
    }

    [Fact]
    public void SnapshotCodeDropsPayloadsOver100kLimit()
    {
        var withinLimit = new string('a', SessionLimits.EventCodeSnapshotMaxLength);
        var overLimit = new string('a', SessionLimits.EventCodeSnapshotMaxLength + 1);

        Assert.Equal(withinLimit, RoomPolicies.SnapshotCode(withinLimit));
        Assert.Equal(string.Empty, RoomPolicies.SnapshotCode(overLimit));
    }
}
