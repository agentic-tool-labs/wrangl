using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.TestKit;
using Ah.Watch;

namespace Ah.Cli.Tests;

/// <summary>The housekeeping plan job's cadence and due file (spec housekeeping P5, Amendment 5), on a fake clock with faked plans.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class HousekeepingPlanTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly Sandbox _sandbox = new();

    private DateTimeOffset? _mark;
    private DateTimeOffset? _repoStamp;
    private DateTimeOffset? _ship;
    private bool _low;
    private int _trees = 2;
    private string? _treeError;
    private IReadOnlyList<string> _streams = [];
    private int _treePlans;
    private int _scratchPlans;

    public void Dispose() => _sandbox.Dispose();

    private HousekeepingFacts Facts(DateTimeOffset now) => new(
        "/r",
        "worktrees-x",
        _ => _mark,
        () => _repoStamp,
        () => null,
        () => _ship,
        _low,
        () =>
        {
            _treePlans++;
            return new WorktreePlan("/r", _treeError is null ? _trees : 0, now, _treeError);
        },
        () =>
        {
            _scratchPlans++;
            return (0, 0, null);
        },
        () => (_streams, null));

    private static long? Ms(JsonValue? v) => v is { Kind: JsonKind.Number } n ? (long)n.AsNumber() : null;

    private static long? TreeDue(JsonValue due) => Ms(due.Member("worktrees")!.Value.AsArray()[0].Member("due_since"));

    [Fact]
    public void AFirstPlanWithTwoToGoIsDueAtItsPlanTimeAndASecondTickNeitherPlansNorMovesIt()
    {
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        Assert.Equal(T0.ToUnixTimeMilliseconds(), Ms(first.Get("due_since")));
        Assert.Equal(T0.ToUnixTimeMilliseconds(), TreeDue(first));

        var later = T0.AddHours(13); // past the catch-all, but a due component is not re-planned by it
        var second = HousekeepingPlan.Tick(first, Facts(later), later);
        Assert.Equal(1, _treePlans);
        Assert.Equal(T0.ToUnixTimeMilliseconds(), Ms(second.Get("due_since")));
    }

    [Fact]
    public void AStampNewerThanThePlanClearsTheComponent()
    {
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        _repoStamp = T0.AddMinutes(1);
        var at = T0.AddMinutes(5);
        var next = HousekeepingPlan.Tick(first, Facts(at), at);
        Assert.Null(Ms(next.Get("due_since")));
        Assert.Null(TreeDue(next));
    }

    [Fact]
    public void AShipDoesNotReplanADueComponentAndAMarkedReplanAfterACommitStartsANewEpisode()
    {
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        _ship = T0.AddMinutes(1);
        var shipped = T0.AddMinutes(5);
        var held = HousekeepingPlan.Tick(first, Facts(shipped), shipped);
        Assert.Equal(1, _treePlans); // due: only a mark re-plans it

        _repoStamp = T0.AddMinutes(6); // the housekeeper committed
        _mark = T0.AddMinutes(7); // and its stream-done re-run marked the repo
        var at = T0.AddMinutes(12);
        var next = HousekeepingPlan.Tick(held, Facts(at), at);
        Assert.Equal(2, _treePlans);
        Assert.Equal(at.ToUnixTimeMilliseconds(), Ms(next.Get("due_since"))); // still 2 to go, but a new episode
    }

    [Fact]
    public void ARunnerErrorLandsInErrorsAndNothingIsDue()
    {
        _treeError = "branch-sweep.sh plan timed out after 120 s";
        var due = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        Assert.Null(Ms(due.Get("due_since")));
        Assert.Contains("/r: branch-sweep.sh plan timed out after 120 s", due.Get("errors")!.Value.AsArray().Select(e => e.AsString()));
    }

    [Fact]
    public void AMarkPlansOnlyOnceItHasBeenQuietForFiveMinutesAndADueEpisodeKeepsItsStart()
    {
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        _mark = T0.AddHours(1);
        var early = T0.AddHours(1).AddMinutes(2);
        var held = HousekeepingPlan.Tick(first, Facts(early), early);
        Assert.Equal(1, _treePlans); // 2 min old: no plan

        var quiet = T0.AddHours(1).AddMinutes(5);
        var replanned = HousekeepingPlan.Tick(held, Facts(quiet), quiet);
        Assert.Equal(2, _treePlans);
        Assert.Equal(T0.ToUnixTimeMilliseconds(), Ms(replanned.Get("due_since"))); // the re-plan keeps the episode
    }

    [Fact]
    public void WithNoEventTheCatchAllPlansAtTwelveHoursAndNotBefore()
    {
        _trees = 0;
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        var before = T0.AddHours(11).AddMinutes(55);
        var still = HousekeepingPlan.Tick(first, Facts(before), before);
        Assert.Equal(1, _scratchPlans);
        var at = T0.AddHours(12);
        _ = HousekeepingPlan.Tick(still, Facts(at), at);
        Assert.Equal(2, _scratchPlans);
        Assert.Equal(2, _treePlans);
    }

    [Fact]
    public void ANewShipPlansTheWorkTreesAtTheNextTick()
    {
        _trees = 0;
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        _ship = T0.AddMinutes(1);
        var at = T0.AddMinutes(5);
        _ = HousekeepingPlan.Tick(first, Facts(at), at);
        Assert.Equal(2, _treePlans);
        Assert.Equal(1, _scratchPlans); // a ship plans only the work trees
    }

    [Fact]
    public void LowSpacePlansNowThenNotAgainWithinTheHourAndSaysLowDisk()
    {
        _trees = 0;
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        _low = true;
        var at = T0.AddMinutes(5);
        var low = HousekeepingPlan.Tick(first, Facts(at), at);
        Assert.Equal(2, _scratchPlans);
        Assert.True(low.Get("low_disk")!.Value.IsTruthy);
        var soon = T0.AddMinutes(50);
        var again = HousekeepingPlan.Tick(low, Facts(soon), soon);
        Assert.Equal(2, _scratchPlans);
        var hour = T0.AddMinutes(65);
        _ = HousekeepingPlan.Tick(again, Facts(hour), hour);
        Assert.Equal(3, _scratchPlans);
        Assert.True(HousekeepingPlan.IsLow(free: 8, total: 100) && !HousekeepingPlan.IsLow(free: 30L << 30, total: 100L << 30));
    }

    [Fact]
    public void AListedDoneStreamIsDueAndClearsWhenTheNextPlanListsNone()
    {
        _trees = 0;
        _streams = ["s1"];
        var first = HousekeepingPlan.Tick(JsonValue.Null, Facts(T0), T0);
        Assert.Equal(T0.ToUnixTimeMilliseconds(), Ms(first.Get("due_since")));
        Assert.Equal("s1", first.Get("streams")!.Value.AsArray()[0].Member("stream")!.Value.AsString());
        _streams = [];
        var catchAll = T0.AddHours(12); // a due component is not re-planned by the catch-all: still listed
        var held = HousekeepingPlan.Tick(first, Facts(catchAll), catchAll);
        Assert.NotNull(Ms(held.Get("due_since")));
        _mark = catchAll.AddMinutes(1); // the housekeeper's stream-done re-run marks it
        var at = catchAll.AddMinutes(6);
        var cleared = HousekeepingPlan.Tick(held, Facts(at), at);
        Assert.Null(Ms(cleared.Get("due_since")));
        Assert.Empty(cleared.Get("streams")!.Value.AsArray());
    }

    [Fact]
    public void TheStreamsPlanListsADoneStreamWithEveryMemberGoneAndItsTreePresentOnly()
    {
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, new Dictionary<string, string?> { ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home }, new Ah.Abstractions.PluginInfo(_sandbox.PluginRoot, "wrangl", "0.0.0", "1"));
        var graph = ServiceGraph.Build(Ah.Platform.PlatformModule.CreateIo(null), env, new FakeRunner(), new FakeDaemonClient());
        var dir = Path.Combine(_sandbox.Root, "repo", ".claude", "ah2");
        var tree = Path.Combine(_sandbox.Root, "tree");
        var home = graph.Roster.TeamHome(dir);
        _ = Directory.CreateDirectory(Path.Combine(home, "teams"));
        _ = Directory.CreateDirectory(tree);
        var streams = new JsonObject
        {
            ["gone"] = new JsonObject { ["state"] = "done", ["worktree"] = tree },
            ["live"] = new JsonObject { ["state"] = "done", ["worktree"] = tree },
            ["treeless"] = new JsonObject { ["state"] = "done", ["worktree"] = Path.Combine(_sandbox.Root, "removed") },
            ["open"] = new JsonObject { ["state"] = "open", ["worktree"] = tree },
        };
        var members = new JsonArray { new JsonObject { ["name"] = "t-impl", ["stream"] = "live", ["pid"] = Environment.ProcessId, ["session_id"] = "s-1" } };
        TestPlant.Team(graph.Roster, graph.Writer, Path.Combine(home, "teams", "proj.json"), new JsonObject { ["version"] = 1, ["team_id"] = "t-1", ["streams"] = streams, ["members"] = members });

        var (listed, error) = DaemonServices.PlanStreams(new RosterComposition(graph, graph.Io.Clock, env), graph, dir);

        Assert.Null(error);
        Assert.Equal(["gone"], listed);
    }

    [Theory]
    [InlineData(".claude/ah2", "/r/main")]
    [InlineData(".claude/ah2/project", "/r/main")]
    [InlineData("other-home", "/r/main/other-home")] // negative: not a project dir, the home itself
    public void ThePlannedRepoIsTheTeamHomesMainCheckoutNotTheDirThatReachedIt(string home, string repo) =>
        Assert.Equal(repo, Ah.Commands.CommandsModule.HousekeepingRepo("/r/main/" + home));

    [Fact]
    public void AWriteThatFailsBeforeTheRenameLeavesTheOldFileWholeAndNoTemporaryFile()
    {
        var path = Path.Combine(_sandbox.Root, "housekeeping-due.json");
        HousekeepingPlan.WriteAtomically(path, "{\"due_since\":null}");
        Assert.Throws<IOException>(() => HousekeepingPlan.WriteAtomically(path, "{\"due_since\":123}", (tmp, text) =>
        {
            File.WriteAllText(tmp, text[..5]);
            throw new IOException("disk full");
        }));
        Assert.Equal("{\"due_since\":null}", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_sandbox.Root, "housekeeping-due.json*"));
    }
}
