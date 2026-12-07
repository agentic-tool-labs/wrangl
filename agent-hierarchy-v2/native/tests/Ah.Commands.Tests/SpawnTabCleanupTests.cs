namespace Ah.Commands.Tests;

/// <summary>A failed spawn closes the role tab it created, and only that (ah2-840, ah2-1300).</summary>
public sealed class SpawnTabCleanupTests
{
    [Fact]
    public void AFailedSpawnClosesOnlyATabItCreatedAndNeverOneHostingALiveAgent()
    {
        // created by this call, its root pane not live by the launcher's read: close
        Assert.True(SpawnOne.ClosesCreatedTab(true, false));

        // negative: the root pane hosts a live agent
        Assert.False(SpawnOne.ClosesCreatedTab(true, true));

        // negative: a tab this call was pointed at is never closed
        Assert.False(SpawnOne.ClosesCreatedTab(false, true));
        Assert.False(SpawnOne.ClosesCreatedTab(false, false));
    }
}
