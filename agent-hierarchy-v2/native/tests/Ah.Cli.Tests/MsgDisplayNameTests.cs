using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs.Msg;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>
/// ah2-856 §4: a member's display name is never an address. <c>ah msg send Winston@tm</c>, where Winston is only the display name of
/// tm-implementor, is answered exactly as a send to a name nobody has, and nothing reaches tm-implementor's box.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MsgDisplayNameTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly string _teamFile;
    private readonly CliContext _context;
    private readonly ServiceGraph _graph;
    private readonly FakeDaemonClient _daemon = new() { Reply = _ => new DaemonReply(0, default, "down") };

    public MsgDisplayNameTests()
    {
        var hierarchy = Path.Combine(_sandbox.Root, "hier");
        _teamFile = Path.Combine(hierarchy, "teams", "tm.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_teamFile)!);
        File.WriteAllText(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"members\":[{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"display_name\":\"Winston\",\"kind\":\"claude\",\"transport_id\":\"p1\"}]}\n");
        var variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1",
            ["AH_HOME"] = _sandbox.AhHome,
            ["HOME"] = _sandbox.Home,
            ["WRANGL_HIERARCHY_DIR"] = hierarchy,
        };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var io = PlatformModule.CreateIo(null);
        _graph = ServiceGraph.Build(io, env, FakeRunner.KnowingSelf(), _daemon);
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm");
        _context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private (int Exit, string Out, string Err) Send(string to, string id)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = MsgVerb.Run(_context, ["send", to, "--text", "hello", "--id", id, "--json", "--cwd", _sandbox.Root], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>The entries in tm-implementor's box.</summary>
    private int Boxed() =>
        _graph.Mailbox.ListBoxes().Where(static b => b.Address == "tm-implementor@tm").Sum(b => _graph.Mailbox.ReadEntries(b.Dir).Entries.Count);

    [Fact]
    public void NegativeASendToADisplayNameIsASendToAnUnknownNameAndNeverReachesTheMember()
    {
        var byDisplay = Send("Winston@tm", "e-display");
        var unknown = Send("ghost@tm", "e-ghost");

        Assert.Equal(unknown.Exit, byDisplay.Exit);
        Assert.Equal(unknown.Err.Replace("ghost", "Winston", StringComparison.Ordinal), byDisplay.Err);
        Assert.Equal(0, Boxed());

        // the real name still delivers
        Assert.Equal(0, Send("tm-implementor@tm", "e-real").Exit);
        Assert.Equal(1, Boxed());
    }
}
