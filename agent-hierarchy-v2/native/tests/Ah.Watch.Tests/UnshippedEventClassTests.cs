using Ah.Watch.Model;

namespace Ah.Watch.Tests;

/// <summary>ah2-1194 A11.6: the unshipped check's mail event is a Needs-you event, by its whole name.</summary>
public sealed class UnshippedEventClassTests
{
    private const string Relay = "Another Claude session sent a message:\n<cross-session-message from=\"uds:/tmp/1.sock\">\nah mail from ";

    [Fact]
    public void TheUnshippedBranchEventNeedsYouAndNegativeALongerNameIsOnlyWork()
    {
        Assert.Equal(MessageClass.NeedsYou, MessageClass.OfUserText(Relay + "ah@team to orchestrator@team (event): unshipped-branch [ah-entry 1]"));
        Assert.Equal(MessageClass.Work, MessageClass.OfUserText(Relay + "ah@team to orchestrator@team (event): unshipped-branches [ah-entry 1]"));
    }
}
