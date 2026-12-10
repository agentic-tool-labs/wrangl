namespace Ah.Watch.Tests;

/// <summary>ah2-1478: the machine-wide slot pool is /private/tmp only on macOS; elsewhere /tmp, even where /private/tmp exists.</summary>
public sealed class SlotsRootTests
{
    [Fact]
    public void OnlyMacOsPutsThePoolInPrivateTmp()
    {
        var env = new MapEnv(new() { ["TMPDIR"] = "/home/u/.claude/ah2/t/abc" });
        Assert.Equal("/tmp/ahprobe.slots", WatchModule.SlotsRoot(env, macOS: false));
        Assert.Equal("/private/tmp/ahprobe.slots", WatchModule.SlotsRoot(env, macOS: true));
    }
}
