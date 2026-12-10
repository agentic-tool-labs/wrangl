using Ah.Platform;

namespace Ah.Hierarchy.Tests;

/// <summary>adr-120 (D1): the unshipped settings, read per key from the project's then the user's <c>agent-hierarchy.json</c>.</summary>
public sealed class UnshippedSettingsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ahprobe.").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void TheProjectLayerWinsPerKeyAndNegativeABadValueReadsTheDefaultNotTheUserLayer()
    {
        var dir = Path.Combine(_root, "proj");
        var home = Path.Combine(_root, "home");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(home, ".claude", "ah2"));
        var files = PlatformModule.CreateIo(null).Files;
        Assert.Equal(UnshippedSettings.Default, HierarchyModule.UnshippedSettingsOf(files, dir, home));

        File.WriteAllText(Path.Combine(dir, "agent-hierarchy.json"), """{"unshipped":{"scope":"all","surface":"Notify","ask_at_dismiss":false}}""");
        File.WriteAllText(Path.Combine(home, ".claude", "ah2", "agent-hierarchy.json"), """{"unshipped":{"scope":"off","surface":"needs-you"}}""");
        Assert.Equal(new UnshippedSettings("all", "notify", false), HierarchyModule.UnshippedSettingsOf(files, dir, home));

        // a key the project does not set falls to the user layer
        File.WriteAllText(Path.Combine(dir, "agent-hierarchy.json"), """{"unshipped":{"ask_at_dismiss":"off"}}""");
        Assert.Equal(new UnshippedSettings("off", "needs-you", false), HierarchyModule.UnshippedSettingsOf(files, dir, home));
    }
}
