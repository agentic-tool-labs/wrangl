namespace Ah.Commands.Tests;

/// <summary>Amendment 15: a member's stream-done abandon is decided by team:&lt;member name&gt;, never with the team's address.</summary>
public sealed class AbandonDeciderTests
{
    [Fact]
    public void AMemberMarkerDecidesAsTeamAndItsBareName() =>
        Assert.Equal("team:mo-so-ws1", StreamVerbs.AbandonDecider("mo-so-ws1"));
}
