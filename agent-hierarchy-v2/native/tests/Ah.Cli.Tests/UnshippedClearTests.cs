using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Hierarchy;
using Ah.Platform;
using Ah.StateDb;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>
/// ah2-1194 S4 (spec unshipped-tracking §4.3 clear 1, Amendment 10 A10.1): a ship clears an <c>unshipped</c> checklist item whose recorded commits
/// it carries by ancestry, and the write path classifies the clear again; anything else stays unshipped and the ship writes nothing for it.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class UnshippedClearTests : IDisposable
{
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-12-05T12:00:00Z", CultureInfo.InvariantCulture);

    private readonly Sandbox _sandbox = new();
    private readonly ServiceGraph _graph;
    private readonly string _dir;
    private readonly string _cwd;

    public UnshippedClearTests()
    {
        var cwd = _cwd = Path.Combine(_sandbox.Root, "repo");
        _dir = Path.Combine(cwd, ".claude", "ah2");
        Directory.CreateDirectory(_dir);
        using (var open = StateDbModule.Open(_sandbox.AhHome, mayCreate: true))
        {
            Assert.Equal(StateDbAvailability.Ready, open.Status.Availability);
        }

        var variables = new Dictionary<string, string?> { ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home, ["WRANGL_HIERARCHY_DIR"] = _dir, ["WRANGL_TEAM_FILE"] = Path.Combine(_dir, "teams", "tm.json") };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, PlatformModule.CreateProcessRunner(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") }, false);
    }

    public void Dispose() => _sandbox.Dispose();

    private IHierarchyProgress Progress => _graph.Hierarchy.Progress;

    private ProcessResult RunGit(params string[] argv) => PlatformModule.CreateProcessRunner().Run(new ProcessRequest(
        ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "-C", _cwd, .. argv],
        Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
        Timeout: TimeSpan.FromSeconds(30)));

    private string Git(params string[] argv)
    {
        var r = RunGit(argv);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', argv)}: {System.Text.Encoding.UTF8.GetString(r.Stderr.Span)}");
        return System.Text.Encoding.UTF8.GetString(r.Stdout.Span).Trim();
    }

    private bool IsAncestor(string rev, string sha) => RunGit("merge-base", "--is-ancestor", rev, sha).ExitCode == 0;

    private string Commit(string file, string text, string subject)
    {
        File.WriteAllText(Path.Combine(_cwd, file), text);
        Git("add", file);
        Git("commit", "-q", "-m", subject);
        return Git("rev-parse", "HEAD");
    }

    /// <summary>main with <c>a.txt</c> and <c>b.txt</c>; <c>feat</c> changes a.txt's first line; main then changes a.txt's last line.</summary>
    private void Repo()
    {
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_cwd, ".gitignore"), ".claude/\n");
        Git("add", ".gitignore");
        Commit("b.txt", "b\n", "base b");
        Commit("a.txt", "one\ntwo\nthree\n", "base");
        Git("checkout", "-q", "-b", "feat");
        Commit("a.txt", "ONE\ntwo\nthree\n", "feat work");
        Git("checkout", "-q", "main");
        Commit("a.txt", "one\ntwo\nTHREE\n", "golden work");
    }

    private string MergeFeat()
    {
        Git("merge", "-q", "--no-ff", "-m", "merge feat", "feat");
        return Git("rev-parse", "main");
    }

    private PlanItem Item(string slug) => HierarchyModule.ChecklistEntries(Progress, _dir, "tm").Single(e => e.Item.Item == slug).Item;

    private int Rows() => (Progress.PlanLogText(_dir, "tm", "_run") ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;

    private void Add(params string[] slugs) => Assert.Null(Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [.. slugs.Select(static s => new PlanInput(s, "add", "Do " + s))]).Refused);

    /// <summary>An <c>unship</c> row written by hand with <paramref name="held"/> as the record's list and <paramref name="branch"/>'s tip now as its tip.</summary>
    private void Hold(string slug, string branch, params string[] held) => HoldCounted(slug, branch, held.Length, held);

    private void HoldCounted(string slug, string branch, int count, params string[] held) =>
        Assert.Null(Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput(slug, "unship")
        {
            Unshipped = new UnshipRecord(branch, held.Length > 0 ? Git("rev-parse", branch) : string.Empty, held, count, held.Length > 0 ? "awaiting-merge" : "unverified: budget", "the merge", "team", null, null),
        }]).Refused);

    private (IReadOnlyList<string> Items, IReadOnlyList<string> Skipped, IReadOnlyList<string> Unshipped, string? Refused) Ship(string sha) =>
        HierarchyModule.ChecklistOnShip(Progress, _dir, "tm", sha, false, At, "o@tm", null, static _ => null, IsAncestor);

    [Fact]
    public void S4AnUnshippedItemWhoseCommitLandsOnGoldenReadsDoneAfterTheShipAndNegativeAShipThatDoesNotCarryItWritesNothing()
    {
        Repo();
        var feat = Git("rev-parse", "feat");
        Add("x");
        Assert.Null(Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done", Commits: [feat])]).Refused);
        Assert.Equal("unshipped", Item("x").State);
        Assert.Equal([feat], Item("x").Unshipped!.Unshipped);

        // the negative: a ship of golden without feat carries nothing; the ship writes no row for the item
        var rows = Rows();
        Assert.Empty(Ship(Git("rev-parse", "main")).Items);
        Assert.Equal(("unshipped", rows), (Item("x").State, Rows()));

        // the negative: a failed ship of the commit that carries it writes no row (no gate-failed note) for the item
        var shipped = MergeFeat();
        Assert.Empty(HierarchyModule.ChecklistOnShip(Progress, _dir, "tm", shipped, true, At, "o@tm", null, static _ => null, IsAncestor).Items);
        Assert.Equal(("unshipped", rows), (Item("x").State, Rows()));

        var (items, _, _, refused) = Ship(shipped);
        Assert.Null(refused);
        Assert.Equal(["_run/x"], items);
        var x = Item("x");
        Assert.Equal("done", x.State);
        Assert.Equal([feat], x.Commits);
    }

    // wrangl #133: a ship of a feature-branch sha carries the unshipped item, the store substitutes its done, ship says so and the audit agrees
    [Fact]
    public void AShipOfAFeatureShaListsTheItemAsStillUnshippedNotDoneAndTheAuditFindsNothing()
    {
        Repo();
        var feat = Git("rev-parse", "feat");
        Add("x");
        Assert.Null(Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("x", "done", Commits: [feat])]).Refused);
        Assert.Equal("unshipped", Item("x").State);

        // the ship after the rows the store stamped with the real clock, so the audit replays it after them
        var ship = HierarchyModule.ChecklistOnShip(Progress, _dir, "tm", feat, false, DateTimeOffset.UtcNow.AddMinutes(1), "o@tm", null, static _ => null, IsAncestor);
        Assert.Null(ship.Refused);
        Assert.Empty(ship.Items);
        Assert.Equal(["_run/x"], ship.Unshipped);
        Assert.Equal("unshipped", Item("x").State);

        var (_, disagree) = HierarchyModule.ChecklistAudit(Progress, _dir, "tm", ["_run"], stream => Progress.PlanLogText(_dir, "tm", stream), static _ => null);
        Assert.DoesNotContain(disagree, static f => f.Id == "x");
    }

    [Fact]
    public void S4ATwinOnlyItemStaysUnshippedAndTheShipWritesNothingForIt()
    {
        Repo();
        Git("checkout", "-q", "-b", "twin");
        var mine = Commit("a.txt", "TWIN-A\ntwo\nTHREE\n", "twin work");
        Git("checkout", "-q", "main");
        var golden = Commit("a.txt", "TWIN-B\ntwo\nTHREE\n", "twin work");
        Add("z");
        Assert.Null(Progress.RecordChecklist(_dir, "tm", "_run", "o@tm", [new PlanInput("z", "done", Commits: [mine])]).Refused);
        var held = Item("z");
        Assert.Equal("unshipped", held.State);
        Assert.Contains("twin of " + golden[..7], held.Unshipped!.Left, StringComparison.Ordinal);

        var rows = Rows();
        Assert.Empty(Ship(golden).Items);
        Assert.Equal(("unshipped", rows), (Item("z").State, Rows()));
    }

    [Fact]
    public void S4NegativeOneLandedCommitOfTwoOrAnEmptyListIsNotCarried()
    {
        Repo();
        var feat = Git("rev-parse", "feat");
        Git("checkout", "-q", "-b", "later", "feat");
        var later = Commit("a.txt", "ONE\nTWO\nthree\n", "later work");
        Git("checkout", "-q", "main");
        Add("p", "u");
        Hold("p", "later", feat, later);
        Hold("u", "later");
        var shipped = MergeFeat();
        Assert.True(IsAncestor(feat, shipped));

        var rows = Rows();
        Assert.Empty(Ship(shipped).Items);
        Assert.Equal(("unshipped", "unshipped", rows), (Item("p").State, Item("u").State, Rows()));
    }

    [Fact]
    public void A12NegativeAClippedListIsNotCarriedEvenWhenAllFiftyLanded()
    {
        Repo();
        Git("checkout", "-q", "-b", "many");
        var shas = new List<string>();
        for (var i = 0; i < 50; i++)
        {
            Git("commit", "-q", "--allow-empty", "-m", "step " + i);
            shas.Add(Git("rev-parse", "HEAD"));
        }

        Git("checkout", "-q", "main");
        Add("m");
        HoldCounted("m", "many", 51, [.. shas]);
        Git("merge", "-q", "--no-ff", "-m", "merge many", "many");
        Assert.True(shas.All(s => IsAncestor(s, Git("rev-parse", "main"))));

        var rows = Rows();
        Assert.Empty(Ship(Git("rev-parse", "main")).Items);
        Assert.Equal(("unshipped", rows), (Item("m").State, Rows()));
    }

    [Fact]
    public void A12NegativeABranchThatMovedSinceTheHoldIsNotCarried()
    {
        Repo();
        var feat = Git("rev-parse", "feat");
        Add("x");
        Hold("x", "feat", feat);
        Git("checkout", "-q", "feat");
        Commit("b.txt", "after the hold\n", "after the hold");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--no-ff", "-m", "merge the held commit", feat);
        var shipped = Git("rev-parse", "main");
        Assert.True(IsAncestor(feat, shipped));

        var rows = Rows();
        Assert.Empty(Ship(shipped).Items);
        Assert.Equal(("unshipped", rows), (Item("x").State, Rows()));
    }

    [Fact]
    public void S4TheReleaseWatchClearsAnUnshippedItemTheMoveCarriedAndNegativeNotOneThePriorTipAlreadyHeld()
    {
        Repo();
        var feat = Git("rev-parse", "feat");
        var golden = Git("rev-parse", "main~1");
        Git("branch", "oldb", golden);
        Add("x", "old");
        Hold("x", "feat", feat);
        Hold("old", "oldb", golden);
        var prior = Git("rev-parse", "main");
        var shipped = MergeFeat();

        var seen = new Dictionary<string, string>(StringComparer.Ordinal) { ["tm main"] = prior };
        string? problem = "unset";
        Assert.True(HierarchyModule.ChecklistOnReleaseTips(Progress, _dir, ["tm"], new Dictionary<string, string> { ["main"] = shipped }, seen, At, static _ => null, IsAncestor, (_, p) => problem = p));
        Assert.Null(problem);
        Assert.Equal(("done", "unshipped"), (Item("x").State, Item("old").State));
    }

    // ah2-1383 S2: the periodic check's host writes name the check, not the Orchestrator, as their actor
    [Fact]
    public void TheChecksOwnWritesNameAhUnshippedAsTheActor()
    {
        Repo();
        Add("x");
        var host = new BareHost(_graph, new StallHost(_graph, _sandbox.AhHome, () => true, () => null));
        var feat = Git("rev-parse", "feat");
        var record = new UnshipRecord("feat", feat, [feat], 1, "steps-after-close", "the merge", "team", null, null);

        var applied = host.ApplyUnshipped(
        [
            new Ah.Watch.UnshippedWrite(Ah.Watch.UnshippedWriteKind.Unship, _dir, "tm", "_run", "x", record),
            new Ah.Watch.UnshippedWrite(Ah.Watch.UnshippedWriteKind.AddItem, _dir, Stream: HierarchyModule.BacklogStream, Title: "Unshipped branch feat", Record: record),
        ]);

        Assert.All(applied, static a => Assert.Null(a.Error));
        var checklist = (Progress.PlanLogText(_dir, "tm", "_run") ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1];
        Assert.Contains("ah:unshipped", checklist, StringComparison.Ordinal);
        Assert.DoesNotContain("orchestrator", checklist, StringComparison.Ordinal);

        var context = new Ah.Cli.CliContext(_graph.Environment, new RecordingExec(), new FakeRunner(), "ah", _sandbox.Executable("install/ah"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, Ah.Cli.Verbs.WorkVerb.Run(context, ["show", applied[1].Id!, "--log", "--cwd", _cwd], stdout, stderr));
        var log = stdout.ToString();
        Assert.Matches(@"state +created +\(ah:unshipped\)", log);
        Assert.Matches(@"state +unshipped +\(ah:unshipped\)", log);
        Assert.DoesNotContain("orchestrator", log, StringComparison.Ordinal);
    }
}
