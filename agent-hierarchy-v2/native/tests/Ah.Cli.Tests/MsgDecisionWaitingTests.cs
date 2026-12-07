using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.Cli.Verbs.Msg;
using Ah.Core.Json;
using Ah.Mesh;
using Ah.Platform;
using Ah.StateDb;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>ah2-1381: <c>decision list --waiting</c> lists un-asked waiting ADRs, and plain <c>decision list</c> outside a run reads the team log.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MsgDecisionWaitingTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly ServiceGraph _graph;
    private readonly FakeEnv _env;

    public MsgDecisionWaitingTests()
    {
        var hierarchy = Path.Combine(_sandbox.Root, "hier");
        var teamFile = Path.Combine(hierarchy, "teams", "tm.json");
        Directory.CreateDirectory(Path.GetDirectoryName(teamFile)!);
        File.WriteAllText(
            teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"members\":[]}\n");
        using (var open = StateDbModule.Open(_sandbox.AhHome, mayCreate: true))
        {
            Assert.Equal(StateDbAvailability.Ready, open.Status.Availability);
        }

        var variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home, ["WRANGL_HIERARCHY_DIR"] = hierarchy,
        };
        _env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), _env, FakeRunner.KnowingSelf(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        var box = _graph.Mailbox.BoxDirFor(teamFile, "orchestrator");
        Assert.True(_graph.Mailbox.WriteRegistration(new RegistrationWrite("o", [new BoxRef("orchestrator@tm", box)], teamFile, "stub", System.Environment.ProcessId)));
    }

    public void Dispose() => _sandbox.Dispose();

    private CliContext Context() =>
        new(_env, new RecordingExec(), new FakeRunner(), "ah", _sandbox.Executable("install/ah"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph),
            () => new DecisionCaller(new CutoverCaller(CutoverCallerKind.TopOrchestrator, "orchestrator@tm"), [], "o", System.Environment.ProcessId, "start", "ttys000"));

    private (int Code, string Out, string Err) Run(Func<CliContext, string[], TextWriter, TextWriter, int> verb, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = verb(Context(), [.. args, "--cwd", _sandbox.Root], stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void WaitingListsAnUnaskedAdrAsAdrAndAnAskedOneOnlyAsItsQuestion()
    {
        Assert.Equal("adr-1", Run(AdrVerb.Run, "add", "Un-asked one").Out.Trim());
        Assert.Equal("adr-2", Run(AdrVerb.Run, "add", "Asked one").Out.Trim());
        var asked = Run(AdrVerb.Run, "ask", "adr-2");
        Assert.True(asked.Code == 0, asked.Err + asked.Out);

        var (exit, stdout, stderr) = Run(MsgVerb.Run, "decision", "list", "--waiting", "--json", "--team", "tm");

        Assert.True(exit == 0, stderr);
        var body = JsonText.Parse(stdout).AsObject();
        var rows = body["waiting"].AsArray().Select(static r => r.AsObject()).ToList();
        var adr = Assert.Single(rows, static r => r["kind"].AsString() == "adr");
        Assert.Equal("adr-1", adr["id"].AsString());
        Assert.StartsWith("ah adr settle adr-", adr["answer_command"].AsString(), StringComparison.Ordinal);
        Assert.Equal(["accepted", "rejected"], adr["options"].AsArray().Select(static o => o.AsString()));
        _ = Assert.Single(rows, static r => r["kind"].AsString() == "question");
        Assert.Equal(2, body["total"].AsNumber());
    }

    [Fact]
    public void PlainListWithNoOpenRunReadsTheTeamLog()
    {
        var (exit, stdout, stderr) = Run(MsgVerb.Run, "decision", "list", "--json");

        Assert.True(exit == 0, stderr);
        var body = JsonText.Parse(stdout).AsObject();
        Assert.Equal("team-default", body["run"].AsString());
        Assert.True(body["decisions"].IsArray);
    }

    [Fact]
    public void NegativeBareRunStillFails()
    {
        var (exit, _, stderr) = Run(MsgVerb.Run, "decision", "list", "--run");

        Assert.NotEqual(0, exit);
        Assert.Contains("--run needs an anchor id", stderr, StringComparison.Ordinal);
    }
}
