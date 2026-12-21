using Ah.Core.Json;
using Ah.Watch.Model;

namespace Ah.Watch.Tests;

/// <summary>ah2-1194 A5.5 (S2 review F3): the watch counts the <c>unshipped</c> state and reads a stream holding one as open, never done.</summary>
public sealed class UnshippedStateTests : IDisposable
{
    [Fact]
    public void AStreamWithAnUnshippedItemIsInProgressAndNegativeNoneIsNotStarted()
    {
        Assert.Contains("unshipped", ProgressLane.CountStateNames);
        Assert.Equal("in_progress", PlanSummaryComposer.StatusOf(JsonText.Parse("{\"counts\":{\"unshipped\":1}}")));
        Assert.Equal("not_started", PlanSummaryComposer.StatusOf(JsonText.Parse("{\"counts\":{}}")));
    }

    /// <summary>ah2-1194 S9: a plan with one unshipped item puts it on the Board's Unshipped column at checklist rank 7; the nearest open state, next, stays in Next at 8.</summary>
    [Theory]
    [InlineData("unshipped", "unshipped", 7)]
    [InlineData("next", "next", 8)]
    public void AnUnshippedItemIsOnTheBoardsUnshippedColumnAtRankSevenAndNegativeANextItemIsNot(string state, string column, int rank)
    {
        var now = DateTimeOffset.Parse("2026-12-05T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        var item = PlanItemsLane.Placed(
            JsonValue.FromObject(new JsonObject { ["stream"] = "s", ["items"] = new JsonArray { JsonValue.FromObject(new JsonObject { ["key"] = "a", ["state"] = state, ["owner"] = "impl-1", ["updated_at"] = "2026-12-04T23:00:00Z" }) }, ["truncated"] = false }), null, now).Member("items")!.Value.AsArray()[0];
        Assert.Equal(column, item.Member("column")!.Value.AsString());
        Assert.Equal(rank, (int)item.Member("checklist_rank")!.Value.AsNumber());
    }

    /// <summary>ah2-1194 S9: an unshipped item is never handed out as next work, and holds its backlog parent; negative: the same item at next is handed out.</summary>
    [Fact]
    public void AnUnshippedItemIsNeverNextAndHoldsItsParentAndNegativeANextItemIsNext()
    {
        Ah.Hierarchy.WorkItemView View(long n, string item, string state, string? parent = null) =>
            new(new Ah.Hierarchy.WorkRow(n, "", "backlog", item, null, null, null, 0),
                new Ah.Hierarchy.PlanItem(item, item, state, "2026-12-01T00:00:00Z", null, null, [], null, null, null, Wave: "now") { Parent = parent });

        Assert.Null(new Ah.Hierarchy.WorkBoard([View(1, "b1", "unshipped")], []).Next(["b1"], null));
        Assert.Equal("b1", new Ah.Hierarchy.WorkBoard([View(1, "b1", "next")], []).Next(["b1"], null)?.Row.Item);
        Assert.Null(new Ah.Hierarchy.WorkBoard([View(1, "b1", "next"), View(2, "b2", "unshipped", parent: "b1")], []).Next(["b1"], null));
    }

    private readonly string _repo = Directory.CreateTempSubdirectory("ahprobe.").FullName;

    private readonly string _stuckRepo = Directory.CreateTempSubdirectory("ahprobe.").FullName;

    public void Dispose()
    {
        Directory.Delete(_repo, recursive: true);
        Directory.Delete(_stuckRepo, recursive: true);
    }

    private string Git(params string[] argv)
    {
        var r = Ah.Platform.PlatformModule.CreateProcessRunner().Run(new Ah.Abstractions.ProcessRequest(
            ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "-C", _repo, .. argv],
            Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
            Timeout: TimeSpan.FromSeconds(30)));
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', argv)}: {System.Text.Encoding.UTF8.GetString(r.Stderr.Span)}");
        return System.Text.Encoding.UTF8.GetString(r.Stdout.Span).Trim();
    }

    private string Commit(string file, string subject)
    {
        File.WriteAllText(Path.Combine(_repo, file), subject + "\n");
        Git("add", file);
        Git("commit", "-q", "-m", subject);
        return Git("rev-parse", "HEAD");
    }

    /// <summary>main holds commit A; <c>stale</c>, cut after A, holds X not on main.</summary>
    private (string A, string X) StaleRepo()
    {
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), ".claude/\n");
        Git("add", ".gitignore");
        Git("commit", "-q", "-m", "base");
        var a = Commit("a.txt", "golden work");
        Git("checkout", "-q", "-b", "stale");
        var x = Commit("x.txt", "stale work");
        Git("checkout", "-q", "main");
        return (a, x);
    }

    /// <summary>One pass over backlog item b1 holding <paramref name="commits"/> in <paramref name="state"/>, with <paramref name="record"/>; its writes and the episodes text.</summary>
    private (List<UnshippedWrite> Writes, string Episodes) Pass(string state, IReadOnlyList<string> commits, Ah.Hierarchy.UnshipRecord? record)
    {
        var dir = Path.Combine(_repo, ".claude", "ah2");
        Directory.CreateDirectory(dir);
        var plan = new Ah.Hierarchy.PlanItem("b1", "One", state, "2000-01-01T00:00:00Z", null, null, commits, null, null, null) { Unshipped = record };
        var host = new UnshippedFakeHost(Ah.Platform.PlatformModule.CreateProcessRunner())
        {
            Facts = new UnshippedFacts("w", [new Ah.Hierarchy.WorkItemView(new Ah.Hierarchy.WorkRow(1, string.Empty, Ah.Hierarchy.HierarchyModule.BacklogStream, "b1", null, null, null, 0), plan)], new Dictionary<string, long>(), [], new HashSet<string>(), new HashSet<string>()),
        };
        string? text = null;
        var episodes = WatchModule.CreateAlarmEpisodes(() => text, t => text = t, () => DateTimeOffset.UtcNow);
        WatchModule.CheckUnshipped(host, episodes, () => DateTimeOffset.UtcNow, [new StallTeam("tm", dir, _repo, null, "sess")]);
        Assert.Empty(host.Journalled);
        return (host.Writes, text ?? string.Empty);
    }

    private static Ah.Hierarchy.UnshipRecord TeamRecord(string x) => new("stale", x, [x], 1, "awaiting-merge", "left", "team", null, null);

    /// <summary>unshipped-repair (ah2-1278): a done item whose own commit is on golden stays done and is stamped, though a stale branch holding it has unshipped work.</summary>
    [Fact]
    public void ADoneItemWhoseOwnCommitIsOnGoldenIsStampedAndNotReopenedByAStaleBranch()
    {
        var (a, _) = StaleRepo();
        var (writes, text) = Pass("done", [a], null);
        Assert.DoesNotContain(writes, static w => w.Item == "b1");
        Assert.Contains("unshipped-verified|", text, StringComparison.Ordinal);
    }

    /// <summary>The repair: an unshipped item held by a team record of a branch's commits, its own commit on golden, gets one clear that carries no commits.</summary>
    [Fact]
    public void AnUnshippedItemWithATeamRecordAndItsOwnCommitOnGoldenIsClearedWithNoCommits()
    {
        var (a, x) = StaleRepo();
        var clear = Assert.Single(Pass("unshipped", [a], TeamRecord(x)).Writes, static w => w.Item == "b1");
        Assert.Equal(UnshippedWriteKind.Clear, clear.Kind);
        Assert.True(clear.Commits is null or { Count: 0 });
    }

    /// <summary>The negatives: an own commit off golden, and no own commit at all, leave the held item unwritten.</summary>
    [Fact]
    public void NegativeAnOwnCommitOffGoldenOrNoOwnCommitIsNotCleared()
    {
        var (_, x) = StaleRepo();
        Assert.DoesNotContain(Pass("unshipped", [x], TeamRecord(x)).Writes, static w => w.Item == "b1");
        Assert.DoesNotContain(Pass("unshipped", [], TeamRecord(x)).Writes, static w => w.Item == "b1");
    }

    /// <summary>lane-run4 K2 (S5): the branch question's body names the hold and drop commands, filled in; the options stay as they were.</summary>
    [Fact]
    public void TheBranchQuestionNamesTheFilledInHoldCommandAndKeepsItsOptions()
    {
        var (_, x) = StaleRepo();
        var question = Assert.Single(Pass("unshipped", [x], TeamRecord(x) with { Decider = "user" }).Writes, static w => w.Question?.Header == "Work not merged yet (w-1)").Question!;
        Assert.Contains("ah work hold w-1 --branch stale --why \"awaiting-user: <reason>\" --left \"<text>\" --decider user", question.Detail, StringComparison.Ordinal);
        Assert.Contains("ah work drop w-1 --note \"<text>\" --abandon \"<why>\" --decided-by user", question.Detail, StringComparison.Ordinal);
        Assert.Equal(["Merge it", "Keep it for later", "Abandon it (archive)", "Attach to item w-1"], question.Options);
    }

    /// <summary>plain-questions Amendment 1: a record's codes are said in words, its own text stays, and a text that is no code passes as it is.</summary>
    [Fact]
    public void ARecordsCodesAreSaidInWords()
    {
        Assert.Equal("the work waits for your decision (which colour?)", UnshippedQuestion.WhyText("awaiting-user: which colour?"));
        Assert.Equal("the work was paused", UnshippedQuestion.WhyText("paused"));
        Assert.Equal("pausedx", UnshippedQuestion.WhyText("pausedx"));
        Assert.Equal("a recorded commit is not on this branch (abc1234)", UnshippedQuestion.MismatchText("off-branch:abc1234def"));
        Assert.Null(UnshippedQuestion.LeftText(UnshippedQuestion.LeftUnknown));
        Assert.Equal("ship the page", UnshippedQuestion.LeftText("ship the page"));
    }

    /// <summary>b808: only the check's own words are left out; what a person typed is shown, also when it starts like them.</summary>
    [Theory]
    [InlineData("the merge: 3 commit(s) not on origin/main", null)]
    [InlineData("the merge: 1 commit(s) not on the integration branch", null)]
    [InlineData("the merge: wait for Ana's review", "the merge: wait for Ana's review")]
    [InlineData("the merge: 3 commit(s) not on main, and the docs", "the merge: 3 commit(s) not on main, and the docs")]
    [InlineData("done requested", null)]
    [InlineData("done requested: finished", "finished")]
    [InlineData("next requested: the merge: after the freeze", "the merge: after the freeze")]
    [InlineData("drop requested; twin of abc1234 on main", "maybe nothing, as the shared branch already has a commit that looks the same (abc1234 on main)")]
    [InlineData("done requested by Ana", "done requested by Ana")]
    public void WhatIsLeftShowsEveryTypedReason(string left, string? said) => Assert.Equal(said, UnshippedQuestion.LeftText(left));

    private string StuckGit(params string[] argv)
    {
        var r = Ah.Platform.PlatformModule.CreateProcessRunner().Run(new Ah.Abstractions.ProcessRequest(
            ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "-C", _stuckRepo, .. argv],
            Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
            Timeout: TimeSpan.FromSeconds(30)));
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', argv)}: {System.Text.Encoding.UTF8.GetString(r.Stderr.Span)}");
        return System.Text.Encoding.UTF8.GetString(r.Stdout.Span).Trim();
    }

    /// <summary>
    /// Three passes over branch <c>stuck</c>, whose classification git always fails, and item b1 whose unshipped record names it; with
    /// <paramref name="live"/>, the user is already asked about <c>stuck</c> (its branch episode holds a question key) from the second pass.
    /// The text of the "cannot classify" question, or null when none was parked.
    /// </summary>
    private string? CannotClassify(bool live)
    {
        StuckGit("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_stuckRepo, ".gitignore"), ".claude/\n");
        StuckGit("add", ".gitignore");
        StuckGit("commit", "-q", "-m", "base");
        StuckGit("checkout", "-q", "-b", "stuck");
        File.WriteAllText(Path.Combine(_stuckRepo, "s.txt"), "s\n");
        StuckGit("add", "s.txt");
        StuckGit("commit", "-q", "-m", "stuck work");
        var tip = StuckGit("rev-parse", "HEAD");
        StuckGit("checkout", "-q", "main");
        var dir = Path.Combine(_stuckRepo, ".claude", "ah2");
        Directory.CreateDirectory(dir);

        var record = new Ah.Hierarchy.UnshipRecord("stuck", tip, [tip], 1, "awaiting-merge", "x", "team", null, null);
        var plan = new Ah.Hierarchy.PlanItem("b1", "One", "unshipped", "2000-01-01T00:00:00Z", null, null, [], null, null, null) { Unshipped = record };
        var host = new UnshippedFakeHost(new FailingTip(tip))
        {
            Facts = new UnshippedFacts("w", [new Ah.Hierarchy.WorkItemView(new Ah.Hierarchy.WorkRow(1, string.Empty, Ah.Hierarchy.HierarchyModule.BacklogStream, "b1", null, null, null, 0), plan)], new Dictionary<string, long>(), [], new HashSet<string>(), new HashSet<string>()),
        };
        string? text = null;
        var at = DateTimeOffset.UtcNow;
        var episodes = WatchModule.CreateAlarmEpisodes(() => text, t => text = t, () => at);
        for (var pass = 0; pass < 3; pass++)
        {
            WatchModule.CheckUnshipped(host, episodes, () => at, [new StallTeam("tm", dir, _stuckRepo, null, "sess")]);
            if (live && pass == 0)
            {
                var repo = Assert.Single(episodes.Keys("unshipped-unclassified|")).Split('|')[1];
                episodes.Put($"unshipped|{repo}|stuck", new JsonObject { ["key"] = "unshipped:asked", ["tip"] = tip });
            }

            at = at.AddHours(1);
        }

        Assert.Empty(host.Journalled);
        return host.Writes.Select(static w => w.Question).FirstOrDefault(static q => q?.Header == "Some work could not be checked")?.Text;
    }

    /// <summary>check-fixes (ah2-1244): a branch the user is already asked about, and an item whose record names it, are not named again in "cannot classify".</summary>
    [Fact]
    public void ALiveBranchEpisodeKeepsTheBranchAndItsItemOutOfCannotClassify() => Assert.Null(CannotClassify(live: true));

    /// <summary>The negative: with no live episode, both the branch and the item are still named.</summary>
    [Fact]
    public void NegativeWithNoLiveEpisodeTheBranchAndTheItemAreNamed()
    {
        var question = CannotClassify(live: false);
        Assert.NotNull(question);
        Assert.Contains("branch stuck", question, StringComparison.Ordinal);
        Assert.Contains("w-1", question, StringComparison.Ordinal);
    }

    /// <summary>The real runner, except that every git call naming <paramref name="tip"/> itself fails (exit 128).</summary>
    private sealed class FailingTip(string tip) : Ah.Abstractions.IProcessRunner
    {
        private readonly Ah.Abstractions.IProcessRunner _inner = Ah.Platform.PlatformModule.CreateProcessRunner();

        public Ah.Abstractions.ProcessResult Run(Ah.Abstractions.ProcessRequest request) =>
            request.Argv.Contains(tip) ? new Ah.Abstractions.ProcessResult(128, null, false, false, default, System.Text.Encoding.UTF8.GetBytes("fatal: x")) : _inner.Run(request);
    }
}
