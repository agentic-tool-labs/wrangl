using Ah.Core.Json;

namespace Ah.Commands.Tests;

/// <summary>A failed spawn closes the role tab it created, and only that (ah2-840).</summary>
public sealed class SpawnTabCleanupTests
{
    private static JsonObject Failed(string? remedy = null) => new()
    {
        ["launch_status"] = "failed",
        ["launch_result"] = remedy is null ? new JsonObject { ["reason"] = "pane-busy" } : new JsonObject { ["remedy"] = remedy },
    };

    [Fact]
    public void AFailedSpawnClosesOnlyATabItCreatedAndNeverOneHostingALiveAgent()
    {
        // created by this call and failed: close, with a launch result or with none (a failure before the launcher answered)
        Assert.True(SpawnOne.ClosesCreatedTab(true, Failed()));
        Assert.True(SpawnOne.ClosesCreatedTab(true, null));

        // negative: a tab this call was pointed at is never closed
        Assert.False(SpawnOne.ClosesCreatedTab(false, Failed()));
        Assert.False(SpawnOne.ClosesCreatedTab(false, null));

        // negative: the launcher's result says the pane hosts a live agent
        Assert.False(SpawnOne.ClosesCreatedTab(true, Failed("pane 1-2 hosts a live agent (possibly the caller's own session), so it is not a launch target and must not be closed — launch into another pane")));

        // the orphan remedy is not a live agent: still closed
        Assert.True(SpawnOne.ClosesCreatedTab(true, Failed("the pane is orphaned (the agent name never registered) — close it with `herdr pane close 1-2`")));
    }
}
