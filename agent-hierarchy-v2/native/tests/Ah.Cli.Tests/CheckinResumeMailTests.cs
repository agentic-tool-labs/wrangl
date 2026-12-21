using System.Diagnostics;
using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs.Msg;
using Ah.Commands;
using Ah.Core.Json;
using Ah.Mesh;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>
/// b800: a Claude session resumed under a new pid, with its team record at the dead one and no registration, runs one
/// <c>ah roster checkin</c> through the real composition; then <c>ah msg next</c> works, or checkin said what is missing.
/// </summary>
[Collection("RosterServices")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class CheckinResumeMailTests : IDisposable
{
    private const int Ended = 999999; // above the macOS pid limit, so never a live process
    private const string OldStart = "2020-01-01T00:00:00.000Z";

    private static readonly string Self = System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

    private readonly Sandbox _sandbox = Sandbox.PlantedFiles();
    private readonly List<Process> _children = [];
    private readonly int _harness;
    private ServiceGraph? _graph;
    private FakeEnv? _env;

    public CheckinResumeMailTests() => _harness = Sleeper();

    private string Hierarchy => Path.Combine(_sandbox.Root, "hier");

    private string TeamFile => Path.Combine(Hierarchy, "teams", "tm.json");

    public void Dispose()
    {
        foreach (var child in _children)
        {
            child.Kill();
            child.WaitForExit();
            child.Dispose();
        }

        _sandbox.Dispose();
    }

    private int Sleeper()
    {
        var child = Process.Start(new ProcessStartInfo("sleep", "120") { UseShellExecute = false, RedirectStandardOutput = true })!;
        _children.Add(child);
        return child.Id;
    }

    /// <summary>The team <c>tm</c> as session <c>o</c> left it at <paramref name="owner"/>; this command runs under the harness <see cref="_harness"/> as <paramref name="session"/>.</summary>
    private void Resumed(string session = "o", int owner = Ended, string ownerStart = OldStart, Func<int, string>? startOf = null, int? outer = null)
    {
        _sandbox.PlantTeam(
            TeamFile,
            "{\"version\":1,\"team_id\":\"t-tm\",\"created\":\"2020-01-01T00:00:00.000Z\",\"orchestrator\":{\"pid\":" + owner.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + ownerStart + "\",\"session_id\":\"o\"},\"members\":[]}");
        _sandbox.PlantPeers(
            Hierarchy,
            "{\"status\":\"up\",\"role\":\"orchestrator\",\"session_id\":\"" + session + "\",\"pid\":" + Ended.ToString(CultureInfo.InvariantCulture) + ",\"team\":\"tm\",\"at\":\"2020-01-01T00:00:00.000Z\"}");
        var harness = _harness.ToString(CultureInfo.InvariantCulture);
        var runner = new FakeRunner
        {
            Ps = argv => argv[^1] == Self
                ? argv.Contains("ppid=") ? harness + "\n" : FakeRunner.SelfOnly(argv)
                : _children.Any(c => c.Id.ToString(CultureInfo.InvariantCulture) == argv[^1])
                    ? argv.Contains("lstart=") ? (startOf?.Invoke(int.Parse(argv[^1], CultureInfo.InvariantCulture)) ?? FakeRunner.SelfStart) + "\n"
                    : argv.Contains("ppid=") ? (outer is { } o && argv[^1] == harness ? o.ToString(CultureInfo.InvariantCulture) : "1") + "\n" : argv.Contains("command=") ? "claude\n" : null
                    : null,
        };
        _env = new FakeEnv(
            _sandbox.Home,
            _sandbox.AhHome,
            new Dictionary<string, string?>
            {
                ["AH_TEST"] = "1",
                ["AH_HOME"] = _sandbox.AhHome,
                ["HOME"] = _sandbox.Home,
                ["WRANGL_HIERARCHY_DIR"] = Hierarchy,
                ["CLAUDE_CODE_SESSION_ID"] = session,
                ["CLAUDE_PID"] = harness,
            },
            new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), _env, runner, new FakeDaemonClient { Present = false, Reply = _ => new DaemonReply(0, default, "down") });
    }

    private (int Code, JsonObject Out, string Err) Checkin(params string[] flags)
    {
        var services = new RosterComposition(_graph!, _graph!.Io.Clock, _env!);
        CommandsModule.ComposeRoster(() => services);
        var stdout = new StringWriter(CultureInfo.InvariantCulture);
        var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var code = CommandsModule.Registry.Verbs.Single(v => v.Name == "roster").Run(["checkin", .. flags, "--cwd", _sandbox.Root], stdout, stderr);
        Assert.True(stdout.ToString().Length > 0, stderr.ToString());
        return (code, JsonText.Parse(stdout.ToString()).AsObject(), stderr.ToString());
    }

    private (int Code, string Err) Next()
    {
        var context = new CliContext(_env!, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph!));
        var stdout = new StringWriter(CultureInfo.InvariantCulture);
        var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var code = MsgVerb.Run(context, ["next", "--cwd", _sandbox.Root], stdout, stderr);
        return (code, stderr.ToString());
    }

    private int RecordedPid() => (int)_graph!.Roster.ReadTeamFileAt(TeamFile).Member("orchestrator")!.Value.Member("pid")!.Value.AsNumber();

    [Fact]
    public void OneCheckinAfterAResumeWithNoRegistrationIsEnoughToReadMail()
    {
        Resumed();
        Assert.Empty(_graph!.Mailbox.AllRegistrations());

        var (code, output, err) = Checkin();

        Assert.True(code == 0, err);
        Assert.False(output.ContainsKey("mail_registered"), err);
        Assert.Equal(_harness, RecordedPid());
        var (next, nextErr) = Next();
        Assert.True(next == 0, nextErr);
    }

    [Fact]
    public void NegativeATeamWhoseRecordedOrchestratorIsStillAliveIsNotTakenAndCheckinSaysSo()
    {
        var owner = Sleeper();
        Resumed(owner: owner, ownerStart: FakeRunner.SelfStart);

        var (code, output, _) = Checkin();

        Assert.Equal(0, code);
        Assert.Equal(owner, RecordedPid());
        Assert.False(output["mail_registered"].AsBool());
        Assert.Contains("no named team records session o", output["next"].AsString(), StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeASessionALiveProcessHoldsARegistrationForIsNotReboundAndCheckinNamesThatProcess()
    {
        var other = Sleeper();
        Resumed();
        Assert.True(_graph!.Mailbox.WriteRegistration(new RegistrationWrite(
            "o", [new BoxRef("orchestrator@tm", _graph.Mailbox.BoxDirFor(TeamFile, "orchestrator"))], TeamFile, "claude", other, PidStart: FakeRunner.SelfStart, Bound: true)));

        var (_, output, _) = Checkin();

        Assert.Equal(Ended, RecordedPid());
        Assert.False(output["mail_registered"].AsBool());
        Assert.Contains("held by live pid " + other.ToString(CultureInfo.InvariantCulture), output["next"].AsString(), StringComparison.Ordinal);
        Assert.Equal(other, (int)_graph.Mailbox.ReadRegistration("o")!.Get("pid")!.Value.AsNumber());
    }

    /// <summary>After a reboot the old pid can belong to an unrelated process, which started after the row was written.</summary>
    [Fact]
    public void ASessionPidsRowWhoseReusedPidStartedLaterDoesNotHoldTheSession()
    {
        var reused = Sleeper();
        Resumed(startOf: pid => pid == reused ? "Fri Jan  1 00:00:00 2100" : FakeRunner.SelfStart);
        _graph!.Hierarchy.Status.AppendSessionPid(Hierarchy, JsonValue.FromString("o"), JsonValue.FromNumber(reused));

        var (_, output, err) = Checkin();

        Assert.False(output.ContainsKey("mail_registered"), err);
        Assert.Equal(_harness, RecordedPid());
    }

    [Fact]
    public void NegativeASessionPidsRowOfAProcessStillRunningHoldsTheSession()
    {
        var other = Sleeper();
        Resumed(startOf: _ => "Wed Jan  1 00:00:00 2020");
        _graph!.Hierarchy.Status.AppendSessionPid(Hierarchy, JsonValue.FromString("o"), JsonValue.FromNumber(other));

        var (_, output, _) = Checkin();

        Assert.Equal(Ended, RecordedPid());
        Assert.Contains("held by live pid " + other.ToString(CultureInfo.InvariantCulture), output["next"].AsString(), StringComparison.Ordinal);
    }

    /// <summary>A nested Claude session that names the outer Orchestrator's pid must not put its own session id on that live team.</summary>
    [Fact]
    public void NegativeANestedSessionNamingTheOuterHarnessDoesNotRewriteItsTeam()
    {
        var outer = Sleeper();
        const string Start = "Tue Dec 31 12:00:00 2019"; // before the team was made, in the form the session rebind reads
        Resumed(session: "o-nested", owner: outer, ownerStart: Start, startOf: _ => Start, outer: outer);

        _ = Checkin("--orchestrator-pid", outer.ToString(CultureInfo.InvariantCulture));

        Assert.Equal("o", _graph!.Roster.ReadTeamFileAt(TeamFile).Member("orchestrator")!.Value.Member("session_id")!.Value.AsString());
    }

    [Fact]
    public void NegativeAnotherSessionDoesNotTakeTheDeadOrchestratorsTeam()
    {
        Resumed(session: "o-other");

        var (_, output, _) = Checkin();

        Assert.Equal(Ended, RecordedPid());
        Assert.False(output["mail_registered"].AsBool());
        Assert.Contains("ah roster adopt", output["next"].AsString(), StringComparison.Ordinal);
    }
}
