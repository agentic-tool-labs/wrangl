using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.Core.Json;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary><c>ah test level</c>: a team's Orchestrator sets and clears the live test token level and run cap; <c>status</c> reads them back.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class TestLevelVerbTests : IDisposable
{
    private static readonly string Self = System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

    private readonly Sandbox _sandbox = Sandbox.PlantedFiles();
    private readonly FakeRunner _runner = FakeRunner.KnowingSelf();
    private readonly string _teamFile;
    private readonly string _slots;
    private readonly CliContext _context;
    private readonly ServiceGraph _graph;

    public TestLevelVerbTests()
    {
        var hierarchy = Path.Combine(_sandbox.Root, "hier");
        _teamFile = Path.Combine(hierarchy, "teams", "tm.json");
        _slots = Path.Combine(_sandbox.Root, "slots");
        // owned by another process until a test makes this one the Orchestrator: ownership is proved by process, not by address
        PlantTeam("999999", "Mon Jan  1 00:00:00 2001");
        var variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1",
            ["AH_HOME"] = _sandbox.AhHome,
            ["HOME"] = _sandbox.Home,
            ["WRANGL_HIERARCHY_DIR"] = hierarchy,
            ["AH_SLOTS_DIR"] = _slots,
            ["AH_TEST_TOKENS"] = "8",
        };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, _runner, new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        _context = new CliContext(env, new RecordingExec(), _runner, "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private void PlantTeam(string pid, string pidStart) => _sandbox.PlantTeam(
        _teamFile,
        "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + pid + ",\"pid_start\":\"" + pidStart + "\",\"session_id\":\"o\"},"
        + "\"members\":[{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p1\"}]}\n");

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = TestVerb.Run(_context, args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private JsonValue Status() => JsonText.Parse(Run("status", "--json").Out);

    private int Rows() => File.Exists(Path.Combine(_slots, "journal.jsonl")) ? File.ReadAllLines(Path.Combine(_slots, "journal.jsonl")).Length : 0;

    [Fact]
    public void TheTeamsOrchestratorSetsTheLevelReadsItBackThroughStatusAndResetsIt()
    {
        var level = Path.Combine(_slots, "level");
        var cap = Path.Combine(_slots, "run-cap");

        // nearest non-match of the caller check: a member of the same team changes nothing
        FakeRunner.RegisterSelf(_graph.Mailbox, "s-impl", _teamFile, "tm-implementor@tm");
        var member = Run("level", "--tokens", "20");
        Assert.Equal(2, member.Code);
        Assert.Contains("only the user, a team's chief Orchestrator or its deputy on duty", member.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(level));
        Assert.Equal("base", Status().Member("source")!.Value.AsString());

        PlantTeam(Self, FakeRunner.SelfStart);
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm");
        var set = Run("level", "--tokens", "12", "--run-cap", "none", "--why", "big run");
        Assert.True(set.Code == 0, set.Err);
        Assert.Equal("test tokens: level base → 12; run cap default → none\n", set.Out);
        Assert.Equal("12\n", File.ReadAllText(level));
        Assert.Equal("none\n", File.ReadAllText(cap));

        var status = Status();
        Assert.Equal(12, status.Member("capacity")!.Value.AsNumber());
        Assert.Equal("live", status.Member("source")!.Value.AsString());
        Assert.Equal("orchestrator@tm", status.Member("set_by")!.Value.AsString());
        Assert.Equal("big run", status.Member("why")!.Value.AsString());
        Assert.True(status.Member("run_cap")!.Value.IsNull);
        Assert.Equal(8, status.Member("base")!.Value.AsNumber());
        Assert.Single(status.Member("changes")!.Value.AsArray());

        // the same values again are no change: no second row
        var same = Run("level", "--tokens", "12");
        Assert.Equal(0, same.Code);
        Assert.Contains("unchanged", same.Out, StringComparison.Ordinal);
        Assert.Equal(1, Rows());

        // nearest non-match of the number check: 0 is not a level, and nothing changes
        var zero = Run("level", "--tokens", "0");
        Assert.Equal(2, zero.Code);
        Assert.Equal("12\n", File.ReadAllText(level));

        var reset = Run("level", "--reset");
        Assert.True(reset.Code == 0, reset.Err);
        Assert.False(File.Exists(level));
        Assert.False(File.Exists(cap));
        Assert.Equal(2, Rows());
        var after = Status();
        Assert.Equal("base", after.Member("source")!.Value.AsString());
        Assert.Equal(8, after.Member("capacity")!.Value.AsNumber());
        Assert.Equal(6, after.Member("run_cap")!.Value.AsNumber());

        var again = Run("level", "--reset");
        Assert.Equal(0, again.Code);
        Assert.Contains("nothing was set", again.Out, StringComparison.Ordinal);
        Assert.Equal(2, Rows());
    }

    /// <summary>adr-58: the lead check of <c>level</c> and <c>prio</c> admits the deputy on duty by the roster's own owner proof, and no other member.</summary>
    [Theory]
    [InlineData("tm-deputy-chief", true, 0)]
    [InlineData("tm-deputy-chief", false, 2)] // nearest non-match: the same deputy off duty
    [InlineData("tm-implementor", true, 2)] // nearest non-match: an ordinary member while another process is the deputy on duty
    public void TheDeputyOnDutyChangesTheLevelAndAPriorityAsTheChiefDoesAndNoOtherMemberDoes(string caller, bool onDuty, int expected)
    {
        // the chief is another process; this process is the caller's member row
        string Row(string name, string role) => "{\"role\":\"" + role + "\",\"name\":\"" + name + "\",\"kind\":\"claude\""
            + (name == caller ? ",\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\"" : string.Empty) + "}";
        _sandbox.PlantTeam(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":999999,\"pid_start\":\"Mon Jan  1 00:00:00 2001\",\"session_id\":\"o\"},"
            + (onDuty ? "\"duty\":{\"deputy\":\"tm-deputy-chief\"}," : string.Empty)
            + "\"members\":[" + Row("tm-deputy-chief", "deputy-chief") + "," + Row("tm-implementor", "implementor") + "]}\n");
        string[] held = expected == 0 ? [caller + "@tm", "orchestrator@tm"] : [caller + "@tm"];
        FakeRunner.RegisterSelf(_graph.Mailbox, "s-caller", _teamFile, held);
        SlotRecordOf($"q/200-{Self}", "waiter", "second");

        var level = Run("level", "--tokens", "12");
        var prio = Run("prio", Self, "high");

        Assert.True(level.Code == expected, level.Err);
        Assert.True(prio.Code == expected, prio.Err);
        Assert.Equal(expected == 0, File.Exists(Path.Combine(_slots, "level")));
        Assert.Equal(expected == 0 ? ["second:high"] : ["second:normal"], Waiting());
        Assert.Equal(expected == 0 ? "orchestrator@tm" : null, Status().Member("set_by") is { IsText: true } by ? by.AsString() : null);
    }

    [Fact]
    public void AChangeIsMailedOnceToTheOtherLiveChiefTeamAndNeverToALaneOrATeamWhoseOrchestratorIsGone()
    {
        // another team's Orchestrator is a live process that is not this one
        using var elsewhere = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sleep", "300") { UseShellExecute = false })!;
        try
        {
            var pid = elsewhere.Id.ToString(CultureInfo.InvariantCulture);
            string TeamFile(string name) => Path.Combine(Path.GetDirectoryName(_teamFile)!, name + ".json");
            void Plant(string name, string orchestrator, string more = "") => _sandbox.PlantTeam(
                TeamFile(name), "{\"team_id\":\"t-" + name + "\",\"orchestrator\":{\"pid\":" + orchestrator + ",\"pid_start\":\"x\",\"session_id\":\"s-" + name + "\"}," + more + "\"members\":[]}\n");
            Plant("other", pid);
            Plant("lane", pid, "\"parent\":{\"team\":\"tm\"},"); // nearest non-match: live, but a lane is no chief team
            Plant("gone", "999999"); // nearest non-match: a chief team whose Orchestrator is not alive
            PlantTeam(Self, FakeRunner.SelfStart);
            FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm");

            Assert.Equal(["other"], Status().Member("others")!.Value.AsArray().Select(static t => t.AsString()));
            var set = _sandbox.Mirrored(() => Run("level", "--tokens", "12", "--why", "big run"));

            Assert.True(set.Code == 0, set.Err);
            Assert.Equal("test tokens: level base → 12; run cap default → default\nshared with 1 other chief team: other; told: orchestrator@other\n", set.Out);
            var row = JsonText.Parse(File.ReadAllLines(Path.Combine(_slots, "journal.jsonl"))[^1]);
            Assert.Equal(["orchestrator@other"], row.Member("told")!.Value.AsArray().Select(static t => t.AsString()));
            Assert.Null(row.Member("not_told"));
            var inbox = MailOf("other");
            Assert.Contains("level base → 12", inbox, StringComparison.Ordinal);
            Assert.Contains("Changed by orchestrator@tm", inbox, StringComparison.Ordinal);
            Assert.Contains("Why: big run.", inbox, StringComparison.Ordinal);
            Assert.Single(_graph.Mailbox.Inbox(_graph.Mailbox.BoxDirFor(TeamFile("other"), "orchestrator")).Entries);
            Assert.Equal(string.Empty, MailOf("lane"));
            Assert.Equal(string.Empty, MailOf("gone"));

            // E2 of the spec: with a deputy on duty the chief holds chief@tm, and the mesh lets it mail another team's Orchestrator as itself
            _sandbox.PlantTeam(_teamFile, "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"duty\":{\"deputy\":\"tm-deputy-chief\"},"
                + "\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-deputy-chief\",\"kind\":\"claude\",\"transport_id\":\"p9\"}]}\n");
            using var o1 = new StringWriter();
            using var e1 = new StringWriter();
            var c1 = RulesVerb.Run(_context, ["who-may-message", "chief@tm", "orchestrator@other", "--cwd", _sandbox.Root], o1, e1);
            using var o2 = new StringWriter();
            using var e2 = new StringWriter();
            var c2 = RulesVerb.Run(_context, ["who-may-message", "orchestrator@tm", "orchestrator@other", "--cwd", _sandbox.Root], o2, e2);
            Assert.True(c1 == 0 && o1.ToString().StartsWith("yes\n", StringComparison.Ordinal), o1.ToString() + e1);
            Assert.True(c2 == 0 && o2.ToString().StartsWith("yes\n", StringComparison.Ordinal), o2.ToString() + e2);

            string MailOf(string team)
            {
                return string.Concat(_graph.Mailbox.Inbox(_graph.Mailbox.BoxDirFor(TeamFile(team), "orchestrator")).Entries.Select(static e => JsonText.Stringify(e, 0)));
            }
        }
        finally
        {
            elsewhere.Kill();
        }
    }

    /// <summary>Writes one holder or waiter record of this test process into the pool.</summary>
    private void SlotRecordOf(string dir, string file, string label)
    {
        Directory.CreateDirectory(Path.Combine(_slots, dir));
        File.WriteAllText(Path.Combine(_slots, dir, file), $"{{\"label\": \"{label}\", \"pid\": {Self}, \"pid_start\": \"{FakeRunner.SelfStart}\", \"tokens\": 2, \"since\": 1}}\n");
    }

    private string[] Waiting() => [.. Status().Member("waiters")!.Value.AsArray().Select(static w => w.Member("label")!.Value.AsString() + ":" + w.Member("priority")!.Value.AsString())];

    [Fact]
    public void ALeadPutsAWaitingRunFirstAndARunThatHoldsTokensOrIsNotInThePoolIsNotMoved()
    {
        SlotRecordOf("q/100-1", "waiter", "first");
        SlotRecordOf($"q/200-{Self}", "waiter", "second");
        Assert.Equal(["first:normal", "second:normal"], Waiting());

        // nearest non-match of the caller check: a member moves nothing
        FakeRunner.RegisterSelf(_graph.Mailbox, "s-impl", _teamFile, "tm-implementor@tm");
        Assert.Equal(2, Run("prio", Self, "high").Code);
        Assert.Equal(["first:normal", "second:normal"], Waiting());

        PlantTeam(Self, FakeRunner.SelfStart);
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm");
        // nearest non-match of the level words: an unknown one is a usage error
        Assert.Equal(2, Run("prio", Self, "urgent").Code);
        var moved = Run("prio", Self, "high", "--why", "release check");
        Assert.True(moved.Code == 0, moved.Err);
        Assert.Equal($"test priority: second (pid {Self}) normal → high\n", moved.Out);
        Assert.Equal(["second:high", "first:normal"], Waiting());
        Assert.Equal(1, Rows());
        Assert.Contains("priority of second", Run("status").Out, StringComparison.Ordinal);

        // a pid that is in no pool: exit 1
        Assert.Equal(1, Run("prio", "1", "high").Code);

        // a run that holds its tokens is not moved: exit 0 and no row
        Directory.Delete(Path.Combine(_slots, "q"), true);
        SlotRecordOf("held/50-1", "holder", "running");
        var holder = Run("prio", Self, "low");
        Assert.Equal(0, holder.Code);
        Assert.Contains("already holds its tokens", holder.Out, StringComparison.Ordinal);
        Assert.Equal(1, Rows());
    }
}
