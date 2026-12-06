using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>ah2-1225 D7 (AM2.2): a stream the manager marked done reads as done from either side, unless the child reads dissolved.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class LaneStreamsDoneTests : IDisposable
{
    private readonly Sandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private string Hier => _sandbox.Home + "/hier";

    private string? StateOf(string managerState, string childState)
    {
        var variables = new Dictionary<string, string?> { ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, new FakeRunner(), new FakeDaemonClient());
        _ = Directory.CreateDirectory(Hier);
        TestPlant.Team(graph.Roster, graph.Writer, graph.Roster.TeamPath(Hier, "tm"), new JsonObject
        {
            ["members"] = new JsonArray(),
            ["orchestrator"] = new JsonObject { ["session_id"] = "s-a" },
            ["streams"] = new JsonObject { ["ws"] = new JsonObject { ["sub_orchestrator"] = "so-ws", ["state"] = managerState } },
        });
        var child = HierarchyModule.LaneChildName("tm", "ws");
        TestPlant.Team(graph.Roster, graph.Writer, graph.Roster.TeamPath(Hier, child), new JsonObject
        {
            ["members"] = new JsonArray(),
            ["parent"] = new JsonObject { ["team"] = "tm", ["stream"] = "ws" },
            ["orchestrator"] = new JsonObject { ["session_id"] = "s-so" },
            ["workstream"] = new JsonObject { ["state"] = childState },
        });
        return Assert.Single(LaneStreams.Of(graph, Hier, "tm")).StreamState;
    }

    [Fact]
    public void AManagerDoneRowReadsTheLaneAsDone() => Assert.Equal("done", StateOf("done", "working"));

    [Fact]
    public void AManagerDoneRowLeavesADissolvedChildDissolved() => Assert.Equal("dissolved", StateOf("done", "dissolved"));

    [Fact]
    public void NegativeAnOpenManagerRowKeepsTheChildsState() => Assert.Equal("working", StateOf("open", "working"));

    // AM5: a reopened lane's dissolved mark is stale, so the lane is evaluated like any open lane with no state (a dead lead is E-a)
    [Fact]
    public void AnOpenManagerRowMakesADissolvedChildReadAsNoState() => Assert.Null(StateOf("open", "dissolved"));

    [Fact]
    public void NegativeAnOpenManagerRowKeepsAChildThatReportedDone() => Assert.Equal("done", StateOf("open", "done"));
}
