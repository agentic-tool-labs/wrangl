using Ah.Abstractions;
using Ah.Hierarchy;
using Ah.Platform;

namespace Ah.Watch.Tests;

/// <summary>spec unshipped-tracking A17.2: the pass tries <c>ah/&lt;request slug&gt;</c> (A12.2 candidate 3) for an item that names no branch.</summary>
public sealed class UnshippedSlugTests : IDisposable
{
    private readonly string _repo = Directory.CreateTempSubdirectory("ahprobe.").FullName;

    public void Dispose() => Directory.Delete(_repo, recursive: true);

    private string Git(params string[] argv)
    {
        var r = PlatformModule.CreateProcessRunner().Run(new ProcessRequest(
            ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "-C", _repo, .. argv],
            Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
            Timeout: TimeSpan.FromSeconds(30)));
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', argv)}: {System.Text.Encoding.UTF8.GetString(r.Stderr.Span)}");
        return System.Text.Encoding.UTF8.GetString(r.Stdout.Span).Trim();
    }

    /// <summary>One pass over an unshipped item with a ref and no branch, whose work is on <c>ah/foo</c>, merged into main; the host resolves the ref to <paramref name="slug"/>.</summary>
    private List<UnshippedWrite> PassWithSlug(string? slug)
    {
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), ".claude/\n");
        Git("add", ".gitignore");
        Git("commit", "-q", "-m", "base");
        Git("checkout", "-q", "-b", "ah/foo");
        File.WriteAllText(Path.Combine(_repo, "foo.txt"), "foo\n");
        Git("add", "foo.txt");
        Git("commit", "-q", "-m", "foo work");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--no-ff", "-m", "merge foo", "ah/foo");
        var dir = Path.Combine(_repo, ".claude", "ah2");
        Directory.CreateDirectory(dir);

        var record = new UnshipRecord(string.Empty, string.Empty, [], 0, "unverified: git timed out", "x", "team", null, null);
        var plan = new PlanItem("b1", "Foo", "unshipped", "2026-12-06", null, null, [], null, null, null, Refs: ["20261206-120000-aaaa"]) { Unshipped = record };
        var host = new UnshippedFakeHost(PlatformModule.CreateProcessRunner())
        {
            Slug = slug,
            Facts = new UnshippedFacts("w", [new WorkItemView(new WorkRow(1, string.Empty, HierarchyModule.BacklogStream, "b1", null, null, null, 0), plan)], new Dictionary<string, long>(), [], new HashSet<string>(), new HashSet<string>()),
        };
        string? text = null;
        var episodes = WatchModule.CreateAlarmEpisodes(() => text, t => text = t, () => DateTimeOffset.UtcNow);
        WatchModule.CheckUnshipped(host, episodes, () => DateTimeOffset.UtcNow, [new StallTeam("tm", dir, _repo, null, "sess")]);
        Assert.Empty(host.Journalled);
        return host.Writes;
    }

    [Fact]
    public void AnItemFoundOnlyThroughItsRequestSlugIsClearedWhenGoldenHasIt()
    {
        var clear = Assert.Single(PassWithSlug("foo"), static w => w.Kind == UnshippedWriteKind.Clear);
        Assert.Equal("b1", clear.Item);
    }

    [Fact]
    public void NegativeWithNoSlugNothingResolvesAndTheItemIsNotCleared() =>
        Assert.DoesNotContain(PassWithSlug(null), static w => w.Kind == UnshippedWriteKind.Clear);
}
