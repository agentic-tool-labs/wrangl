namespace Ah.Watch.Tests;

/// <summary>The worktrees-piling-up nudge (spec worktree-cleanup §5): raise at 30, once per episode, clear quietly below 20.</summary>
public sealed class WorktreeWatchTests
{
    [Fact]
    public void RaisesOncePerEpisodeAndAgainAfterFallingBelowTheClearLine()
    {
        string? saved = null;
        var at = DateTimeOffset.Parse("2026-11-09T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var episodes = new AlarmEpisodes(() => saved, text => saved = text, () => at);
        var watch = new WorktreeWatch(episodes, () => at);

        Assert.Null(watch.Sample("/r", 29));
        Assert.Equal("/r: 30 work trees. Run Tidy C: ah roster branch-sweep -C /r --target <integration branch>.", watch.Sample("/r", 30));
        Assert.Null(watch.Sample("/r", 31));
        Assert.Null(new WorktreeWatch(episodes, () => at).Sample("/r", 31)); // a daemon restart does not tell it again
        Assert.Null(watch.Sample("/r", 20)); // still the same episode
        Assert.Null(watch.Sample("/r", 19)); // cleared, quietly
        Assert.NotNull(watch.Sample("/r", 30));
        Assert.Equal(("/main", 2), WorktreeWatch.Parse("worktree /main\nHEAD a\n\nworktree /a\n\nworktree /b\n"));
    }

    private const string ThreeGo = "golden main\nworktree would-remove /a\nworktree would-remove /b\nworktree would-remove /c\nworktree kept /d dirty\nworktrees would-remove /x\ntotals archived=0\n";

    [Fact]
    public void PlanReturnsTheWouldRemoveCountAndIsNotRunAgainWithinTheSpacing()
    {
        string? saved = null;
        var at = DateTimeOffset.Parse("2026-11-09T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var episodes = new AlarmEpisodes(() => saved, text => saved = text, () => at);
        var watch = new WorktreeWatch(episodes, () => at);
        var runs = 0;
        (string?, string?) Plan() { runs++; return (ThreeGo, null); }

        Assert.Equal(new WorktreePlan("/r", 3, at, null), watch.Plan("/r", 4, Plan)); // "worktree kept" and "worktrees …" lines are not counted
        var first = at;
        at = first + WorktreeWatch.PlanEvery - TimeSpan.FromMinutes(1);
        Assert.Null(watch.Plan("/r", 4, Plan)); // under the spacing: the runner is not invoked
        Assert.Null(new WorktreeWatch(episodes, () => at).Plan("/r", 4, Plan)); // nor after a daemon restart
        Assert.Equal(1, runs);
        at = first + WorktreeWatch.PlanEvery;
        Assert.Equal(3, watch.Plan("/r", 4, Plan)?.WouldRemove);
        Assert.Equal(2, runs);
        Assert.Equal(3, watch.Plan("/r", 4, Plan, force: true)?.WouldRemove); // under the spacing, but the housekeeping job's cadence decided
        Assert.Null(watch.Plan("/r", 0, Plan, force: true)); // still no plan without a linked tree
        Assert.Equal(3, runs);
    }

    [Fact]
    public void PlanSkipsARepoWithNoLinkedTreeAndReturnsARunnerError()
    {
        string? saved = null;
        var at = DateTimeOffset.Parse("2026-11-09T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var watch = new WorktreeWatch(new AlarmEpisodes(() => saved, text => saved = text, () => at), () => at);
        var runs = 0;

        Assert.Null(watch.Plan("/r", 0, () => { runs++; return (ThreeGo, null); }));
        Assert.Equal(0, runs);
        Assert.Equal(new WorktreePlan("/q", 0, at, "branch-sweep.sh plan timed out after 120 s"), watch.Plan("/q", 1, () => (null, "branch-sweep.sh plan timed out after 120 s")));
    }
}
