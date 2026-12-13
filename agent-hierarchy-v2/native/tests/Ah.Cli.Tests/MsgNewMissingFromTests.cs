using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs.Msg;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>ah2-1169: <c>ah msg new</c> with no <c>--from</c> is a usage error naming <c>--from</c>, not a raw KeyNotFound, and writes nothing.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MsgNewMissingFromTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly string _hierarchy;
    private readonly CliContext _context;

    public MsgNewMissingFromTests()
    {
        _hierarchy = Path.Combine(_sandbox.Root, "hier");
        var teamFile = Path.Combine(_hierarchy, "teams", "tm.json");
        Directory.CreateDirectory(Path.GetDirectoryName(teamFile)!);
        File.WriteAllText(
            teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"members\":[]}\n");
        var variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1",
            ["AH_HOME"] = _sandbox.AhHome,
            ["HOME"] = _sandbox.Home,
            ["WRANGL_HIERARCHY_DIR"] = _hierarchy,
        };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, FakeRunner.KnowingSelf(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        FakeRunner.RegisterSelf(graph.Mailbox, "o", teamFile, "orchestrator@tm");
        _context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private (int Exit, string Err) New(params string[] from)
    {
        var body = Path.Combine(_sandbox.Root, "body.md");
        File.WriteAllText(body, "do it\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = MsgVerb.Run(_context, ["new", "--to", "implementor", "--slug", "x", "--title", "Fix the widget title", "--id", Id, "--session", "o", "--body-file", body, .. from, "--cwd", _sandbox.Root], stdout, stderr);
        return (exit, stderr.ToString());
    }

    private const string Id = "20261211-120000-aaaa";

    private bool Written() => MsgVerb.Run(_context, ["show", Id, "--cwd", _sandbox.Root], new StringWriter(), new StringWriter()) == 0;

    [Fact]
    public void NegativeAMissingFromIsAUsageErrorNamingFromAndWritesNothing()
    {
        var missing = New();

        Assert.Equal(2, missing.Exit);
        Assert.Contains("--from", missing.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("KeyNotFound", missing.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("was not present in the dictionary", missing.Err, StringComparison.Ordinal);
        Assert.False(Written());

        // with --from the request is written as before
        Assert.Equal(0, New("--from", "orchestrator").Exit);
        Assert.True(Written());
    }
}
