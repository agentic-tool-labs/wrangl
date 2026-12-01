using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.Mesh;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>
/// deputy-parity Amendment 2 (B16, B17): the owner proof <c>block-triage</c> and <c>allow</c> ask, and the teams <c>ah proc</c> owns by
/// it, let a marked shell through only as the team's live deputy on duty. A marked lane lead is its child record's Orchestrator, which the
/// roster's owner predicate alone would accept; it keeps the member-marker refusal.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MarkedOwnerProofTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly string _hierarchy;

    /// <summary>A live process standing in for the harness session above the command: the fake <c>ps</c> names it this test process's parent.</summary>
    private readonly System.Diagnostics.Process _harness;

    public MarkedOwnerProofTests()
    {
        _hierarchy = Path.Combine(_sandbox.Root, "hier");
        Directory.CreateDirectory(Path.Combine(_hierarchy, "teams"));
        _harness = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sleep", "120") { UseShellExecute = false })
            ?? throw new InvalidOperationException("sleep did not start");
    }

    public void Dispose()
    {
        try
        {
            _harness.Kill();
        }
        catch (InvalidOperationException)
        {
            // already gone
        }

        _harness.Dispose();
        _sandbox.Dispose();
    }

    /// <summary>The pid the rows and the registration name: the stand-in harness, the nearest session above this command.</summary>
    private string Self => _harness.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary><c>ps</c> for a line of two: this process, whose parent is the stand-in harness, whose parent is pid 1; both started at <see cref="FakeRunner.SelfStart"/>.</summary>
    private string? Line(string[] argv)
    {
        var own = System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        if (argv.Length == 0 || (argv[^1] != own && argv[^1] != Self))
        {
            return null;
        }

        return argv.Contains("lstart=") ? FakeRunner.SelfStart + "\n" : argv.Contains("ppid=") ? (argv[^1] == own ? Self : "1") + "\n" : null;
    }

    private string TeamFile(string team) => Path.Combine(_hierarchy, "teams", team + ".json");

    /// <summary>A marked shell of this process (member <paramref name="marker"/>), registered as session <c>s</c> holding <paramref name="address"/> of <paramref name="team"/>.</summary>
    private (ServiceGraph Graph, FakeEnv Env) MarkedShell(string marker, string team, string address)
    {
        var env = new FakeEnv(
            _sandbox.Home,
            _sandbox.AhHome,
            new Dictionary<string, string?>
            {
                ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home, ["WRANGL_HIERARCHY_DIR"] = _hierarchy,
                [MeshModule.MemberMarkerEnv] = marker, ["WRANGL_TEAM_FILE"] = TeamFile(team),
            },
            new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, new FakeRunner { Ps = Line }, new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });

        // the record is the store's, not the file's: each planted file is written through the state call
        foreach (var file in Directory.GetFiles(Path.Combine(_hierarchy, "teams"), "*.json"))
        {
            var doc = Ah.Core.Json.JsonText.Parse(File.ReadAllText(file)).AsObject();
            graph.Hierarchy.StateCalls.UpdateTeam(_hierarchy, Path.GetFileNameWithoutExtension(file), _ => Ah.Hierarchy.StateCalls.TeamFileOutcome.Write(doc));
        }

        var box = address.Split('@')[0];
        Assert.True(graph.Mailbox.WriteRegistration(new RegistrationWrite(
            "s", [new BoxRef(address, graph.Mailbox.BoxDirFor(TeamFile(team), box))], TeamFile(team), "claude", _harness.Id,
            PidStart: FakeRunner.SelfStart, Bound: true, TeamFiles: new Dictionary<string, string> { [address] = TeamFile(team) })));
        return (graph, env);
    }

    private OwnerProofResult Proof(ServiceGraph graph, FakeEnv env, string team) =>
        new RosterComposition(graph, PlatformModule.CreateIo(null).Clock, env).OwnerProof!.Check(_hierarchy, team);

    /// <summary>The teams <c>ah proc</c> owns by the owner proof, as ProcVerb asks for them (the lanes a lead leads are added apart from this, as before).</summary>
    private List<string> ProcOwned(ServiceGraph graph, string marker)
    {
        var sessions = new SessionDirectory(graph);
        var teams = sessions.Entries(_hierarchy).Select(e => (Dir: _hierarchy, e.Entry, Record: graph.Roster.ReadTeamRecord(_hierarchy, e.Raw))).ToList();
        var nearest = sessions.NearestSession(System.Environment.ProcessId, null, [.. teams.Select(t => t.Entry)], [_hierarchy]);
        return [.. ProcOwnership.OwnedTeams(
            sessions.Table, marker, System.Environment.ProcessId, teams, [_hierarchy], sessions.Registered(), _ => true, record => sessions.MarkedOwns(record, nearest, marker))
            .Select(t => t.Orchestrator.Team)];
    }

    [Fact]
    public void NegativeAMarkedLaneLeadOnItsOwnChildTeamKeepsTheMemberMarkerRefusalAndOwnsNoTeamForProc()
    {
        File.WriteAllText(TeamFile("mo"), "{\"team_id\":\"t-mo\",\"orchestrator\":{\"pid\":999998,\"pid_start\":\"x\"},\"members\":[{\"role\":\"sub-orchestrator\",\"name\":\"mo-so-ws1\"}],\"streams\":{\"ws1\":{\"state\":\"open\",\"sub_orchestrator\":\"mo-so-ws1\"}}}");
        File.WriteAllText(TeamFile("mo-ws1"), "{\"team_id\":\"t-ws1\",\"parent\":{\"team\":\"mo\",\"stream\":\"ws1\"},\"orchestrator\":{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"s\"},\"members\":[]}");
        var (graph, env) = MarkedShell("mo-so-ws1", "mo-ws1", "orchestrator@mo-ws1");

        // the lane lead does own its child by the roster's predicate: only the marked-owner rule keeps it out
        Assert.True(graph.Roster.IsTeamOwnedBy(graph.Roster.ReadTeamRecord(_hierarchy, "mo-ws1"), new TeamInvoker(_harness.Id, null)));

        var proof = Proof(graph, env, "mo-ws1");

        Assert.False(proof.Allowed);
        Assert.Equal("member-marker", proof.Reason);
        Assert.Empty(ProcOwned(graph, "mo-so-ws1"));
    }

    [Fact]
    public void TheDeputyOnDutyPassesTheSameProofForItsTeamAndOwnsItForProc()
    {
        File.WriteAllText(TeamFile("tm"), "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":999998,\"pid_start\":\"x\",\"session_id\":\"o\"},\"duty\":{\"deputy\":\"tm-dep\"},\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-dep\",\"session_id\":\"s\",\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\"}]}");
        var (graph, env) = MarkedShell("tm-dep", "tm", "tm-dep@tm");

        var proof = Proof(graph, env, "tm");

        Assert.True(proof.Allowed, proof.Reason + ": " + proof.Why);
        Assert.Equal("deputy-on-duty", proof.Reason);
        Assert.Equal(["tm"], ProcOwned(graph, "tm-dep"));
    }

    /// <summary>Negative: a marked member that <c>duty.deputy</c> does not name is refused though another row is on duty.</summary>
    [Fact]
    public void NegativeAMarkerTheDutyDoesNotNameIsRefused()
    {
        File.WriteAllText(TeamFile("tm"), "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":999998,\"pid_start\":\"x\",\"session_id\":\"o\"},\"duty\":{\"deputy\":\"tm-dep\"},\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-dep\",\"session_id\":\"s\",\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\"}]}");
        var (graph, env) = MarkedShell("tm-imp", "tm", "tm-imp@tm");

        Assert.Equal("member-marker", Proof(graph, env, "tm").Reason);
    }
}
