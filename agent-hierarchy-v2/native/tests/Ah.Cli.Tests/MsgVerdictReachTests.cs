using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs.Msg;
using Ah.Core.Json;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>ah2-784: a Reviewer's verdict reaches the Orchestrator without a forward, and the Implementor's copy points at the verdict.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MsgVerdictReachTests : IDisposable
{
    private readonly Sandbox _sandbox = Sandbox.PlantedFiles();
    private readonly string _proj;
    private readonly string _main;
    private readonly string _teamFile;
    private readonly CliContext _context;
    private readonly ServiceGraph _graph;

    public MsgVerdictReachTests()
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
            + "{\"role\":\"reviewer\",\"name\":\"tm-reviewer\",\"kind\":\"claude\",\"transport_id\":\"p1\"},"
            + "{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p2\"},"
            + "{\"role\":\"architect\",\"name\":\"tm-architect\",\"kind\":\"claude\",\"transport_id\":\"p3\"}]}\n");
        var variables = new Dictionary<string, string?> { ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, FakeRunner.KnowingSelf(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        _context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private (int Exit, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = _sandbox.Mirrored(() => MsgVerb.Run(_context, [.. args, "--orchestrator-pid", System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "--team", "tm", "--cwd", _proj], stdout, stderr));
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private void As(string address) => FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, address);

    private List<JsonValue> Reports(string name) =>
        [.. _graph.Mailbox.ReadEntries(_graph.Mailbox.BoxDirFor(_teamFile, name)).Entries.Where(e => e.IsMap && e.Member("kind")?.AsString() == "report")];

    /// <summary>A request from <paramref name="fromRole"/> (as <paramref name="fromAddress"/>) to <paramref name="toRole"/>; its id and path.</summary>
    private (string Id, string Path) Request(string fromAddress, string fromRole, string toRole, string toName)
    {
        As(fromAddress);
        var made = Run("new", "--to", toRole, "--from", fromRole, "--slug", "rl", "--title", "Review it", "--to-name", toName, "--json");
        Assert.True(made.Exit == 0, made.Err);
        var request = JsonText.Parse(made.Out);
        return (request.Member("id")!.Value.AsString(), request.Member("path")!.Value.AsString());
    }

    private void Raw(string to, string from, string kind, string reference, string? link = null)
    {
        var entry = new JsonObject { ["to"] = to, ["from"] = from, ["kind"] = kind, ["ref"] = reference, ["cwd"] = _proj, ["hierarchy_dir"] = _main };
        if (link is not null)
        {
            entry["link"] = new JsonObject { ["id"] = link, ["from"] = from };
        }

        var sent = _sandbox.Mirrored(() => _graph.Mailbox.Send(entry));
        Assert.True(sent.Ok, sent.Failure?.Message);
    }

    [Fact]
    public void AVerdictOnAnImplementorOpenedReviewPutsOneReportInTheOrchestratorsBoxAndAForwardAddsNone()
    {
        var (id, _) = Request("tm-implementor@tm", "implementor", "reviewer", "tm-reviewer");
        As("tm-reviewer@tm");

        var filled = Run("fill", "--id", id, "--from", "reviewer", "--body", "\"VERDICT PASS rl@abc1234\\n- none\"");

        Assert.True(filled.Exit == 0, filled.Err);
        var verdict = JsonText.Parse(filled.Out).Member("path")!.Value.AsString();
        var report = Assert.Single(Reports("orchestrator"));
        Assert.Equal(verdict, report.Member("ref")!.Value.AsString());
        Assert.Equal($"verdict on {id}: VERDICT PASS rl@abc1234", report.Member("verdict")!.Value.AsString());

        // the Implementor still gets its copy, and its forward to the Orchestrator tells it nothing new
        Raw("tm-implementor@tm", "tm-reviewer@tm", "report", verdict);
        As("tm-implementor@tm");
        var forward = Run("send", "orchestrator@tm", "--kind", "report", "--ref", id);
        Assert.True(forward.Exit == 0, forward.Err);
        Assert.Single(Reports("orchestrator"));
        Assert.Contains(Reports("tm-implementor"), e => e.Member("ref")?.AsString() == verdict);
    }

    [Fact]
    public void NegativeAVerdictOnAnOrchestratorOpenedReviewSendsNoExtraReport()
    {
        var (id, _) = Request("orchestrator@tm", "orchestrator", "reviewer", "tm-reviewer");
        As("tm-reviewer@tm");

        var filled = Run("fill", "--id", id, "--from", "reviewer", "--body", "\"VERDICT PASS rl@abc1234\"");

        Assert.True(filled.Exit == 0, filled.Err);
        Assert.Empty(Reports("orchestrator"));

        // negative for the forward dedupe: a report of the same file that carries no verdict does not hide another sender's
        var verdict = JsonText.Parse(filled.Out).Member("path")!.Value.AsString();
        Raw("orchestrator@tm", "tm-reviewer@tm", "report", verdict);
        Raw("orchestrator@tm", "tm-implementor@tm", "report", verdict);
        Assert.Equal(2, Reports("orchestrator").Count);
    }

    [Theory]
    [InlineData("reviewer", "tm-reviewer", "DONE looked at it")]
    [InlineData("architect", "tm-architect", "VERDICT PASS rl@abc1234")]
    public void NegativeAResponseThatIsNotAReviewersVerdictSendsNoReport(string role, string name, string body)
    {
        var (id, _) = Request("tm-implementor@tm", "implementor", role, name);
        As($"{name}@tm");

        var filled = Run("fill", "--id", id, "--from", role, "--body", JsonText.Stringify(JsonValue.FromString(body), 0));

        Assert.True(filled.Exit == 0, filled.Err);
        Assert.Empty(Reports("orchestrator"));
    }

    [Fact]
    public void TheImplementorsCopyOfAReviewVerdictRefsTheVerdictAndItsForwardIsNotItsOwnReport()
    {
        // the Orchestrator's brief, the Implementor's report on it, and the request handed to the Reviewer over a link
        var (id, path) = Request("orchestrator@tm", "orchestrator", "implementor", "tm-implementor");
        As("tm-implementor@tm");
        var done = Run("fill", "--id", id, "--from", "implementor", "--body", "\"DONE built it\"");
        Assert.True(done.Exit == 0, done.Err);
        var response = JsonText.Parse(done.Out).Member("path")!.Value.AsString();
        Raw("tm-implementor@tm", "orchestrator@tm", "brief", path);
        Raw("orchestrator@tm", "tm-implementor@tm", "report", response);
        Raw("tm-reviewer@tm", "tm-implementor@tm", "brief", path, link: "lk-1");
        As("tm-reviewer@tm");
        var review = Run("fill", "--id", id, "--from", "reviewer", "--review", "--body", "\"VERDICT PASS rl@abc1234\"");
        Assert.True(review.Exit == 0, review.Err);
        var verdict = JsonText.Parse(review.Out).Member("path")!.Value.AsString();

        var back = Run("send", "tm-implementor@tm", "--kind", "report", "--ref", id);

        Assert.True(back.Exit == 0, back.Err);
        var copy = Assert.Single(Reports("tm-implementor"), e => e.Member("from")?.AsString() == "tm-reviewer@tm");
        Assert.Equal(verdict, copy.Member("ref")!.Value.AsString());
        As("tm-implementor@tm");
        var forward = Run("send", "orchestrator@tm", "--kind", "report", "--ref", verdict, "--json");
        Assert.True(forward.Exit == 0, forward.Err);
        var sent = JsonText.Parse(forward.Out).Member("entry")!.Value;
        Assert.Equal(verdict, sent.Member("ref")!.Value.AsString());
        Assert.Contains(Reports("orchestrator"), e => e.Member("ref")?.AsString() == verdict);
    }
}
