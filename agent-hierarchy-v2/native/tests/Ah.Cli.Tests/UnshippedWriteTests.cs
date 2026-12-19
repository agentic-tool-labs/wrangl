using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Platform;
using Ah.StateDb;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>
/// ah2-1194 write paths (spec unshipped-tracking Amendment 3): the backlog issuer's <c>unship</c> and <c>abandon</c> args, and the checklist
/// <see cref="PlanInput"/> records, against a temp home's state database through the production composition.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class UnshippedWriteTests : IDisposable
{
    private const string Sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private readonly Sandbox _sandbox = new();
    private readonly ServiceGraph _graph;
    private readonly CliContext _context;
    private readonly string _dir;
    private readonly string _cwd;

    public UnshippedWriteTests()
    {
        var cwd = _cwd = Path.Combine(_sandbox.Root, "repo");
        _dir = Path.Combine(cwd, ".claude", "ah2");
        Directory.CreateDirectory(_dir);
        // adr-120: these tests pin the item-and-question behaviour, the pre-adr-120 settings
        File.WriteAllText(Path.Combine(_dir, "agent-hierarchy.json"), """{"unshipped":{"scope":"all","surface":"needs-you"}}""");
        using (var open = StateDbModule.Open(_sandbox.AhHome, mayCreate: true))
        {
            Assert.Equal(StateDbAvailability.Ready, open.Status.Availability);
        }

        var variables = new Dictionary<string, string?> { ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home, ["WRANGL_HIERARCHY_DIR"] = _dir, ["WRANGL_TEAM_FILE"] = Path.Combine(_dir, "teams", "tm.json") };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, PlatformModule.CreateProcessRunner(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") }, false);
        _context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ah", _sandbox.Executable("install/ah"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private string Git(params string[] argv)
    {
        var r = PlatformModule.CreateProcessRunner().Run(new ProcessRequest(
            ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "-C", _cwd, .. argv],
            Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
            Timeout: TimeSpan.FromSeconds(30)));
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', argv)}: {System.Text.Encoding.UTF8.GetString(r.Stderr.Span)}");
        return System.Text.Encoding.UTF8.GetString(r.Stdout.Span).Trim();
    }

    private string Commit(string file, string text, string subject)
    {
        File.WriteAllText(Path.Combine(_cwd, file), text);
        Git("add", file);
        Git("commit", "-q", "-m", subject);
        return Git("rev-parse", "HEAD");
    }

    /// <summary>A checkout: main with <c>a.txt</c>; <c>feat</c> changes its first line; main then changes its last line (the golden commit).</summary>
    private string Repo()
    {
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_cwd, ".gitignore"), ".claude/\n");
        Commit("a.txt", "one\ntwo\nthree\n", "base");
        Git("checkout", "-q", "-b", "feat");
        Commit("a.txt", "ONE\ntwo\nthree\n", "feat work");
        Git("checkout", "-q", "main");
        return Commit("a.txt", "one\ntwo\nTHREE\n", "golden work");
    }

    private (int Code, string Out, string Err) Work(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = WorkVerb.Run(_context, [.. args, "--cwd", _cwd], stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private PlanItem TeamItem(string slug) => HierarchyModule.ChecklistEntries(_graph.Hierarchy.Progress, _dir, "tm").Single(e => e.Item.Item == slug).Item;

    [Fact]
    public void TheReadVerbCountsTheBranchAndItsDriftNamesTheGoldenItem()
    {
        var golden = Repo();
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("g", "add", "Golden"), new PlanInput("g", "done", Commits: [golden])]).Refused);
        var r = Work("unshipped", "--branch", "feat", "--json");
        Assert.True(r.Code == 0, r.Err);
        var head = JsonText.Parse(r.Out).Member("heads")!.Value.AsArray().Single();
        Assert.Equal(1, head.Member("unshipped_count")!.Value.AsNumber());
        var drift = head.Member("drift")!.Value;
        Assert.Contains(golden, drift.Member("golden_commits")!.Value.AsArray().Select(static c => c.AsString()));
        Assert.Single(drift.Member("golden_items")!.Value.AsArray());

        // the negative: a branch with nothing unshipped has no drift and counts 0
        Git("branch", "same", "main");
        var same = JsonText.Parse(Work("unshipped", "--branch", "same", "--json").Out).Member("heads")!.Value.AsArray().Single();
        Assert.Equal(0, same.Member("unshipped_count")!.Value.AsNumber());
        Assert.Null(same.Member("drift"));
    }

    [Fact]
    public void HoldWritesTheRecordForABacklogRowAndATeamItemAndNegativeNothingUnshippedChangesNothing()
    {
        Repo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        var held = Work("hold", "b1", "--branch", "feat", "--why", "awaiting-user", "--left", "the merge", "--decider", "user");
        Assert.True(held.Code == 0, held.Err);
        var item = BacklogItem("b1");
        Assert.Equal("unshipped", item.State);
        Assert.Equal(("feat", "awaiting-user", "user", 1), (item.Unshipped!.Branch, item.Unshipped.Why, item.Unshipped.Decider, item.Unshipped.Count));
        Assert.Equal(Git("rev-parse", "feat"), item.Unshipped.Tip);

        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x")]).Refused);
        Assert.True(Work("hold", "x", "--branch", "feat", "--why", "paused", "--left", "rework").Code == 0);
        Assert.Equal("unshipped", TeamItem("x").State);

        Git("branch", "same", "main");
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("y", "add", "Do y")]).Refused);
        Assert.Equal(1, Work("hold", "y", "--branch", "same", "--why", "paused", "--left", "x").Code);
        Assert.NotEqual("unshipped", TeamItem("y").State);

        // a branch that does not exist is an input error, not "git unreadable": exit 1, nothing written
        Assert.Equal(1, Work("hold", "y", "--branch", "fet", "--why", "paused", "--left", "x").Code);
        Assert.NotEqual("unshipped", TeamItem("y").State);
    }

    // lane-run4-frictions A: free text gets the decider's code; negative: text that names a code is stored unchanged, whatever the decider
    [Theory]
    [InlineData("waiting for the art", "user", "awaiting-user: waiting for the art")]
    [InlineData(" blocked on x: y ", null, "paused: blocked on x: y")]
    [InlineData("awaiting-mergee", null, "paused: awaiting-mergee")]
    [InlineData("awaiting-user: X", null, "awaiting-user: X")]
    [InlineData("paused", "user", "paused")]
    public void AHoldsFreeTextWhyIsCodedByItsDeciderAndNegativeAKnownCodeIsUnchanged(string why, string? decider, string stored)
    {
        Repo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);

        var held = Work(["hold", "b1", "--branch", "feat", "--why", why, "--left", "x", .. decider is null ? Array.Empty<string>() : ["--decider", decider]]);

        Assert.True(held.Code == 0, held.Err);
        Assert.Equal(stored, BacklogItem("b1").Unshipped!.Why);
        Assert.Contains($"why {stored})", held.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAbandonWithoutADropIsRefused()
    {
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        var abandon = new AbandonRecord("stale", "team:o", null, "ah/x", Sha);
        Assert.False(Write(new JsonObject { ["item"] = "b1", ["note"] = "n", ["abandon"] = HierarchyModule.AbandonJson(abandon) }).Ok);
    }

    [Fact]
    public void HoldWithGoldenUnresolvedStillWritesUnverified()
    {
        Repo();
        Git("branch", "-m", "main", "trunk");
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        var held = Work("hold", "b1", "--branch", "feat", "--why", "paused", "--left", "x");
        Assert.True(held.Code == 0, held.Err);
        Assert.Contains("unverified", held.Err, StringComparison.Ordinal);
        Assert.Equal("unverified: golden-unresolved", BacklogItem("b1").Unshipped!.Why);
    }

    [Fact]
    public void DropAbandonWritesTheRecordAndNegativeTheUserAsDeciderNeedsAnAnsweredQuestion()
    {
        Repo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.Equal(0, Backlog("add", "Two", "--cwd", _cwd).Code);
        Assert.True(Work("hold", "b1", "--branch", "feat", "--why", "paused", "--left", "x").Code == 0);
        Assert.True(Work("hold", "b2", "--branch", "feat", "--why", "paused", "--left", "x").Code == 0);

        var refused = Work("drop", "b2", "--note", "gone", "--abandon", "stale", "--decided-by", "user", "--answer", "q99");
        Assert.Equal(2, refused.Code);
        Assert.Equal("unshipped", BacklogItem("b2").State);

        var dropped = Work("drop", "b1", "--note", "gone", "--abandon", "stale", "--decided-by", "team");
        Assert.True(dropped.Code == 0, dropped.Err);
        Assert.Equal("dropped", BacklogItem("b1").State);
        var row = BacklogHistory("b1").Last(r => r.Member("event")?.AsString() == "drop");
        Assert.Equal(Git("rev-parse", "feat"), row.Member("abandon")!.Value.Member("tip")!.Value.AsString());
        Assert.StartsWith("team:", row.Member("abandon")!.Value.Member("decided_by")!.Value.AsString(), StringComparison.Ordinal);
    }

    /// <summary>needs-you-cards Amendment 3 (F2): a closed card never proves <c>--decided-by user</c>; the same card answered does.</summary>
    [Fact]
    public void AClosedCardIsNoUsersAnswerForAnAbandon()
    {
        Repo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.True(Work("hold", "b1", "--branch", "feat", "--why", "paused", "--left", "x").Code == 0);
        var options = new JsonArray { new JsonObject { ["label"] = "Abandon it (archive)" }, new JsonObject { ["label"] = "Keep it held (say why)" } };
        var question = new JsonObject { ["question"] = "Merge it?", ["header"] = "h", ["multiSelect"] = false, ["options"] = options };
        _graph.Hierarchy.StateCalls.AppendParkedQuestion(_dir, ParkedQuestions.ParkedLine("q1", "2026-10-26T01:09:00.000Z", "tm", null, null, 0, question, null, "none"));
        Assert.True(ParkedQuestions.Close(_graph.Io.Files, _graph.Hierarchy, _dir, "q1", "2026-10-27T00:00:00.000Z", "ah:sweep", "settled"));

        var refused = Work("drop", "b1", "--note", "gone", "--abandon", "stale", "--decided-by", "user", "--answer", "q1");
        Assert.Equal(2, refused.Code);
        Assert.Equal("unshipped", BacklogItem("b1").State);

        // negative: once the user answers it, the same card is proof
        ParkedQuestions.Answer(_graph.Hierarchy.StateCalls, _dir, "q1", "2026-10-28T00:00:00.000Z", ["Abandon it (archive)"], "w", "op");
        var dropped = Work("drop", "b1", "--note", "gone", "--abandon", "stale", "--decided-by", "user", "--answer", "q1");
        Assert.True(dropped.Code == 0, dropped.Err);
    }

    // ah2-1384 S3 test 1: no branch resolves, so the abandon records the held sha as detached:<sha7>, and the next pass asks nothing
    [Fact]
    public void DropAbandonWithNoBranchRecordsTheHeldCommitAndTheNextPassAsksNothing()
    {
        Repo();
        Git("branch", "-D", "feat");
        Git("checkout", "-q", "-b", "wip");
        var sha = Commit("w.txt", "wip\n", "wip");
        Git("checkout", "-q", "main");
        Git("branch", "-D", "wip");
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.True(Write(new JsonObject { ["item"] = "b1", ["unship"] = HierarchyModule.UnshipJson(new UnshipRecord("gone", sha, [sha], 1, "awaiting-merge", "the merge", "team", null, null)) }).Ok);

        var dropped = Work("drop", "b1", "--note", "gone", "--abandon", "superseded", "--decided-by", "team");

        Assert.True(dropped.Code == 0, dropped.Err);
        Assert.EndsWith($" dropped, abandoned (no branch; recorded commit {sha[..7]}: superseded)\n", dropped.Out, StringComparison.Ordinal);
        var abandon = BacklogHistory("b1").Last(static r => r.Member("event")?.AsString() == "drop").Member("abandon")!.Value;
        Assert.Equal(("detached:" + sha[..7], sha), (abandon.Member("branch")!.Value.AsString(), abandon.Member("tip")!.Value.AsString()));

        var host = new Ah.Cli.Composition.BareHost(_graph, new Ah.Cli.Composition.StallHost(_graph, _sandbox.AhHome, () => true, () => null));
        string? episodes = null;
        Ah.Watch.WatchModule.CheckUnshipped(host, Ah.Watch.WatchModule.CreateAlarmEpisodes(() => episodes, t => episodes = t, () => DateTimeOffset.UtcNow), () => DateTimeOffset.UtcNow, [new Ah.Watch.StallTeam("tm", _dir, _cwd, "orchestrator@tm", "sess")]);
        var home = _graph.Hierarchy.Messages.TeamHome(_dir, null, "tm") is { Length: > 0 } h ? h : _dir;
        Assert.False(_graph.Io.Files.ReadAskLog(ParkedQuestions.PathIn(home)).TryLines(out var lines) && lines.Any(static l => l.Contains("\"parked\"", StringComparison.Ordinal)));
    }

    // ah2-1384 S3 test 2: no branch and no recorded commit: the abandon has nothing git holds, so the item is dropped as a plain drop
    [Fact]
    public void DropAbandonWithNoBranchAndNoCommitDropsTheItem()
    {
        Repo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);

        var dropped = Work("drop", "b1", "--note", "gone", "--abandon", "superseded", "--decided-by", "team", "--answer", "q7");

        Assert.True(dropped.Code == 0, dropped.Err);
        Assert.Equal("dropped", BacklogItem("b1").State);
        Assert.Contains("the abandon had no commit to record", dropped.Out, StringComparison.Ordinal);
        var row = BacklogHistory("b1").Last(static r => r.Member("event")?.AsString() == "drop");
        Assert.Null(row.Member("abandon"));
        // Amendment 2 A2.3: the answer rides in the note beside the why
        Assert.EndsWith("abandoned: superseded (answer q7)", row.Member("note")!.Value.AsString(), StringComparison.Ordinal);
    }

    // Amendment 2 A2.1: no branch and a recorded sha that resolves nowhere: the explicit abandon still leaves the item dropped
    [Fact]
    public void DropAbandonWithNoBranchAndAnUnresolvableCommitLeavesTheItemDropped()
    {
        Repo();
        Git("branch", "-D", "feat");
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        var done = Work("done", "b1", "--note", "x", "--commit", "deadbee");
        Assert.True(done.Code == 0, done.Err);
        // the precondition of F1(a): the item records the unresolvable sha and no full one
        var before = BacklogItem("b1");
        Assert.NotEqual("dropped", before.State);
        Assert.Contains("deadbee", before.Commits.Concat(before.Unshipped?.Unshipped ?? []));
        Assert.DoesNotContain(before.Commits.Concat(before.Unshipped?.Unshipped ?? []), static s => s.Length == 40);

        var dropped = Work("drop", "b1", "--note", "gone", "--abandon", "superseded", "--decided-by", "team");

        Assert.True(dropped.Code == 0, dropped.Err);
        Assert.Equal("dropped", BacklogItem("b1").State);
        Assert.Contains("the abandon had no commit to record", dropped.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainDropRoutesLikeDoneAndNeedsANote()
    {
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.Equal(2, Work("drop", "b1").Code);
        var dropped = Work("drop", "b1", "--note", "not needed");
        Assert.True(dropped.Code == 0, dropped.Err);
        Assert.Equal("dropped", BacklogItem("b1").State);
        Assert.Equal(2, Work("drop", "b1", "--note", "x", "--decided-by", "team").Code); // decided-by without abandon
    }

    [Fact]
    public void S3aBacklogDoneOnAnUnshippedBranchIsWrittenUnshippedWithAWarningAndNegativeAShippedCommitStaysDone()
    {
        var golden = Repo();
        var feat = Git("rev-parse", "feat");
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.Equal(0, Backlog("add", "Two", "--cwd", _cwd).Code);

        var done = Backlog("done", "b1", "--commit", feat, "--cwd", _cwd);
        Assert.True(done.Code == 0, done.Err);
        Assert.Contains("unshipped (awaiting-merge)", done.Err, StringComparison.Ordinal);
        var item = BacklogItem("b1");
        Assert.Equal("unshipped", item.State);
        Assert.Equal(("feat", feat, 1), (item.Unshipped!.Branch, item.Unshipped.Tip, item.Unshipped.Count));

        Assert.Equal(0, Backlog("done", "b2", "--commit", golden, "--cwd", _cwd).Code);
        Assert.Equal("done", BacklogItem("b2").State);
    }

    [Fact]
    public void S3cGoldenUnresolvedStillWritesTheDoneAsUnverified()
    {
        Repo();
        var feat = Git("rev-parse", "feat");
        Git("branch", "-m", "main", "trunk");
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        var done = Backlog("done", "b1", "--commit", feat, "--cwd", _cwd);
        Assert.True(done.Code == 0, done.Err);
        Assert.Equal("unverified: golden-unresolved", BacklogItem("b1").Unshipped!.Why);
    }

    [Fact]
    public void S3eADoneIssuedWithoutAShipCheckIsNotClassifiedAndNegativeOutsideACheckoutTheCheckIsOff()
    {
        Repo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        var args = new JsonObject { ["dir"] = _dir, ["by"] = "o", ["item"] = "b1", ["done"] = true, ["done_note"] = "x" };
        Assert.True(_graph.Writer.Invoke("progress", HierarchyModule.BacklogWriteOp, JsonText.ToUtf8(args, 0), _graph.Hierarchy.Messages.PoolContext(_dir), new StateCallOptions(OperationId: Guid.NewGuid().ToString("N"))).Ok);
        Assert.Equal("unverified: not-classified", BacklogItem("b1").Unshipped!.Why);

        // the negative: a runner, and a dir in no checkout, writes the done as asked
        Directory.Delete(Path.Combine(_cwd, ".git"), recursive: true);
        Assert.Equal(0, Backlog("add", "Two", "--cwd", _cwd).Code);
        Assert.Equal(0, Backlog("done", "b2", "--note", "outside", "--cwd", _cwd).Code);
        Assert.Equal("done", BacklogItem("b2").State);
    }

    // Amendment 8: a write with no runner in a checkout is loud; the explicit no-git flag is the only off inside one
    [Fact]
    public void A8NoRunnerWritesUnverifiedNoRunnerAndNegativeTheNoGitFlagIsOff()
    {
        Repo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.True(Write(new JsonObject { ["item"] = "b1", ["done"] = true, ["done_note"] = "x" }).Ok);
        Assert.Equal("unverified: no-runner", BacklogItem("b1").Unshipped!.Why);
        Assert.True(HierarchyModule.ShipCheck(null, _dir, null, [], null, HierarchyModule.ShipBudget, noGit: true).Get("off")!.Value.AsBool());
    }

    [Fact]
    public void S3bChecklistDoneOnAnUnshippedBranchIsClassifiedAndNegativeAShippedCommitStaysDone()
    {
        var golden = Repo();
        var feat = Git("rev-parse", "feat");
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x"), new PlanInput("y", "add", "Do y")]).Refused);

        var done = progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done", Commits: [feat])]);
        Assert.Null(done.Refused);
        Assert.Contains("unshipped (awaiting-merge)", done.Warning, StringComparison.Ordinal);
        var x = TeamItem("x");
        Assert.Equal(("unshipped", "awaiting-merge", feat), (x.State, x.Unshipped!.Why, x.Unshipped.Tip));

        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("y", "done", Commits: [golden])]).Refused);
        Assert.Equal("done", TeamItem("y").State);
    }

    // ah2-1331: a done on a user's hold still off golden keeps the user's why and left; negative: a team hold's are rebuilt from the event
    [Fact]
    public void ADoneOnAUsersHoldOffGoldenKeepsItsWhyAndLeftAndNegativeATeamHoldsAreRebuilt()
    {
        Repo();
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("b", "add", "Do b"), new PlanInput("c", "add", "Do c")]).Refused);
        foreach (var (id, decider) in new[] { ("b", "user"), ("c", "team") })
        {
            var held = Work("hold", id, "--branch", "feat", "--why", "awaiting-user: X", "--left", "rework", "--decider", decider);
            Assert.True(held.Code == 0, held.Err);
            Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput(id, "done", Note: "finished")]).Refused);
        }

        var b = TeamItem("b");
        Assert.Equal(("unshipped", "user", "awaiting-user: X", "rework"), (b.State, b.Unshipped!.Decider, b.Unshipped.Why, b.Unshipped.Left));
        var c = TeamItem("c");
        Assert.Equal(("unshipped", "team", "awaiting-merge", "done requested: finished"), (c.State, c.Unshipped!.Decider, c.Unshipped.Why, c.Unshipped.Left));

        // AM1.1 negative: on an unverified path (golden unresolved, no tip) a done on the user's hold is not refused; its why is rebuilt as unverified
        Git("branch", "-m", "main", "trunk");
        var unverified = progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("b", "done", Note: "again")]);
        Assert.Null(unverified.Refused);
        b = TeamItem("b");
        Assert.Equal(("unshipped", "user"), (b.State, b.Unshipped!.Decider));
        Assert.StartsWith("unverified: ", b.Unshipped.Why, StringComparison.Ordinal);
    }

    // hold-stops-unshipped §3.2: a user's hold records the tip it covers; negative: a later done after a new commit moves tip, never held_tip
    [Fact]
    public void AUsersHoldRecordsItsHeldTipAndNegativeADoneAfterANewCommitKeepsTheOldOne()
    {
        Repo();
        var progress = _graph.Hierarchy.Progress;
        var held = Git("rev-parse", "feat");
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("b", "add", "Do b")]).Refused);
        var hold = Work("hold", "b", "--branch", "feat", "--why", "awaiting-user", "--left", "rework", "--decider", "user");
        Assert.True(hold.Code == 0, hold.Err);
        Assert.Equal((held, held), (TeamItem("b").Unshipped!.Tip, TeamItem("b").Unshipped!.HeldTip));

        Git("checkout", "-q", "feat");
        var moved = Commit("c.txt", "c\n", "more work");
        Git("checkout", "-q", "main");
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("b", "done", Note: "finished")]).Refused);

        var b = TeamItem("b");
        Assert.Equal(("unshipped", "user", moved, held), (b.State, b.Unshipped!.Decider, b.Unshipped.Tip, b.Unshipped.HeldTip));
    }

    [Fact]
    public void A61AVanishedRecordedIdIsAMismatchNotAHoldAndNegativeTheBranchStillDecides()
    {
        Repo();
        Git("branch", "same", "main");
        const string Gone = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x"), new PlanInput("y", "add", "Do y")]).Refused);
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "review", Branch: "same"), new PlanInput("y", "review", Branch: "feat")]).Refused);

        // the branch's content is on golden: done, with the vanished id named
        var x = progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done", Commits: [Gone])]);
        Assert.Null(x.Refused);
        Assert.Equal("done", TeamItem("x").State);
        Assert.Contains("not-found:" + Gone, x.Warning, StringComparison.Ordinal);

        // the negative: the branch holds a commit not on golden, so the item is held by the branch, not by the vanished id
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("y", "done", Commits: [Gone])]).Refused);
        var y = TeamItem("y");
        Assert.Equal("unshipped", y.State);
        Assert.Equal([Git("rev-parse", "feat")], y.Unshipped!.Unshipped);

        // A10.3: once the branch reaches golden, the done that clears the item says how
        Git("merge", "-q", "--no-edit", "feat");
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("y", "done")]).Refused);
        Assert.Contains("shipped: ancestor", TeamItem("y").Note, StringComparison.Ordinal);
    }

    // unshipped-repair AM1.1: one own commit git cannot find, beside one on golden, drops the own-commits rule: the branch decides
    [Fact]
    public void AM11AFoundOwnCommitOnGoldenBesideAMissingOneLetsTheBranchDecide()
    {
        var golden = Repo();
        const string Gone = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("y", "add", "Do y"), new PlanInput("y", "review", Branch: "feat")]).Refused);
        var done = progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("y", "done", Commits: [golden, Gone])]);
        Assert.Null(done.Refused);
        Assert.Equal("unshipped", TeamItem("y").State);
        Assert.Contains("not-found:" + Gone, TeamItem("y").Unshipped!.Mismatches!);
    }

    // 10qo F2: queueing a new item is not moving work back (§5 E2); the negative: moving a started item back is classified
    [Fact]
    public void ANewItemQueuedOnAnUnshippedBranchStaysNextAndNegativeAStartedOneMovedBackIsHeld()
    {
        Repo();
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("n", "add", "Do n", Branch: "feat"), new PlanInput("n", "next")]).Refused);
        Assert.Equal("next", TeamItem("n").State);

        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("m", "add", "Do m"), new PlanInput("m", "review", Branch: "feat")]).Refused);
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("m", "next")]).Refused);
        Assert.Equal("unshipped", TeamItem("m").State);
    }

    // A6.5: golden's own local name is never the item's branch; the item is judged by its recorded commits
    [Fact]
    public void A65AnItemOnGoldensLocalNameIsJudgedByItsCommitsAndNegativeAnotherBranchHoldsIt()
    {
        var golden = Repo();
        Git("update-ref", "refs/remotes/origin/main", golden);
        Git("config", "ah.releaseRef", "refs/remotes/origin/main");
        Commit("b.txt", "unpushed\n", "local only");
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("g", "add", "G"), new PlanInput("g", "review", Branch: "main"), new PlanInput("h", "add", "H"), new PlanInput("h", "review", Branch: "feat")]).Refused);
        // unshipped-repair (ah2-1278): h records no commit of its own, so its branch decides; with an own commit on golden it would read done
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("g", "done", Commits: [golden]), new PlanInput("h", "done")]).Refused);
        Assert.Equal("done", TeamItem("g").State);
        Assert.Equal("unshipped", TeamItem("h").State);
    }

    // A16.1: a held item's record names its branch and ids; a plain done reads them and stays unshipped until they reach golden
    [Fact]
    public void A161ADoneOnAHeldItemStaysUnshippedAndNegativeDoneOnceOnGolden()
    {
        Repo();
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x")]).Refused);
        Assert.Equal(0, Work("hold", "x", "--branch", "feat", "--why", "paused", "--left", "rework").Code);
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done")]).Refused);
        Assert.Equal("unshipped", TeamItem("x").State);

        Git("merge", "-q", "--no-edit", "feat");
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done")]).Refused);
        Assert.Equal("done", TeamItem("x").State);
    }

    /// <summary>The <see cref="Repo"/> checkout plus <c>stale</c>, cut from golden after the golden commit A, with one commit X not on golden.</summary>
    private (string A, string X) StaleRepo()
    {
        var a = Repo();
        Git("checkout", "-q", "-b", "stale");
        var x = Commit("x.txt", "x\n", "stale work");
        Git("checkout", "-q", "main");
        return (a, x);
    }

    private JsonObject Check(IReadOnlyList<string> commits, UnshipRecord? record = null, ShipBranchHints? hints = null) =>
        HierarchyModule.ShipCheck(_graph.Runner, _dir, new PlanItem("i", "I", record is null ? "done" : "unshipped", "2000-01-01T00:00:00Z", null, null, commits, null, null, null) { Unshipped = record }, [], hints, HierarchyModule.ShipBudget);

    private static List<string> Shas(JsonObject check, string key) => [.. check.Get(key)!.Value.AsArray().Select(static c => c.Member("sha")!.Value.AsString())];

    private static List<string> Held(JsonObject check) =>
        [.. check.Get("branch_commits")!.Value.AsArray().Concat(check.Get("recorded_tiers")!.Value.AsArray())
            .Where(static c => !HierarchyModule.ShipClears(Enum.Parse<ShipTier>(c.Member("tier")!.Value.AsString(), true))).Select(static c => c.Member("sha")!.Value.AsString())];

    // unshipped-repair (ah2-1278): an item with commits of its own is judged by them alone, never by a branch that merely contains them
    [Fact]
    public void AnOwnCommitOnGoldenIsDoneThoughAStaleBranchHoldingItHasUnshippedWork()
    {
        var (a, _) = StaleRepo();
        var check = Check([a]);
        Assert.Null(check.Get("unverified"));
        Assert.Equal("stale", check.Get("branch")!.Value.AsString());
        Assert.Empty(Shas(check, "branch_commits"));
        Assert.Empty(Held(check));

        // the write path: a done is written done, no unship
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        var done = Backlog("done", "b1", "--commit", a, "--cwd", _cwd);
        Assert.True(done.Code == 0, done.Err);
        Assert.DoesNotContain("unshipped", done.Err, StringComparison.Ordinal);
        Assert.Equal("done", BacklogItem("b1").State);
    }

    // the negatives: an own commit off golden holds; of mixed own commits only the one off golden holds
    [Fact]
    public void NegativeAnOwnCommitOffGoldenHoldsAndOfMixedOwnCommitsOnlyTheOneOffGolden()
    {
        var (a, x) = StaleRepo();
        Assert.Equal([x], Held(Check([x])));
        Assert.Equal([x], Held(Check([a, x])));
        Assert.Empty(Shas(Check([a, x]), "branch_commits"));
    }

    // logged commits stand in for own commits only when the fold and the write record none
    [Fact]
    public void LoggedCommitsStandInForNoOwnCommitsAndNegativeALoggedCommitOffGoldenHolds()
    {
        var (a, x) = StaleRepo();
        var onGolden = Check([], hints: new ShipBranchHints(null, null, [a]));
        Assert.Empty(Held(onGolden));
        Assert.Empty(Shas(onGolden, "branch_commits"));
        Assert.Equal([x], Held(Check([], hints: new ShipBranchHints(null, null, [x]))));
    }

    // A16.1 as amended: a user's record counts beside own commits; a team record does not, though the write still names its ids as classified
    [Fact]
    public void AUserRecordCountsBesideOwnCommitsAndNegativeATeamRecordDoesNot()
    {
        var (a, x) = StaleRepo();
        UnshipRecord Rec(string decider) => new("stale", x, [x], 1, "awaiting-merge", "left", decider, null, null);
        Assert.Equal([x], Held(Check([a], Rec("user"))));

        var team = Check([a], Rec("team"));
        Assert.Empty(Held(team));
        Assert.Contains(x, team.Get("recorded")!.Value.AsArray().Select(static s => s.AsString()));
    }

    // no own commit and no logged commit: the record and its branch decide, as before
    [Fact]
    public void NoOwnCommitIsJudgedByTheRecordAndItsBranchAsBefore()
    {
        var (_, x) = StaleRepo();
        var check = Check([], new UnshipRecord("stale", x, [x], 1, "awaiting-merge", "left", "team", null, null));
        Assert.Equal([x], Shas(check, "branch_commits"));
        Assert.Contains(x, Held(check));
    }

    // the write path: a team hold clears once the own commit is on golden (Q2); negative: a user hold stays
    [Fact]
    public void ADoneOverATeamHoldClearsWhenTheOwnCommitIsOnGoldenAndNegativeAUserHoldStays()
    {
        var (a, _) = StaleRepo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.Equal(0, Backlog("add", "Two", "--cwd", _cwd).Code);
        foreach (var (id, decider) in new[] { ("b1", "team"), ("b2", "user") })
        {
            Assert.Equal(0, Backlog("done", id, "--commit", a, "--cwd", _cwd).Code);
            var held = Work("hold", id, "--branch", "stale", "--why", "paused", "--left", "rework", "--decider", decider);
            Assert.True(held.Code == 0, held.Err);
            Assert.Equal("unshipped", BacklogItem(id).State);
            Assert.Equal(0, Backlog("done", id, "--cwd", _cwd).Code);
        }

        Assert.Equal("done", BacklogItem("b1").State);
        Assert.Equal("unshipped", BacklogItem("b2").State);
    }

    // the dry run lists what the next pass would do per item and writes nothing; negative: a user hold stays
    [Fact]
    public void TheRecheckDryRunListsWouldClearAndStaysAndWritesNothing()
    {
        var (a, _) = StaleRepo();
        Assert.Equal(0, Backlog("add", "One", "--cwd", _cwd).Code);
        Assert.Equal(0, Backlog("add", "Two", "--cwd", _cwd).Code);
        foreach (var (id, decider) in new[] { ("b1", "team"), ("b2", "user") })
        {
            Assert.Equal(0, Backlog("done", id, "--commit", a, "--cwd", _cwd).Code);
            Assert.Equal(0, Work("hold", id, "--branch", "stale", "--why", "paused", "--left", "rework", "--decider", decider).Code);
        }

        var before = (BacklogHistory("b1").Count, BacklogHistory("b2").Count);
        var r = Work("unshipped", "--recheck", "--json");
        Assert.True(r.Code == 0, r.Err);
        var items = JsonText.Parse(r.Out).Member("items")!.Value.AsArray().ToDictionary(static i => i.Member("id")!.Value.AsString(), static i => i);
        Assert.Equal(2, items.Count);
        var one = items.Single(static i => i.Value.Member("verdict")!.Value.AsString() == "would clear").Value;
        Assert.Equal("own commits on main", one.Member("reason")!.Value.AsString());
        Assert.Equal("shipped", one.Member("own")!.Value.AsArray().Single().Member("tier")!.Value.AsString());
        Assert.Equal("user hold", items.Single(static i => i.Value.Member("verdict")!.Value.AsString() == "stays").Value.Member("reason")!.Value.AsString());

        Assert.Contains("would clear: own commits on main", Work("unshipped", "--recheck").Out, StringComparison.Ordinal);
        Assert.Equal(before, (BacklogHistory("b1").Count, BacklogHistory("b2").Count));
        Assert.Equal(("unshipped", "unshipped"), (BacklogItem("b1").State, BacklogItem("b2").State));
    }

    // A16.2: a held commit no branch holds is written unverified: no-branch, never a refused write
    [Fact]
    public void A162ACommitOnNoBranchIsUnverifiedNoBranchAndTheWriteSucceeds()
    {
        Repo();
        var dangling = Git("commit-tree", Git("rev-parse", "feat^{tree}"), "-p", "main", "-m", "dangling");
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("z", "add", "Do z")]).Refused);
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("z", "done", Commits: [dangling[..10]])]).Refused);
        Assert.Equal("unverified: no-branch", TeamItem("z").Unshipped!.Why);
        Assert.Equal([dangling], TeamItem("z").Unshipped!.Unshipped);

        // 1brb F1: the ids stay in the record, so a second done still finds them off golden
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("z", "done")]).Refused);
        Assert.Equal("unshipped", TeamItem("z").State);
    }

    // 1brb F1: hold, delete the branch, done twice: the ids (a short one resolved to full) stay in the record, so neither done clears it
    [Fact]
    public void AHeldItemWhoseBranchIsDeletedKeepsItsIdsAndNegativeASecondDoneStaysUnshipped()
    {
        Repo();
        var tip = Git("rev-parse", "feat");
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x")]).Refused);
        Assert.Equal(0, Work("hold", "x", "--branch", "feat", "--why", "paused", "--left", "rework").Code);
        Git("branch", "-D", "feat");

        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done", Commits: [tip[..10]])]).Refused);
        Assert.Equal(("unshipped", "unverified: no-branch"), (TeamItem("x").State, TeamItem("x").Unshipped!.Why));
        Assert.Equal([tip], TeamItem("x").Unshipped!.Unshipped);

        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done")]).Refused);
        Assert.Equal("unshipped", TeamItem("x").State);
    }

    // 1qtr F1: a recorded work tree that is no longer a checkout falls through to the pool; the check is not turned off
    [Fact]
    public void AStaleRecordedWorkTreeFallsThroughAndNegativeItIsNeverOff()
    {
        Repo();
        var gone = Directory.CreateDirectory(Path.Combine(_sandbox.Root, "gone-tree")).FullName;
        var check = HierarchyModule.ShipCheck(_graph.Runner, _dir, null, [], null, HierarchyModule.ShipBudget, workTree: gone);
        Assert.Null(check.Get("off"));
        Assert.Equal("main", check.Get("golden_ref")!.Value.AsString());
    }

    // A20.2: a hierarchy dir not yet created is checked from its nearest existing ancestor, never unverified by a git-error 127
    [Fact]
    public void A202ACheckFromAMissingHierarchyDirIsClassified()
    {
        Repo();
        var missing = Path.Combine(_dir, "not-yet", "ah2");
        var check = HierarchyModule.ShipCheck(_graph.Runner, missing, null, [], null, HierarchyModule.ShipBudget);
        Assert.Null(check.Get("unverified"));
        Assert.Equal("main", check.Get("golden_ref")!.Value.AsString());
    }

    // b607: a deleted repository turns the check off even inside another one; a removed linked tree of a living repository never does
    [Fact]
    public void B607ADeletedRepositoryInsideAnotherIsOffAndARemovedLinkedTreeIsNot()
    {
        Repo();
        var gone = HierarchyModule.ShipCheck(_graph.Runner, Path.Combine(_cwd, "gone", ".claude", "ah2"), null, [], null, HierarchyModule.ShipBudget);
        Assert.True(gone.Get("off") is { IsTruthy: true });

        var tree = HierarchyModule.ShipCheck(_graph.Runner, Path.Combine(_cwd, ".claude", "worktrees", "x", ".claude", "ah2"), null, [], null, HierarchyModule.ShipBudget);
        Assert.Null(tree.Get("off"));
        Assert.Equal("main", tree.Get("golden_ref")!.Value.AsString());
    }

    [Fact]
    public void A62OnlyNotAGitRepositoryTurnsTheCheckOff()
    {
        Repo();
        static FakeProcessRunner Failing(string stderr) => new() { Result = _ => new ProcessResult(128, null, false, false, default, System.Text.Encoding.UTF8.GetBytes(stderr)) };
        var dubious = HierarchyModule.ShipCheck(Failing("fatal: detected dubious ownership in repository"), _dir, null, [], null, HierarchyModule.ShipBudget);
        Assert.Equal("git-error 128", dubious.Get("unverified")!.Value.AsString());
        var outside = HierarchyModule.ShipCheck(Failing("fatal: not a git repository (or any of the parent directories): .git"), _dir, null, [], null, HierarchyModule.ShipBudget);
        Assert.True(outside.Get("off")!.Value.AsBool());
    }

    [Fact]
    public void S3dImportReplayIsWrittenAsGiven()
    {
        Repo();
        var feat = Git("rev-parse", "feat");
        var rows = new JsonArray
        {
            new JsonObject { ["ts"] = "2026-12-05T00:00:00Z", ["item"] = "z", ["event"] = "add", ["title"] = "Do z", ["by"] = "o" },
            new JsonObject { ["ts"] = "2026-12-05T00:00:01Z", ["item"] = "z", ["event"] = "done", ["commits"] = new JsonArray { feat }, ["by"] = "o" },
        };
        var appended = _graph.Hierarchy.StateCalls.Progress("plan-append", new JsonObject { ["dir"] = _dir, ["team"] = "tm", ["stream"] = "imp", ["checklist"] = false, ["rows"] = rows, ["import"] = true });
        Assert.Equal(2, appended.Member("appended")!.Value.AsNumber());
        _graph.Hierarchy.Progress.ForgetPlans();
        Assert.Equal("done", _graph.Hierarchy.Progress.ReadPlan(_dir, "tm", "imp")!.Items.Single().State);
    }

    [Fact]
    public void A51TheProductionCompositionGivesTheChecklistWriteItsRunner()
    {
        var runner = new FakeProcessRunner();
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, new Dictionary<string, string?> { ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home }, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, runner, new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") }, false);
        Assert.Null(graph.Hierarchy.Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("w", "add", "Do w")]).Refused);
        runner.Requests.Clear();
        _ = graph.Hierarchy.Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("w", "done", Note: "n")]);
        Assert.Contains(runner.Requests, r => r.Argv.Contains("rev-parse") && r.Argv.Contains("--show-toplevel"));
    }

    private IReadOnlyList<JsonValue> BacklogHistory(string id)
    {
        using var reader = StateDbModule.OpenReader(_sandbox.AhHome).Reader!;
        return HierarchyModule.BacklogHistory(reader.Query, _dir, id);
    }

    private static readonly UnshipRecord Record = new("ah/x", Sha, [Sha], 1, "paused", "rework", "user", null, null);

    private (int Code, string Out, string Err) Backlog(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = BacklogVerb.Run(_context, args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private StateResult Write(JsonObject args)
    {
        args["dir"] = _dir;
        args["by"] = "o";
        return BacklogWrite.Invoke(_graph.Writer, _graph.Hierarchy.Messages.PoolContext(_dir), args);
    }

    private PlanItem BacklogItem(string id)
    {
        using var reader = StateDbModule.OpenReader(_sandbox.AhHome).Reader!;
        return HierarchyModule.BacklogGet(reader.Query, _dir, id)!.Item;
    }

    [Fact]
    public void TheBacklogIssuerWritesAnUnshipRowAndTheDocKeepsTheRecord()
    {
        Assert.Equal(0, Backlog("add", "One", "--cwd", Path.GetDirectoryName(Path.GetDirectoryName(_dir))!).Code);
        var written = Write(new JsonObject { ["item"] = "b1", ["unship"] = HierarchyModule.UnshipJson(Record) });
        Assert.True(written.Ok, written.Error);
        var item = BacklogItem("b1");
        Assert.Equal("unshipped", item.State);
        Assert.Equal("paused", item.Unshipped!.Why);
        Assert.Null(item.Branch);
        Assert.Equal("ah/x", item.Unshipped.Branch);
    }

    [Fact]
    public void ABadUnshipRecordIsRefusedAndNothingChanges()
    {
        Assert.Equal(0, Backlog("add", "One", "--cwd", Path.GetDirectoryName(Path.GetDirectoryName(_dir))!).Code);
        var record = HierarchyModule.UnshipJson(Record with { Why = "whatever" });
        Assert.False(Write(new JsonObject { ["item"] = "b1", ["unship"] = record }).Ok);
        Assert.NotEqual("unshipped", BacklogItem("b1").State);
    }

    [Fact]
    public void TheBacklogIssuerWritesADropWithItsAbandonRecordAndNegativeOneWithoutAnAnswerForTheUserIsRefused()
    {
        Assert.Equal(0, Backlog("add", "One", "--cwd", Path.GetDirectoryName(Path.GetDirectoryName(_dir))!).Code);
        Assert.Equal(0, Backlog("add", "Two", "--cwd", Path.GetDirectoryName(Path.GetDirectoryName(_dir))!).Code);
        var abandon = HierarchyModule.AbandonJson(new AbandonRecord("stale", "team:o", null, "ah/x", Sha));
        Assert.True(Write(new JsonObject { ["item"] = "b1", ["drop"] = "gone", ["abandon"] = abandon }).Ok);
        Assert.Equal("dropped", BacklogItem("b1").State);

        var unanswered = HierarchyModule.AbandonJson(new AbandonRecord("stale", "user", null, "ah/x", Sha));
        Assert.False(Write(new JsonObject { ["item"] = "b2", ["drop"] = "gone", ["abandon"] = unanswered }).Ok);
        // Amendment 19: terminal is no answer; the user decides only with an answered question id
        var near = HierarchyModule.AbandonJson(new AbandonRecord("stale", "user", "terminal", "ah/x", Sha));
        Assert.False(Write(new JsonObject { ["item"] = "b2", ["drop"] = "gone", ["abandon"] = near }).Ok);
        Assert.NotEqual("dropped", BacklogItem("b2").State);
    }

    [Fact]
    public void ACheckListUnshipAndAbandonCarryTheirRecords()
    {
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x"), new PlanInput("y", "add", "Do y")]).Refused);
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "unship") { Unshipped = Record }]).Refused);
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("y", "drop", Note: "gone") { Abandon = new AbandonRecord("stale", "team:o", null, "ah/y", Sha) }]).Refused);
        Assert.NotNull(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "unship") { Unshipped = Record with { Left = string.Empty } }]).Refused);
    }
}
