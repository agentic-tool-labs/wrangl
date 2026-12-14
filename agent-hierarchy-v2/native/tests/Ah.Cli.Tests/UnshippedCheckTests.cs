using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Platform;
using Ah.StateDb;
using Ah.TestKit;
using Ah.Watch;

namespace Ah.Cli.Tests;

/// <summary>
/// ah2-1194 S5 (spec unshipped-tracking §6, A3.2, A10.2, A11): the periodic check through the production <see cref="BareHost"/> against a
/// temp home's state database and a real git checkout.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class UnshippedCheckTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly ServiceGraph _graph;
    private readonly CliContext _context;
    private readonly string _dir;
    private readonly string _cwd;
    private readonly BareHost _host;
    private readonly IAlarmEpisodes _episodes;
    private readonly StallTeam _team;
    private string? _episodeText;

    public UnshippedCheckTests()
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
        _host = new BareHost(_graph, new StallHost(_graph, _sandbox.AhHome, () => true, () => null));
        _episodes = WatchModule.CreateAlarmEpisodes(() => _episodeText, t => _episodeText = t, () => DateTimeOffset.UtcNow);
        _team = new StallTeam("tm", _dir, _cwd, "orchestrator@tm", "sess");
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

    /// <summary>main with <c>a.txt</c>; <c>feat</c> changes its first line; main then changes its last line.</summary>
    private void Repo()
    {
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_cwd, ".gitignore"), ".claude/\n");
        Commit("a.txt", "one\ntwo\nthree\n", "base");
        Git("checkout", "-q", "-b", "feat");
        Commit("a.txt", "ONE\ntwo\nthree\n", "feat work");
        Git("checkout", "-q", "main");
        Commit("a.txt", "one\ntwo\nTHREE\n", "golden work");
    }

    /// <summary>A branch off main with one commit of <paramref name="subject"/> on a new file; main is checked out again after.</summary>
    private string Branch(string name, string subject)
    {
        Git("checkout", "-q", "-b", name, "main");
        var sha = Commit(name + ".txt", name + "\n", subject);
        Git("checkout", "-q", "main");
        return sha;
    }

    private void Pass() => WatchModule.CheckUnshipped(_host, _episodes, () => DateTimeOffset.UtcNow, [_team]);

    /// <summary>A host as the daemon has it: no WRANGL_HIERARCHY_DIR override, so each work tree's hierarchy dir is derived from the tree.</summary>
    private BareHost DaemonHost()
    {
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, new Dictionary<string, string?> { ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home }, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var daemon = ServiceGraph.Build(PlatformModule.CreateIo(null), env, PlatformModule.CreateProcessRunner(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") }, false);
        return new BareHost(daemon, new StallHost(daemon, _sandbox.AhHome, () => true, () => null));
    }

    /// <summary>A linked work tree with its hierarchy dir, and a team there.</summary>
    private (string Tree, string Dir, StallTeam Team) Linked()
    {
        var tree = Path.Combine(_sandbox.Root, "linked");
        Git("worktree", "add", "-q", tree, "-b", "linked-branch");
        var treeDir = Path.Combine(tree, ".claude", "ah2");
        Directory.CreateDirectory(treeDir);
        return (tree, treeDir, new StallTeam("tm2", treeDir, tree, "orchestrator@tm2", "sess2"));
    }

    private (int Code, string Out, string Err) Work(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = WorkVerb.Run(_context, [.. args, "--cwd", _cwd], stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private string Add(string title, params string[] more)
    {
        var added = Work(["add", title, .. more]);
        Assert.True(added.Code == 0, added.Err);
        return added.Out.Trim();
    }

    private IReadOnlyList<WorkItemView> Items()
    {
        using var reader = StateDbModule.OpenReader(_sandbox.AhHome).Reader!;
        return HierarchyModule.WorkItems(reader.Query, _graph.Hierarchy.Progress, _dir);
    }

    private PlanItem Item(string id)
    {
        using var reader = StateDbModule.OpenReader(_sandbox.AhHome).Reader!;
        var prefix = HierarchyModule.WorkPrefix(reader.Query, _dir) ?? "w";
        return HierarchyModule.WorkItems(reader.Query, _graph.Hierarchy.Progress, _dir).Single(v => HierarchyModule.WorkId(prefix, v.Row.N) == id).Plan!;
    }

    /// <summary>The parked lines of the team's store.</summary>
    private List<JsonValue> Parked()
    {
        var home = _graph.Hierarchy.Messages.TeamHome(_dir, null, "tm") is { Length: > 0 } h ? h : _dir;
        Assert.True(_graph.Io.Files.ReadAskLog(ParkedQuestions.PathIn(home)).TryLines(out var lines));
        return [.. lines.Select(static l => JsonText.Parse(l)).Where(static r => r.Member("kind")?.AsString() == "parked")];
    }

    private static string Key(JsonValue line) => line.Member("unshipped_key") is { IsText: true } k ? k.AsString() : string.Empty;

    private static string Class(JsonValue line) => line.Member("class")!.Value.AsString();

    [Fact]
    public void S5aAnOrphanBranchGetsOneItemAndOneQuestionAndASecondPassWithNothingMovedWritesNothing()
    {
        Repo();
        // negative: a branch whose commit golden holds under another id (T2) is no orphan
        var picked = Branch("dup", "dup work");
        Git("cherry-pick", picked);

        Pass();

        var items = Items();
        var orphan = Assert.Single(items);
        Assert.Equal("unshipped", orphan.Plan!.State);
        Assert.Equal("Unshipped branch feat: 1 commits, no item", orphan.Plan.Title);
        Assert.Equal(("feat", "found-by-check", "user"), (orphan.Plan.Unshipped!.Branch, orphan.Plan.Unshipped.Why, orphan.Plan.Unshipped.Decider));
        var asked = Assert.Single(Parked());
        Assert.StartsWith("unshipped:", Key(asked), StringComparison.Ordinal);
        Assert.Contains(":feat:", Key(asked), StringComparison.Ordinal);
        Assert.Equal("soon", Class(asked));
        // plain-questions: the item's id is only a reference, in the header and in the text, and the title the check wrote itself is not quoted
        var item = Assert.Single(asked.Member("unshipped_items")!.Value.AsArray()).AsString();
        var text = asked.Member("question")!.Value.Member("question")!.Value.AsString();
        Assert.Matches(@"^[a-z0-9]+-[0-9]+$", item);
        Assert.Equal($"Work not merged yet ({item})", asked.Member("question")!.Value.Member("header")!.Value.AsString());
        Assert.DoesNotContain('\n', text);
        Assert.StartsWith("Wrangl, the plugin that runs your agent teams, found work that was never merged into the shared branch (", text, StringComparison.Ordinal);
        Assert.EndsWith($"), and nobody recorded what it is for. Should the team merge it, keep it for later, or abandon it? (Branch: feat, 1 commit; work item: {item})", text, StringComparison.Ordinal);
        // §3.2 through the host path (BareHost.ParkUnshipped): the commit list and why/left/drift lines are the line's detail
        // AM1.3: inside the question object, never top-level
        Assert.Null(asked.Member("detail"));
        var detail = asked.Member("question")!.Value.Member("detail")!.Value.AsString().Split('\n');
        // main holds "golden work" and the cherry-pick: behind 2
        Assert.Equal("Why you are asked: Wrangl's regular check found this branch", detail[0]);
        Assert.Equal("The shared branch has 2 newer commits. Merging would cause no conflicts.", detail[1]);
        Assert.Equal("Work on the branch, by commit:", detail[^5]);
        Assert.Matches(@"^feat work \([0-9a-f]{7}\)$", detail[^4]);
        Assert.Equal("Commands:", detail[^3]);
        Assert.StartsWith("Keep it for later: ah work hold ", detail[^2], StringComparison.Ordinal);
        Assert.StartsWith("Abandon it: ah work drop ", detail[^1], StringComparison.Ordinal);

        Pass();

        Assert.Single(Items());
        Assert.Single(Parked());
        Assert.Equal("unshipped", Assert.Single(Items()).Plan!.State);
    }

    // unshipped-repair AM2.6: a done item never holds its branch; a commit on it naming no item is an orphan, found by the check
    [Fact]
    public void ABranchWhoseOnlyItemIsDoneGetsOneFoundItemAndOneQuestion()
    {
        Repo();
        var golden = Git("rev-parse", "main");
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x"), new PlanInput("x", "review", Branch: "feat")]).Refused);
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done", Commits: [golden])]).Refused);

        Pass();

        Assert.Equal("done", Assert.Single(Items(), static v => v.Row.Item == "x").Plan!.State);
        var found = Assert.Single(Items(), static v => v.Row.Item != "x");
        Assert.Equal(("feat", "found-by-check"), (found.Plan!.Unshipped!.Branch, found.Plan.Unshipped.Why));
        Assert.Contains(":feat:", Key(Assert.Single(Parked())), StringComparison.Ordinal);
    }

    [Fact]
    public void S5bACommitNamingADoneItemMovesItToUnshippedAndNegativeAnUnknownIdMakesANewItem()
    {
        Repo();
        Git("branch", "-D", "feat");
        var id = Add("Thing");
        var done = Work("done", id, "--note", "finished");
        Assert.True(done.Code == 0, done.Err);
        Assert.Equal("done", Item(id).State);
        Branch("late", $"follow-up for {id}");
        Branch("stray", $"work for {id[..id.LastIndexOf('-')]}-999");

        Pass();

        var item = Item(id);
        Assert.Equal("unshipped", item.State);
        Assert.Equal(("late", "steps-after-close"), (item.Unshipped!.Branch, item.Unshipped.Why));
        var stray = Assert.Single(Items(), v => v.Plan?.Title.Contains("stray", StringComparison.Ordinal) == true);
        Assert.Equal("found-by-check", stray.Plan!.Unshipped!.Why);
        Assert.Equal(2, Parked().Count);
        Assert.All(Parked(), p => Assert.Equal("soon", Class(p)));
    }

    [Fact]
    public void S5bNegativeACommitNamingAnOpenItemIsHeldByItWithNoWrite()
    {
        Repo();
        Git("branch", "-D", "feat");
        var id = Add("Open thing");
        Branch("mine", $"step for {id}");

        Pass();

        Assert.Single(Items());
        Assert.NotEqual("unshipped", Item(id).State);
        Assert.Empty(Parked());
    }

    // ah2-1410 B1: an open item whose DONE report recorded the branch commit's short sha holds the branch, with no branch field and no id in the message
    [Fact]
    public void B1AnOpenItemRecordingTheBranchCommitsShortShaHoldsItWithNoWrite()
    {
        Repo();
        Git("branch", "-D", "feat");
        var sha = Branch("mine", "plain step");
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x"), new PlanInput("x", "report", Commits: [sha[..7]])]).Refused);

        Pass();

        Assert.Equal("reported", Assert.Single(Items()).Plan!.State);
        Assert.Empty(Parked());
    }

    // ah2-1410 B1: a done item recording the branch commit gets no found row and no E13 flip; Verify unships it awaiting-merge
    [Fact]
    public void B1ADoneItemRecordingTheBranchCommitIsUnshippedAwaitingMergeWithNoFoundItem()
    {
        Repo();
        Git("branch", "-D", "feat");
        var sha = Branch("mine", "plain step");
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x"), new PlanInput("x", "done", Commits: [sha])]).Refused);

        Pass();

        var item = Assert.Single(Items()).Plan!;
        Assert.Equal(("unshipped", "awaiting-merge"), (item.State, item.Unshipped!.Why));
    }

    [Fact]
    public void S5cASecurityItemReopenedByLateCommitsIsAskedAsABlocker()
    {
        Repo();
        Git("branch", "-D", "feat");
        var id = Add("Fix the hole", "--theme", "security");
        Assert.Equal(0, Work("done", id, "--note", "fixed").Code);
        Branch("hole-late", $"more for {id}");

        Pass();

        Assert.Equal("unshipped", Item(id).State);
        Assert.Equal("blocker", Class(Assert.Single(Parked())));
    }

    [Fact]
    public void A102AnUnshippedItemWhoseBranchReachedGoldenIsClearedAndNegativeATwinOnlyItemStaysUnshipped()
    {
        Repo();
        var merged = Add("Merged");
        Assert.Equal(0, Work("hold", merged, "--branch", "feat", "--why", "awaiting-merge", "--left", "the merge").Code);
        var twin = Add("Twin");
        Git("checkout", "-q", "-b", "twinwork", "main");
        Commit("b.txt", "b\n", "twin work");
        Git("checkout", "-q", "main");
        Assert.Equal(0, Work("hold", twin, "--branch", "twinwork", "--why", "awaiting-merge", "--left", "the merge").Code);
        Git("merge", "-q", "--no-ff", "-m", "merge feat", "feat");
        // golden gets a twin of twinwork's commit: same subject, author and file, other content (T4 only)
        Commit("b.txt", "B\n", "twin work");

        Pass();

        Assert.Equal("done", Item(merged).State);
        Assert.Equal("unshipped", Item(twin).State);
        Assert.Equal(2, Items().Count);
    }

    [Fact]
    public void A123TwoHierarchyDirsOfOneRepositoryMakeOneItemAndOneQuestionInTheMainCheckoutOnly()
    {
        Repo();
        var tree = Path.Combine(_sandbox.Root, "linked");
        Git("worktree", "add", "-q", tree, "-b", "linked-branch");
        var treeDir = Path.Combine(tree, ".claude", "ah2");
        Directory.CreateDirectory(treeDir);
        var linked = new StallTeam("tm2", treeDir, tree, "orchestrator@tm2", "sess2");

        // the linked tree's team first: the main checkout still takes the writes
        WatchModule.CheckUnshipped(_host, _episodes, () => DateTimeOffset.UtcNow, [linked, _team]);

        Assert.Equal("found-by-check", Assert.Single(Items()).Plan!.Unshipped!.Why);
        Assert.Single(Parked());
        using (var reader = StateDbModule.OpenReader(_sandbox.AhHome).Reader!)
        {
            Assert.Empty(HierarchyModule.WorkItems(reader.Query, _graph.Hierarchy.Progress, treeDir));
        }

        var treeHome = _graph.Hierarchy.Messages.TeamHome(treeDir, null, "tm2") is { Length: > 0 } h ? h : treeDir;
        Assert.False(_graph.Io.Files.ReadAskLog(ParkedQuestions.PathIn(treeHome)).TryLines(out var lines) && lines.Any(l => l.Contains("unshipped_key", StringComparison.Ordinal)));
    }

    [Fact]
    public void AQuestionParkedInATeamlessLinkedDirIsSeenAndNegativeOneParkedNowhereIsAsked()
    {
        Repo();
        var tip = Git("rev-parse", "feat");
        var (_, treeDir, _) = Linked();
        var seen = Add("Seen");
        var asked = Add("Asked");
        foreach (var id in new[] { seen, asked })
        {
            Assert.Equal(0, Work("hold", id, "--branch", "feat", "--why", "awaiting-user", "--left", "x", "--decider", "user").Code);
        }

        foreach (var row in new[] { "b1", "b2" })
        {
            var abandon = HierarchyModule.AbandonJson(new AbandonRecord("stale", "team:o", null, "feat", tip));
            Assert.True(BacklogWrite.Invoke(_graph.Writer, _graph.Hierarchy.Messages.PoolContext(_dir), new JsonObject { ["dir"] = _dir, ["by"] = "o", ["item"] = row, ["drop"] = "gone", ["abandon"] = abandon }).Ok);
        }

        // asked earlier in the linked tree's dir, which has no team
        var q = Ah.Watch.UnshippedQuestion.Abandoned(seen, "team:o", "stale", "feat", tip);
        Assert.NotNull(UnshippedPark.Park(_graph, treeDir, null, new Ah.Commands.UnshippedNotice(q.Key, q.Header, q.Text, q.Options, q.Default, q.Class)).Id);

        WatchModule.CheckUnshipped(DaemonHost(), _episodes, () => DateTimeOffset.UtcNow, [_team]);

        Assert.Equal([UnshippedPark.AbandonKey(asked, tip)], Parked().Select(Key).Where(static k => k.StartsWith("abandon:", StringComparison.Ordinal)));
    }

    [Fact]
    public void AMainTeamNamedThroughASymlinkIsStillTheMainCheckoutAndNegativeTheLinkedTeamIsNot()
    {
        Repo();
        var (_, _, linked) = Linked();
        var alias = Path.Combine(_sandbox.Root, "alias");
        Directory.CreateSymbolicLink(alias, _cwd);
        var main = new StallTeam("tm", Path.Combine(alias, ".claude", "ah2") + "/", alias, "orchestrator@tm", "sess");

        // the linked team first: the main checkout, spelled through the link, still takes the item and the question, asked for its team
        WatchModule.CheckUnshipped(DaemonHost(), _episodes, () => DateTimeOffset.UtcNow, [linked, main]);

        Assert.Single(Items());
        Assert.Equal("orchestrator@tm", Assert.Single(Parked()).Member("asked_for")!.Value.AsString());
        Assert.False(_graph.Io.Files.ReadAskLog(ParkedQuestions.PathIn(linked.HierarchyDir)).TryLines(out var lines) && lines.Any(static l => l.Contains("unshipped_key", StringComparison.Ordinal)));
    }

    [Fact]
    public void A18AMainCheckoutWithNoTeamHoldsTheQuestionsAndNegativeTheVerbsParkIsNotAskedAgain()
    {
        Repo();
        var tip = Git("rev-parse", "feat");
        var tree = Path.Combine(_sandbox.Root, "linked");
        Git("worktree", "add", "-q", tree, "-b", "linked-branch");
        var treeDir = Path.Combine(tree, ".claude", "ah2");
        Directory.CreateDirectory(treeDir);
        var linked = new StallTeam("tm2", treeDir, tree, "orchestrator@tm2", "sess2");
        var byVerb = Add("By the verb");
        var byStream = Add("By stream-done");
        foreach (var id in new[] { byVerb, byStream })
        {
            Assert.Equal(0, Work("hold", id, "--branch", "feat", "--why", "awaiting-user", "--left", "x", "--decider", "user").Code);
        }

        // the verb parks in the main checkout's dir for no team; stream-done writes the record only
        Assert.Equal(0, Work("drop", byVerb, "--note", "gone", "--abandon", "stale", "--decided-by", "team").Code);
        var abandon = HierarchyModule.AbandonJson(new AbandonRecord("stale", "team:o", null, "feat", tip));
        Assert.True(BacklogWrite.Invoke(_graph.Writer, _graph.Hierarchy.Messages.PoolContext(_dir), new JsonObject { ["dir"] = _dir, ["by"] = "o", ["item"] = "b2", ["drop"] = "gone", ["abandon"] = abandon }).Ok);
        Assert.Single(Parked());

        // the only team is in the linked tree: the main dir is still read and still asked in
        WatchModule.CheckUnshipped(DaemonHost(), _episodes, () => DateTimeOffset.UtcNow, [linked]);

        var keys = Parked().Select(Key).Where(static k => k.StartsWith("abandon:", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal([UnshippedPark.AbandonKey(byVerb, tip), UnshippedPark.AbandonKey(byStream, tip)], keys);
        Assert.False(_graph.Io.Files.ReadAskLog(ParkedQuestions.PathIn(treeDir)).TryLines(out var lines) && lines.Any(static l => l.Contains("abandon:", StringComparison.Ordinal)));
    }

    [Fact]
    public void A145ATeamAbandonOfUserDecidedWorkIsAskedOnceByThePassAndNegativeTeamDecidedWorkIsNot()
    {
        Repo();
        var tip = Git("rev-parse", "feat");
        var user = Add("User's");
        var team = Add("Team's");
        Assert.Equal(0, Work("hold", user, "--branch", "feat", "--why", "awaiting-user", "--left", "x", "--decider", "user").Code);
        Assert.Equal(0, Work("hold", team, "--branch", "feat", "--why", "paused", "--left", "x", "--decider", "team").Code);
        // written as stream-done --abandon writes it: the record only, no park
        foreach (var (id, row) in new[] { (user, "b1"), (team, "b2") })
        {
            var abandon = HierarchyModule.AbandonJson(new AbandonRecord("stale", "team:o", null, "feat", tip));
            Assert.True(BacklogWrite.Invoke(_graph.Writer, _graph.Hierarchy.Messages.PoolContext(_dir), new JsonObject { ["dir"] = _dir, ["by"] = "o", ["item"] = row, ["drop"] = "gone", ["abandon"] = abandon }).Ok, id);
        }

        Assert.Empty(Parked());

        Pass();
        Pass();

        var notice = Assert.Single(Parked());
        Assert.Equal(UnshippedPark.AbandonKey(user, tip), Key(notice));
    }

    // hold-stops-unshipped §3.3: the user's hold covers the tip it was taken at
    [Fact]
    public void AUsersHoldAtTheBranchTipIsNotAskedOverTwoPasses()
    {
        Repo();
        var id = Add("Held");
        Assert.Equal(0, Work("hold", id, "--branch", "feat", "--why", "awaiting-user", "--left", "x", "--decider", "user").Code);

        Pass();
        Pass();

        Assert.Empty(Parked());
    }

    // §3.3 negative: a commit after the user's hold moves the tip off the held tip, so the branch is asked once
    [Fact]
    public void ACommitAfterAUsersHoldIsAskedExactlyOnce()
    {
        Repo();
        var id = Add("Held");
        Assert.Equal(0, Work("hold", id, "--branch", "feat", "--why", "awaiting-user", "--left", "x", "--decider", "user").Code);
        Git("checkout", "-q", "feat");
        var moved = Commit("c.txt", "c\n", "more work");
        Git("checkout", "-q", "main");

        Pass();
        Pass();

        Assert.EndsWith(":" + moved[..7], Key(Assert.Single(Parked())), StringComparison.Ordinal);
    }

    // §3.3 negative: a team hold is never asked (pins the existing behaviour)
    [Fact]
    public void ATeamHoldIsNotAsked()
    {
        Repo();
        var id = Add("Held");
        Assert.Equal(0, Work("hold", id, "--branch", "feat", "--why", "paused", "--left", "x", "--decider", "team").Code);

        Pass();

        Assert.Null(Item(id).Unshipped!.HeldTip);
        Assert.Empty(Parked());
    }

    // §3.3 negative: a legacy user-decided record with no held tip is asked as before
    [Fact]
    public void ALegacyUserHoldWithoutAHeldTipIsAskedAsBefore()
    {
        Repo();
        var tip = Git("rev-parse", "feat");
        var record = new UnshipRecord("feat", tip, [tip], 1, "awaiting-user", "x", "user", null, null);
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "add", "Do x"), new PlanInput("x", "unship") { Unshipped = record }]).Refused);

        Pass();

        Assert.EndsWith(":" + tip[..7], Key(Assert.Single(Parked())), StringComparison.Ordinal);
    }

    [Fact]
    public void ABranchGitKeepsFailingOnIsNamedInTheRepositoryQuestionAfterTheLimitAndNegativeNotBefore()
    {
        Repo();
        var lost = Branch("broken", "first");
        Git("checkout", "-q", "broken");
        Commit("broken2.txt", "x\n", "second");
        Git("checkout", "-q", "main");
        // the tip resolves, its parent does not: every walk of the branch fails
        File.Delete(Path.Combine(_cwd, ".git", "objects", lost[..2], lost[2..]));

        for (var i = 0; i < UnshippedLimit; i++)
        {
            Pass();
        }

        static bool Unverified(JsonValue l) => Key(l).Contains(":unverified:", StringComparison.Ordinal);
        Assert.DoesNotContain(Parked(), Unverified);

        Pass();

        var question = Assert.Single(Parked(), Unverified);
        Assert.Contains("branch broken", question.Member("question")!.Value.Member("question")!.Value.AsString(), StringComparison.Ordinal);

        // A17.1: the same names ask nothing more; a second branch that starts failing reopens the question
        Pass();
        Assert.Single(Parked(), Unverified);
        var lost2 = Branch("broken2", "first");
        Git("checkout", "-q", "broken2");
        Commit("broken3.txt", "y\n", "second");
        Git("checkout", "-q", "main");
        File.Delete(Path.Combine(_cwd, ".git", "objects", lost2[..2], lost2[2..]));
        for (var i = 0; i <= UnshippedLimit; i++)
        {
            Pass();
        }

        Assert.Equal(2, Parked().Count(Unverified));
    }

    /// <summary>How many passes may fail before the question (<c>UnshippedCheck.UnverifiedPasses</c>, internal to Ah.Watch).</summary>
    private const int UnshippedLimit = 2;

    [Fact]
    public void S5dASecondParkForTheSameBranchAndTipWritesNothing()
    {
        var notice = new Ah.Commands.UnshippedNotice(UnshippedPark.EpisodeKey("/r", "feat", new string('a', 40)), "Unshipped: feat", "body", ["Merge it", "Keep it held (say why)"], "Keep it held (say why)", "soon");

        var first = UnshippedPark.Park(_graph, _dir, "tm", notice);
        var second = UnshippedPark.Park(_graph, _dir, "tm", notice);
        var moved = UnshippedPark.Park(_graph, _dir, "tm", notice with { Key = UnshippedPark.EpisodeKey("/r", "feat", new string('b', 40)) });

        Assert.True(first.New);
        Assert.Equal((first.Id, false), (second.Id, second.New));
        Assert.NotEqual(first.Id, moved.Id);
        Assert.Equal(2, Parked().Count);
    }

    [Fact]
    public void AParkedDetailIsWrittenOnTheLineAndNegativeANoticeWithoutOneWritesNoDetail()
    {
        var notice = new Ah.Commands.UnshippedNotice(UnshippedPark.EpisodeKey("/r", "feat", new string('a', 40)), "ah2-12", "Merge, keep held, or abandon feat?", ["Merge it"], "Merge it", "soon", "abc1234 one\nwhy: x");

        Assert.NotNull(UnshippedPark.Park(_graph, _dir, "tm", notice).Id);
        Assert.NotNull(UnshippedPark.Park(_graph, _dir, "tm", notice with { Key = UnshippedPark.AbandonKey("w-1", new string('b', 40)), Detail = null }).Id);

        var lines = Parked();
        Assert.Equal("abc1234 one\nwhy: x", Assert.Single(lines, static l => Key(l).StartsWith("unshipped:", StringComparison.Ordinal)).Member("question")!.Value.Member("detail")!.Value.AsString());
        Assert.Null(Assert.Single(lines, static l => Key(l).StartsWith("abandon:", StringComparison.Ordinal)).Member("question")!.Value.Member("detail"));
    }

    [Fact]
    public void AnAgentsAbandonOfAUserDecidedItemParksANoticeAndNegativeATeamDecidedOneDoesNot()
    {
        Repo();
        var user = Add("User's");
        var team = Add("Team's");
        Assert.Equal(0, Work("hold", user, "--branch", "feat", "--why", "awaiting-user", "--left", "x", "--decider", "user").Code);
        Assert.Equal(0, Work("hold", team, "--branch", "feat", "--why", "paused", "--left", "x", "--decider", "team").Code);

        var dropped = Work("drop", user, "--note", "gone", "--abandon", "stale", "--decided-by", "team");
        Assert.True(dropped.Code == 0, dropped.Err);
        Assert.Contains("asked the user as q", dropped.Err, StringComparison.Ordinal);
        Assert.Equal(0, Work("drop", team, "--note", "gone", "--abandon", "stale", "--decided-by", "team").Code);

        var notice = Assert.Single(Parked());
        Assert.StartsWith($"abandon:{user}:", Key(notice), StringComparison.Ordinal);

        // A17.3: the pass reads the store the verb parked in, so it does not ask again
        Pass();
        Assert.Single(Parked(), static l => Key(l).StartsWith("abandon:", StringComparison.Ordinal));
    }

    /// <summary>ah2-1380: <c>ah/pipeline-x</c> off main, merging each of <paramref name="branches"/> with a merge commit; main is checked out again after.</summary>
    private void Pipeline(params string[] branches)
    {
        Git("checkout", "-q", "-b", "ah/pipeline-x", "main");
        foreach (var b in branches)
        {
            Git("merge", "-q", "--no-ff", "--no-edit", b);
        }

        Git("checkout", "-q", "main");
    }

    /// <summary>A done item per name, each with one commit naming it on a branch of that name off main.</summary>
    private List<string> DoneOn(params string[] branches)
    {
        var ids = new List<string>();
        foreach (var b in branches)
        {
            var id = Add("Item " + b);
            Assert.Equal(0, Work("done", id, "--note", "finished").Code);
            Branch(b, $"work for {id}");
            ids.Add(id);
        }

        return ids;
    }

    /// <summary>Records the user's answer to the parked question whose key ends with <paramref name="suffix"/>.</summary>
    private void Answer(string suffix)
    {
        var id = Parked().Single(l => Key(l).EndsWith(suffix, StringComparison.Ordinal)).Member("id")!.Value.AsString();
        var home = _graph.Hierarchy.Messages.TeamHome(_dir, null, "tm") is { Length: > 0 } h ? h : _dir;
        ParkedQuestions.Answer(_graph.Hierarchy.StateCalls, home, id, "2026-12-07T12:00:00.000Z", ["Leave it"], "decision-answer", "ans:" + id);
    }

    // ah2-1466 (adr-119): ah.releaseRef = a feature branch cut from main; branches merged into main after the cut are not flagged, c (on neither) is;
    // NE-1: b1's item, added by the watch while b1 was on neither, is cleared once b1 is on main
    [Fact]
    public void WithReleaseRefOnAFeatureBranchWorkOnMainIsShippedAndNegativeWorkOnNeitherIsFlagged()
    {
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_cwd, ".gitignore"), ".claude/\n");
        Commit("a.txt", "one\n", "base");
        Git("branch", "F");
        Git("config", "ah.releaseRef", "F");
        Branch("b1", "b1 work");
        Pass();
        var b1Item = Assert.Single(Items(), static v => v.Plan!.Title.Contains("branch b1", StringComparison.Ordinal));
        Assert.Equal("unshipped", b1Item.Plan!.State);
        var asked = Parked().Count;

        Branch("b2", "b2 work");
        Branch("b3", "b3 work");
        foreach (var b in new[] { "b1", "b2", "b3" })
        {
            Git("merge", "-q", "--no-ff", "--no-edit", b);
        }

        Branch("c", "c work");

        Pass();

        var items = Items();
        Assert.Equal("done", items.Single(v => v.Row.N == b1Item.Row.N).Plan!.State);
        Assert.DoesNotContain(items, static v => v.Plan!.Title.Contains("branch b2", StringComparison.Ordinal) || v.Plan.Title.Contains("branch b3", StringComparison.Ordinal) || v.Plan.Title.Contains("branch main", StringComparison.Ordinal));
        Assert.Single(items, static v => v.Plan!.Title.Contains("branch c:", StringComparison.Ordinal));
        var keys = Parked().Skip(asked).Select(Key).ToList();
        Assert.Equal([":c:"], keys.Select(static k => k.Contains(":c:", StringComparison.Ordinal) ? ":c:" : k));
        // Amendment 2: `ah work unshipped` agrees with the watch
        Assert.Equal(["c"], JsonText.Parse(Work("unshipped", "--json").Out).Member("heads")!.Value.AsArray().Where(static h => h.Member("unshipped_count")!.Value.AsNumber() > 0).Select(static h => h.Member("branch")!.Value.AsString()));
    }

    // ah2-1380 S1 test 1: three item branches merged into one run branch are one integration-ref question; the done→unshipped flips stay
    [Fact]
    public void ThreeOrphanBranchesOnOneRunBranchAreOneIntegrationRefQuestionAndTheFlipsStay()
    {
        Repo();
        Git("branch", "-D", "feat");
        var ids = DoneOn("i1", "i2", "i3");
        Pipeline("i1", "i2", "i3");

        Pass();

        var asked = Assert.Single(Parked());
        Assert.EndsWith(":integration-ref:ah/pipeline-x", Key(asked), StringComparison.Ordinal);
        var q = asked.Member("question")!.Value;
        Assert.Equal("Main branch may be set wrong", q.Member("header")!.Value.AsString());
        Assert.Contains("Work from 3 branches is missing there, but all of it is on one other branch (ah/pipeline-x)", q.Member("question")!.Value.AsString(), StringComparison.Ordinal);
        Assert.Equal(["Branches whose work is all on the other branch (ah/pipeline-x):", "i1", "i2", "i3", "Commands:", "Use ah/pipeline-x as the main branch: git config ah.releaseRef ah/pipeline-x"], q.Member("detail")!.Value.AsString().Split('\n'));
        // Amendment 1: a held ask's flips are held back too, so the items stay done, and X gets no new item
        Assert.All(ids, id => Assert.Equal("done", Item(id).State));
        Assert.Equal(3, Items().Count);

        // the key names the branch, not its tip: a second pass parks nothing new and still flips nothing
        Pass();
        Assert.Single(Parked());
        Assert.All(ids, id => Assert.Equal("done", Item(id).State));
    }

    // ah2-1380 S1 test 2 (negative): the same fixture with the question answered asks per branch as before
    [Fact]
    public void AnAnsweredIntegrationRefQuestionFallsBackToOneQuestionPerBranch()
    {
        Repo();
        Git("branch", "-D", "feat");
        var ids = DoneOn("i1", "i2", "i3");
        Pipeline("i1", "i2", "i3");
        Pass();
        Answer(":integration-ref:ah/pipeline-x");

        Pass();

        Assert.All(ids, id => Assert.Equal("unshipped", Item(id).State));
        var keys = Parked().Select(Key).ToList();
        Assert.Single(keys, static k => k.Contains(":integration-ref:", StringComparison.Ordinal));
        foreach (var b in new[] { "i1", "i2", "i3", "ah/pipeline-x" })
        {
            Assert.Single(keys, k => k.Contains($":{b}:", StringComparison.Ordinal));
        }
    }

    // ah2-1380 negative: two covered orphan branches are below the threshold, so each is asked
    [Fact]
    public void TwoOrphanBranchesOnOneRunBranchAreStillAskedPerBranch()
    {
        Repo();
        Git("branch", "-D", "feat");
        DoneOn("i1", "i2");
        Pipeline("i1", "i2");

        Pass();

        var keys = Parked().Select(Key).ToList();
        Assert.DoesNotContain(keys, static k => k.Contains(":integration-ref:", StringComparison.Ordinal));
        Assert.Single(keys, static k => k.Contains(":i1:", StringComparison.Ordinal));
        Assert.Single(keys, static k => k.Contains(":i2:", StringComparison.Ordinal));
    }

    // ah2-1380: a covered orphan with no item adds no row; the orphan left outside keeps its own row as the header of its own question
    [Fact]
    public void ACoveredOrphanAddsNoItemAndAnUncoveredOrphanStillHoldsItsOwnQuestion()
    {
        Repo();
        DoneOn("i1", "i2");
        Branch("a-orphan", "work with no item");
        Pipeline("a-orphan", "i1", "i2");

        Pass();

        Assert.DoesNotContain(Items(), static v => v.Plan!.Title.Contains("a-orphan", StringComparison.Ordinal));
        var feat = Assert.Single(Items(), static v => v.Plan!.Title.Contains("branch feat", StringComparison.Ordinal));
        var keys = Parked().Select(Key).ToList();
        Assert.Equal(2, keys.Count);
        Assert.Contains(keys, static k => k.EndsWith(":integration-ref:ah/pipeline-x", StringComparison.Ordinal));
        var featAsk = Assert.Single(Parked(), static l => Key(l).Contains(":feat:", StringComparison.Ordinal));
        using var reader = StateDbModule.OpenReader(_sandbox.AhHome).Reader!;
        var prefix = HierarchyModule.WorkPrefix(reader.Query, _dir) ?? "w";
        Assert.Equal($"Work not merged yet ({HierarchyModule.WorkId(prefix, feat.Row.N)})", featAsk.Member("question")!.Value.Member("header")!.Value.AsString());
    }
}
