using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs.Msg;
using Ah.Core.Json;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>ah2-879: filling a request acks the brief that carried it, in the caller's own boxes, and nothing else.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MsgFillAcksBriefTests : IDisposable
{
    private const string Id = "20261016-120000-ab12";

    private const string OtherId = "20261016-120000-cd34";

    private readonly Sandbox _sandbox = Sandbox.PlantedFiles();
    private readonly string _proj;
    private readonly string _main;
    private readonly string _teamFile;
    private readonly CliContext _context;
    private readonly ServiceGraph _graph;

    public MsgFillAcksBriefTests()
    {
        _proj = Path.Combine(_sandbox.Root, "proj");
        _main = Path.Combine(_proj, ".claude", "ah2");
        _teamFile = Path.Combine(_main, "teams", "tm.json");
        Directory.CreateDirectory(Path.Combine(_proj, ".git"));
        Directory.CreateDirectory(Path.Combine(_main, "msgs"));
        _sandbox.PlantTeam(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"members\":["
            + "{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p2\"}]}\n");
        var variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1",
            ["AH_HOME"] = _sandbox.AhHome,
            ["HOME"] = _sandbox.Home,
        };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, FakeRunner.KnowingSelf(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm");
        _context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private string Box => _graph.Mailbox.BoxDirFor(_teamFile, "orchestrator");

    private (int Exit, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = _sandbox.Mirrored(() => MsgVerb.Run(_context, [.. args, "--orchestrator-pid", System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "--team", "tm", "--cwd", _proj], stdout, stderr));
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>A request in the pool: to the orchestrator from the implementor unless told otherwise.</summary>
    private string Request(string id, string to = "orchestrator", string from = "implementor")
    {
        var path = Path.Combine(_main, "msgs", $"{id}--{to}--t1--request.md");
        File.WriteAllText(
            path,
            $"---\nid: {id}\ntype: request\nto: {to}\nfrom: {from}\nslug: t1\nparent: null\nreason: null\neta: small\nto_name: null\nfrom_name: null\nteam: tm\ncreated: 2026-10-16T12:00:00+00:00\n---\n\n## [0] tldr\n- x\n");
        return path;
    }

    private void Entry(string id, string kind, string reference) =>
        Assert.True(_graph.Mailbox.AppendEntry(Box, new JsonObject { ["v"] = 1, ["id"] = id, ["kind"] = kind, ["from"] = "tm-implementor@tm", ["to"] = "orchestrator@tm", ["created"] = "2026-10-16T12:00:00+00:00", ["text"] = "hi", ["ref"] = reference, ["route"] = "fallback" }).Ok);

    private bool QueueEmpty() =>
        _graph.MailDoorbell.Pull("o", _graph.Io.Clock.UtcNow.ToUnixTimeMilliseconds(), peek: true, again: false, team: null).Empty;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFillAcksTheBriefThatCarriedItsRequestAndTheDoorbellQueueIsEmpty(bool part)
    {
        var request = Request(Id);
        Entry("b-1", "brief", request);
        Assert.False(QueueEmpty());

        string[] fill = ["fill", "--id", Id, "--from", "orchestrator", "--req", request, "--body", "\"done\""];
        var (exit, _, stderr) = Run(part ? [.. fill, "--part"] : fill);

        Assert.True(exit == 0, stderr);
        Assert.True(_graph.Mailbox.IsAcked(Box, "b-1"));
        Assert.True(QueueEmpty());
    }

    [Fact]
    public void NegativeAFillLeavesAnotherRequestsBriefAndAReportNamingItsOwnRequestUnacked()
    {
        var request = Request(Id);
        var other = Request(OtherId);
        Entry("b-other", "brief", other);
        Entry("r-1", "report", request);

        var (exit, _, stderr) = Run("fill", "--id", Id, "--from", "orchestrator", "--req", request, "--body", "\"done\"");

        Assert.True(exit == 0, stderr);
        Assert.False(_graph.Mailbox.IsAcked(Box, "b-other"));
        Assert.False(_graph.Mailbox.IsAcked(Box, "r-1"));
    }

    [Fact]
    public void NegativeAnAmendOfTheRequestByItsSenderAcksNothing()
    {
        var request = Request(Id, to: "implementor", from: "orchestrator");
        Entry("b-1", "brief", request);

        var (exit, _, stderr) = Run("fill", "--id", Id, "--from", "orchestrator", "--req", request, "--request", "--body", "\"## [0] tldr\\n- amended\"");

        Assert.True(exit == 0, stderr);
        Assert.False(_graph.Mailbox.IsAcked(Box, "b-1"));
    }

    [Theory]
    [InlineData("7", true)]
    [InlineData("2", false)] // negative: the response skeleton holds [2] too, so it is replaced there
    [InlineData("8", false)] // negative: a section the request lacks gets no hint
    public void ASectionFillOfTheResponseHintsWhenOnlyTheRequestHoldsThatSection(string n, bool hinted)
    {
        var request = Request(Id);
        File.AppendAllText(request, "\n## [2] context\n- y\n\n## [7] extra\n- y\n");

        var (exit, _, stderr) = Run("fill", "--id", Id, "--from", "orchestrator", "--req", request, "--section", n, "--body", "\"- z\\n\"");

        Assert.True(exit == 0, stderr);
        Assert.True(hinted == stderr.Contains($"section [{n}] is in the request; to replace it there add --request (appended to the response instead)", StringComparison.Ordinal), stderr);
        Assert.Contains("- y\n", File.ReadAllText(request), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("## [2] context\n- keep\n")]
    [InlineData("## Context\n- keep\n")] // a plain ## heading ends the section too
    public void ASectionFillOfTheRequestReplacesOnlyThatSection(string next)
    {
        // ah2-1510: --section 1 overwrote everything from `## [1] Task` to the end of the brief
        var request = Request(Id, to: "implementor", from: "orchestrator");
        File.AppendAllText(request, "\n## [1] Task\n- old\n### sub\n- old too\n\n" + next); // negative: ### stays inside [1]
        var before = File.ReadAllText(request);

        var (exit, _, stderr) = Run("fill", "--id", Id, "--from", "orchestrator", "--req", request, "--request", "--section", "1", "--body", "\"- new\\n\"");

        Assert.True(exit == 0, stderr);
        var after = File.ReadAllText(request);
        Assert.StartsWith(before[..before.IndexOf("## [1] Task\n", StringComparison.Ordinal)], after, StringComparison.Ordinal);
        Assert.EndsWith("## [1] Task\n- new\n" + next, after, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeARefusedFillAcksNothing()
    {
        var request = Request(Id);
        Entry("b-1", "brief", request);

        var (exit, _, _) = Run("fill", "--id", Id, "--from", "orchestrator", "--req", request, "--body", "not json");

        Assert.NotEqual(0, exit);
        Assert.False(_graph.Mailbox.IsAcked(Box, "b-1"));
    }
}
