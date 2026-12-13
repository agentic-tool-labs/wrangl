using System.Runtime.Versioning;
using Ah.Core.Json;
using Ah.TestKit;

namespace Ah.Mesh.Tests;

/// <summary>ah2-1345: a lane lead whose pane and marker lookup finds no member row still registers its member box, from its team's parent link.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class LaneLeadBoxTests
{
    private const string Session = "lead-s";

    private readonly MeshFixture _fx;
    private readonly string _project;
    private readonly string _dir;

    public LaneLeadBoxTests()
    {
        var sandbox = UnitSandbox.Create();
        _project = sandbox.Root + "/proj";
        Directory.CreateDirectory(_project);
        var vars = new Dictionary<string, string> { ["HOME"] = sandbox.Home, ["AH_HOME"] = sandbox.Root + "/ah", ["AH_TEST"] = "1" };
        _fx = MeshFixture.Create(vars, DateTimeOffset.Parse("2026-03-01T12:00:00.000Z", System.Globalization.CultureInfo.InvariantCulture), _project);
        _dir = _fx.Callers.RequestContext(_project).HierarchyDirectory;
    }

    private void Write(string team, JsonObject record)
    {
        var file = _fx.Roster.TeamPath(_dir, team);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonText.Stringify(record, 0));
    }

    /// <summary>Lane team L owned by this process; with <paramref name="parent"/>, L records <c>parent {team: M, stream: s}</c>.</summary>
    private void Lane(bool parent = true, string state = "open", bool lead = true)
    {
        var lane = new JsonObject
        {
            ["orchestrator"] = new JsonObject { ["session_id"] = Session, ["pid"] = Environment.ProcessId, ["pid_start"] = _fx.OwnStart! },
            ["members"] = new JsonArray(),
        };
        if (parent)
        {
            lane["parent"] = new JsonObject { ["team"] = "M", ["stream"] = "s" };
        }

        Write("L", lane);
        var row = new JsonObject { ["state"] = state };
        if (lead)
        {
            row["sub_orchestrator"] = "lead";
        }

        Write("M", new JsonObject { ["members"] = new JsonArray(), ["streams"] = new JsonObject { ["s"] = row } });
    }

    private List<string> Boxes() =>
        [.. _fx.Callers.ResolveCaller(new CallerRequest(_project, Session, Environment.ProcessId)).Select(b => b.Address).Order(StringComparer.Ordinal)];

    [Fact]
    public void ALaneLeadWithNoMemberRowMatchHoldsItsOrchestratorAndMemberBoxes()
    {
        Lane();

        Assert.Equal(["lead@M", "orchestrator@L"], Boxes());
        var member = _fx.Callers.ResolveCaller(new CallerRequest(_project, Session, Environment.ProcessId)).Single(b => b.Address == "lead@M");
        Assert.Equal(_fx.Mailbox.BoxDirFor(_fx.Roster.TeamPath(_dir, "M"), "lead"), member.Dir);
    }

    [Fact]
    public void NegativeATeamWithNoParentHoldsOnlyItsOrchestratorBox()
    {
        Lane(parent: false);

        Assert.Equal(["orchestrator@L"], Boxes());
    }

    [Fact]
    public void NegativeAStreamWithNoSubOrchestratorAddsNoMemberBox()
    {
        Lane(lead: false);

        Assert.Equal(["orchestrator@L"], Boxes());
    }

    [Fact]
    public void NegativeAStaleLaneTeamWhoseStreamNowHasAnotherChildAddsNoMemberBox()
    {
        Lane();
        // the stream name was reused (adr-91): a newer child team L2 is now the stream's child, so FindChildTeam answers L2
        Write("L2", new JsonObject
        {
            ["orchestrator"] = new JsonObject { ["session_id"] = "new-lead-s" },
            ["members"] = new JsonArray(),
            ["parent"] = new JsonObject { ["team"] = "M", ["stream"] = "s" },
            ["created"] = "2026-03-02T00:00:00.000Z",
        });

        Assert.Equal("L2", _fx.Roster.FindChildTeam(_dir, "M", "s"));
        Assert.Equal(["orchestrator@L"], Boxes());
    }

    [Fact]
    public void ChildTeamsPicksWhatFindChildTeamPicksForEveryStreamOfItsManagerOnly()
    {
        Lane();
        Write("L2", new JsonObject
        {
            ["orchestrator"] = new JsonObject { ["session_id"] = "new-lead-s" },
            ["members"] = new JsonArray(),
            ["parent"] = new JsonObject { ["team"] = "M", ["stream"] = "s" },
            ["created"] = "2026-03-02T00:00:00.000Z",
        });
        Write("L3", new JsonObject { ["members"] = new JsonArray(), ["parent"] = new JsonObject { ["team"] = "M", ["stream"] = "t" } });
        // negative: another manager's child of a stream with the same name is not M's
        Write("X", new JsonObject { ["members"] = new JsonArray(), ["parent"] = new JsonObject { ["team"] = "N", ["stream"] = "s" }, ["created"] = "2026-03-03T00:00:00.000Z" });

        var children = _fx.Roster.ChildTeams(_dir, "M");

        Assert.Equal(new Dictionary<string, string> { ["s"] = "L2", ["t"] = "L3" }, children);
        Assert.Equal(_fx.Roster.FindChildTeam(_dir, "M", "s"), children["s"]);
        Assert.Equal("X", _fx.Roster.FindChildTeam(_dir, "N", "s"));
    }

    [Fact]
    public void NegativeADoneStreamAddsNoMemberBox()
    {
        Lane(state: "done");

        Assert.Equal(["orchestrator@L"], Boxes());
    }
}
