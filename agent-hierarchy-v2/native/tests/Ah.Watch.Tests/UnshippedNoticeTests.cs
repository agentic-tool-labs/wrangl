using Ah.Abstractions;
using Ah.Hierarchy;
using Ah.Platform;

namespace Ah.Watch.Tests;

/// <summary>adr-120 (S1): under the product defaults an orphan branch is a notice mail, once per tip; no question is parked and no item is added.</summary>
public sealed class UnshippedNoticeTests : IDisposable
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

    private void Commit(string file, string subject)
    {
        File.WriteAllText(Path.Combine(_repo, file), subject + "\n");
        Git("add", file);
        Git("commit", "-q", "-m", subject);
    }

    [Fact]
    public void AnOrphanBranchIsOneNoticePerTipAndNegativeTheSameTipIsNotToldAgain()
    {
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), ".claude/\n");
        Git("add", ".gitignore");
        Git("commit", "-q", "-m", "base");
        Git("checkout", "-q", "-b", "ah/orphan");
        Commit("x.txt", "orphan work");
        Git("checkout", "-q", "main");
        var dir = Path.Combine(_repo, ".claude", "ah2");
        Directory.CreateDirectory(dir);

        var host = new UnshippedFakeHost(PlatformModule.CreateProcessRunner())
        {
            Settings = UnshippedSettings.Default,
            Facts = new UnshippedFacts("w", [], new Dictionary<string, long>(), [], new HashSet<string>(), new HashSet<string>()),
        };
        string? text = null;
        var episodes = WatchModule.CreateAlarmEpisodes(() => text, t => text = t, () => DateTimeOffset.UtcNow);
        void Pass() => WatchModule.CheckUnshipped(host, episodes, () => DateTimeOffset.UtcNow, [new StallTeam("tm", dir, _repo, "orchestrator@tm", "sess")]);

        Pass();
        var notice = Assert.Single(host.Mails);
        Assert.Equal("unshipped-notice", notice.Event);
        Assert.Contains("ah/orphan", notice.Text, StringComparison.Ordinal);
        Assert.Empty(host.Writes);

        Pass();
        Assert.Single(host.Mails);

        Git("checkout", "-q", "ah/orphan");
        Commit("y.txt", "more orphan work");
        Git("checkout", "-q", "main");
        Pass();
        Assert.Equal(2, host.Mails.Count);
        Assert.NotEqual(host.Mails[0].Id, host.Mails[1].Id);
        Assert.Empty(host.Writes);
        Assert.Empty(host.Journalled);
    }

    /// <summary>A notice re-seen each pass outlives the 7-day forget: golden stays unresolved for 8 days and is told once.</summary>
    [Fact]
    public void AnUnresolvedGoldenIsToldOnceAndNegativeNotAgainAfterTheWeeklyForget()
    {
        Git("init", "-q", "-b", "trunk");
        Commit("a.txt", "base");
        var dir = Path.Combine(_repo, ".claude", "ah2");
        Directory.CreateDirectory(dir);
        var host = new UnshippedFakeHost(PlatformModule.CreateProcessRunner()) { Settings = UnshippedSettings.Default };
        var at = DateTimeOffset.UtcNow;
        string? text = null;
        var episodes = WatchModule.CreateAlarmEpisodes(() => text, t => text = t, () => at);
        void Pass() => WatchModule.CheckUnshipped(host, episodes, () => at, [new StallTeam("tm", dir, _repo, "orchestrator@tm", "sess")]);

        Pass();
        Assert.Contains("integration branch unresolved", Assert.Single(host.Mails).Text, StringComparison.Ordinal);
        at = at.AddDays(6);
        Pass();
        at = at.AddDays(2);
        episodes.Forget(TimeSpan.FromDays(7));
        Pass();

        Assert.Single(host.Mails);
        Assert.Empty(host.Writes);
    }

    /// <summary>ah2-1494: a golden of origin/main (remote-tracking only, no local main) resolves; the existing test above is the missing-golden negative.</summary>
    [Fact]
    public void ARemoteTrackingGoldenResolvesAndIsNotToldUnresolved()
    {
        Git("init", "-q", "-b", "trunk");
        Commit("a.txt", "base");
        Git("update-ref", "refs/remotes/origin/main", "HEAD");
        var dir = Path.Combine(_repo, ".claude", "ah2");
        Directory.CreateDirectory(dir);
        var host = new UnshippedFakeHost(PlatformModule.CreateProcessRunner()) { Settings = UnshippedSettings.Default };
        string? text = null;
        var episodes = WatchModule.CreateAlarmEpisodes(() => text, t => text = t, () => DateTimeOffset.UtcNow);

        WatchModule.CheckUnshipped(host, episodes, () => DateTimeOffset.UtcNow, [new StallTeam("tm", dir, _repo, "orchestrator@tm", "sess")]);

        Assert.DoesNotContain(host.Mails, m => m.Text.Contains("integration branch unresolved", StringComparison.Ordinal));
    }
}
