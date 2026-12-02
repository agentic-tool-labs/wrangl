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

    /// <summary>The change rows of the record, oldest first.</summary>
    private IReadOnlyList<string> Changes() => StallStore.TryReadPrefix(_sandbox.AhHome, StallStore.TestChangePrefix, out var rows) ? rows : throw new IOException("the change rows cannot be read");

    private int Rows() => Changes().Count;

    /// <summary>The level row of this test's pool as <c>tokens/run_cap</c>; null when there is no row.</summary>
    private string? Recorded()
    {
        Assert.True(StallStore.TryRead(_sandbox.AhHome, StallStore.TestLevel(_slots), out var stored));
        return stored is null ? null : JsonText.Stringify(JsonText.Parse(stored).Member("tokens")!.Value, 0) + "/" + JsonText.Stringify(JsonText.Parse(stored).Member("run_cap")!.Value, 0);
    }

    private void BeTheOrchestrator()
    {
        PlantTeam(Self, FakeRunner.SelfStart);
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm");
    }

    private sealed class Killed : Exception;

    /// <summary>Runs <c>level</c> and stops it at <paramref name="where"/>, between the pool write and the row write, as a killed process stops.</summary>
    private void KilledAt(string where, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        _ = Assert.Throws<Killed>(() => TestVerb.Level(_context, args, stdout, stderr, at => _ = at == where ? throw new Killed() : 0));
    }

    /// <summary>spec token-db §5: a change that lowers what a run can get is in the pool before it is in the record, any other after it, so a kill between the two never leaves the pool above the record.</summary>
    [Fact]
    public void AKillBetweenThePoolWriteAndTheRowWriteLeavesThePoolAtTheLowerValueInBothDirections()
    {
        var level = Path.Combine(_slots, "level");
        BeTheOrchestrator();
        Assert.Equal(0, Run("level", "--tokens", "12").Code);

        // 12 → 4, killed before the row: the pool already says 4, the record still says 12
        KilledAt("before the row", "--tokens", "4");
        Assert.Equal("4\n", File.ReadAllText(level));
        Assert.Equal("12/null", Recorded());

        // the record and the pool at 4, then 4 → 12 killed after the row: the record says 12, the pool still says 4
        Assert.Equal(0, Run("level", "--tokens", "4").Code);
        Assert.Equal("4/null", Recorded());
        KilledAt("after the row", "--tokens", "12");
        Assert.Equal("4\n", File.ReadAllText(level));
        Assert.Equal("12/null", Recorded());

        // nearest non-match: a raise killed before the row has changed nothing at all
        Assert.Equal(0, Run("level", "--tokens", "4").Code);
        KilledAt("before the row", "--tokens", "12");
        Assert.Equal("4\n", File.ReadAllText(level));
        Assert.Equal("4/null", Recorded());

        // not set → 6 under a base of 8 is a lowering (file first); the reset back to the base is a raise (row first)
        Assert.Equal(0, Run("level", "--reset").Code);
        KilledAt("before the row", "--tokens", "6");
        Assert.Equal("6\n", File.ReadAllText(level));
        Assert.Equal("null/null", Recorded());
        Assert.Equal(0, Run("level", "--tokens", "6").Code);
        KilledAt("after the row", "--reset");
        Assert.Equal("6\n", File.ReadAllText(level));
        Assert.Equal("null/null", Recorded());

        // level and cap raised together, 4/default → 12/8: after the row the cap is written before the level, so a kill between
        // the two leaves one run at most 4 (pool 4, cap 8), never the 9 that level 12 with the default cap would give
        Assert.Equal(0, Run("level", "--tokens", "4").Code);
        KilledAt("after run-cap", "--tokens", "12", "--run-cap", "8");
        Assert.Equal("4\n", File.ReadAllText(level));
        Assert.Equal("8\n", File.ReadAllText(Path.Combine(_slots, "run-cap")));
        Assert.Equal("12/8", Recorded());
    }

    /// <summary>Decision D1: when the record cannot be written the pool does not change either.</summary>
    [Fact]
    public void WithNoDatabaseALevelChangeExitsOneAndThePoolFilesAreAsTheyWere()
    {
        var level = Path.Combine(_slots, "level");
        BeTheOrchestrator();
        Assert.Equal(0, Run("level", "--tokens", "12").Code);
        void DropTheDatabase()
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(_sandbox.AhHome, "state"), "ah.db*"))
            {
                File.Delete(file);
            }
        }

        // the database turns newer than this binary (read only here) after the file was written and before the row is:
        // a lowering writes the file first, so it is put back
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var between = TestVerb.Level(_context, ["--tokens", "4"], stdout, stderr, at =>
        {
            if (at == "before the row")
            {
                Assert.Equal("4\n", File.ReadAllText(level));
                Assert.True(Ah.StateDb.StateDbModule.OpenDirect(_sandbox.AhHome).Write(static tx =>
                {
                    tx.Execute("UPDATE meta SET value = '9999' WHERE key = 'schema_version'");
                    return 0;
                }).Ok);
            }
        });
        Assert.Equal(1, between);
        Assert.Contains("could not be recorded", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("nothing changed; run `ahd restart`", stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal("12\n", File.ReadAllText(level));
        Assert.Equal("12/null", Recorded());

        // and with no database nothing is written at all
        DropTheDatabase();
        var set = Run("level", "--tokens", "4");
        Assert.Equal(1, set.Code);
        Assert.Contains("nothing changed; run `ahd restart`", set.Err, StringComparison.Ordinal);
        Assert.Equal(string.Empty, set.Out);
        Assert.Equal("12\n", File.ReadAllText(level));
        Assert.False(File.Exists(Path.Combine(_slots, "run-cap")));

        // status still answers from the pool and says the record cannot be read
        var status = Run("status", "--json");
        Assert.Equal(0, status.Code);
        Assert.Equal(12, JsonText.Parse(status.Out).Member("capacity")!.Value.AsNumber());
        Assert.Contains("the level record cannot be read", status.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTeamsOrchestratorSetsTheLevelReadsItBackThroughStatusAndResetsIt()
    {
        var level = Path.Combine(_slots, "level");
        var cap = Path.Combine(_slots, "run-cap");
        Assert.Null(Recorded());

        // nearest non-match of the caller check: a member of the same team changes nothing
        FakeRunner.RegisterSelf(_graph.Mailbox, "s-impl", _teamFile, "tm-implementor@tm");
        var member = Run("level", "--tokens", "20");
        Assert.Equal(2, member.Code);
        Assert.Contains("only the user, a team's chief Orchestrator or its deputy on duty", member.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(level));
        Assert.Null(Recorded());
        Assert.Equal("base", Status().Member("source")!.Value.AsString());

        BeTheOrchestrator();
        var set = Run("level", "--tokens", "12", "--run-cap", "none", "--why", "big run");
        Assert.True(set.Code == 0, set.Err);
        Assert.DoesNotContain("could not be recorded", set.Err, StringComparison.Ordinal);
        Assert.Equal("test tokens: level base → 12; run cap default → none\n", set.Out);
        Assert.Equal("12\n", File.ReadAllText(level));
        Assert.Equal("none\n", File.ReadAllText(cap));
        Assert.Equal("12/\"none\"", Recorded());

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
        Assert.Equal("null/null", Recorded());
        Assert.Equal(2, Rows());
        // the history is in the record: the pool's journal gains no level row
        Assert.False(File.Exists(Path.Combine(_slots, "journal.jsonl")));
        var after = Status();
        Assert.True(after.Member("set_by")!.Value.IsNull);
        Assert.Equal(2, after.Member("changes")!.Value.AsArray().Count);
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
            var row = JsonText.Parse(Changes()[^1]);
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

    /// <summary>A context over this sandbox's home with its own pool; <paramref name="more"/> sets or (null) removes variables. Without <c>AH_TEST</c> it is no test-mode home.</summary>
    private CliContext ContextWith(string slots, params (string Name, string? Value)[] more)
    {
        var variables = new Dictionary<string, string?> { ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home, ["AH_SLOTS_DIR"] = slots, ["AH_TEST_TOKENS"] = "8" };
        foreach (var (name, value) in more)
        {
            variables[name] = value;
        }

        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, _runner, new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        return new CliContext(env, new RecordingExec(), _runner, "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(graph));
    }

    /// <summary>spec token-db §3.4: the pool files are made equal to the level row, files with no row are imported, and a test-mode home is never reconciled.</summary>
    [Fact]
    public void ReconcileImportsFilesThatHaveNoRowRestoresDeletedFilesRewritesNothingThatIsEqualAndNeverRunsInATestModeHome()
    {
        var slots = Path.Combine(_sandbox.Root, "real-slots");
        var level = Path.Combine(slots, "level");
        var cap = Path.Combine(slots, "run-cap");
        var real = ContextWith(slots);
        var g = real.Services!.Value;
        string? Row() => StallStore.TryRead(_sandbox.AhHome, StallStore.TestLevel(slots), out var stored) ? stored : throw new IOException("unreadable");
        void Reconcile() => TestVerb.Reconcile(real.Env, g, slots);
        int Verb(CliContext context, params string[] args)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            return TestVerb.Run(context, args, stdout, stderr);
        }

        // no row, no files: nothing is created
        Reconcile();
        Assert.Null(Row());
        Assert.False(Directory.Exists(slots));

        // no row, a file from before the record: imported as the row, with one change row, and the file stays
        Directory.CreateDirectory(slots);
        File.WriteAllText(cap, "none\n");
        Reconcile();
        var imported = JsonText.Parse(Row()!);
        Assert.True(imported.Member("tokens")!.Value.IsNull);
        Assert.Equal("none", imported.Member("run_cap")!.Value.AsString());
        Assert.Equal("import", imported.Member("by")!.Value.AsString());
        Assert.Equal("import", JsonText.Parse(Assert.Single(Changes())).Member("who")!.Value.AsString());
        Assert.Equal("none\n", File.ReadAllText(cap));

        // row and files equal: no file is written again
        StallStore.Put(g, StallStore.TestLevel(slots), "{\"tokens\":5,\"run_cap\":\"none\",\"by\":\"user\",\"at\":1,\"why\":\"\"}");
        Reconcile();
        Assert.Equal("5\n", File.ReadAllText(level));
        var old = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(level, old);
        File.SetLastWriteTimeUtc(cap, old);
        Reconcile();
        Assert.Equal(old, File.GetLastWriteTimeUtc(level));
        Assert.Equal(old, File.GetLastWriteTimeUtc(cap));

        // the files gone (a reboot), the directory with them: `ah test run` of the default pool puts them back from the row
        Directory.Delete(slots, true);
        _ = Verb(real, "run", "--", "true");
        Assert.Equal("5\n", File.ReadAllText(level));
        Assert.Equal("none\n", File.ReadAllText(cap));

        // a file edited by hand differs from the row: `ah test level` with no flag puts the row's value back
        File.WriteAllText(level, "99\n");
        Assert.Equal(0, Verb(real, "level"));
        Assert.Equal("5\n", File.ReadAllText(level));

        // a row with nothing set and stale files: the files are removed
        StallStore.Put(g, StallStore.TestLevel(slots), "{\"tokens\":null,\"run_cap\":null,\"by\":\"user\",\"at\":2,\"why\":\"\"}");
        Reconcile();
        Assert.False(File.Exists(level));
        Assert.False(File.Exists(cap));

        // the nearest inputs that must not reconcile: a test-mode home, a named pool's run, a nested run
        StallStore.Put(g, StallStore.TestLevel(slots), "{\"tokens\":5,\"run_cap\":null,\"by\":\"user\",\"at\":3,\"why\":\"\"}");
        File.WriteAllText(level, "99\n");
        var test = ContextWith(slots, ("AH_TEST", "1"));
        TestVerb.Reconcile(test.Env, test.Services!.Value, slots);
        Assert.Equal(0, Verb(test, "level"));
        _ = Verb(test, "run", "--", "true");
        _ = Verb(ContextWith(slots, ("AH_SLOT_POOL", "perf")), "run", "--", "true");
        _ = Verb(ContextWith(slots, ("AH_TEST_SLOT_HELD", "1")), "run", "--", "true");
        Assert.Equal("99\n", File.ReadAllText(level));

        // and a test-mode home never counts the machine's default pool as its own to write; its own pool, and a real home, are not held back
        Assert.True(TestVerb.LivePoolFromATest(test.Env, "/private/tmp/ahprobe.slots"));
        Assert.False(TestVerb.LivePoolFromATest(test.Env, slots));
        Assert.False(TestVerb.LivePoolFromATest(real.Env, "/private/tmp/ahprobe.slots"));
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
