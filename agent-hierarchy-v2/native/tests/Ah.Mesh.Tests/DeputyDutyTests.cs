using System.Runtime.Versioning;
using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Mesh.Tests;

/// <summary>
/// A deputy on duty: it owns the team while its row is live and holds <c>orchestrator@T</c>, the chief (still the recorded owner)
/// holds <c>chief@T</c>, and a dead deputy leaves the chief the only owner again with nothing written.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class DeputyDutyTests
{
    private const int GonePid = 2147483000;
    private const string Deputy = "tm-deputy-chief";
    private const string DeputySession = "dep-s";
    private const string ChiefSession = "chief-s";

    private readonly MeshFixture _fx;
    private readonly string _project;
    private readonly string _teamFile;

    public DeputyDutyTests()
    {
        var sandbox = UnitSandbox.Create();
        _project = sandbox.Root + "/proj";
        Directory.CreateDirectory(_project);
        var vars = new Dictionary<string, string> { ["HOME"] = sandbox.Home, ["AH_HOME"] = sandbox.Root + "/ah", ["AH_TEST"] = "1" };
        _fx = MeshFixture.Create(vars, DateTimeOffset.Parse("2026-03-01T12:00:00.000Z", System.Globalization.CultureInfo.InvariantCulture), _project);
        _fx.Hierarchy.Core.Liveness = MeshModule.CreateMemberLiveness(_fx.Mailbox, _fx.Table, PlatformModule.CreateIo(null).Processes);
        _teamFile = _fx.Roster.TeamPath(_fx.Callers.RequestContext(_project).HierarchyDirectory, "tm");
        Directory.CreateDirectory(Path.GetDirectoryName(_teamFile)!);
    }

    private static int Self => Environment.ProcessId;

    /// <summary>Plants team tm: its recorded chief at <paramref name="chiefPid"/>, a deputy-chief row at <paramref name="deputyPid"/>, and <c>duty</c> when on.</summary>
    private void Team(int chiefPid, int deputyPid, bool onDuty = true, string role = "deputy-chief")
    {
        var start = _fx.OwnStart!;
        var team = new JsonObject
        {
            ["orchestrator"] = new JsonObject { ["session_id"] = ChiefSession, ["pid"] = chiefPid, ["pid_start"] = chiefPid == Self ? start : "Mon Jan  1 00:00:00 2001" },
            ["members"] = new JsonArray
            {
                new JsonObject { ["name"] = Deputy, ["role"] = role, ["session_id"] = DeputySession, ["pid"] = deputyPid, ["pid_start"] = deputyPid == Self ? start : "Mon Jan  1 00:00:00 2001" },
            },
        };
        if (onDuty)
        {
            team["duty"] = new JsonObject { ["deputy"] = Deputy, ["since"] = "2026-03-01T12:00:00.000Z", ["cause"] = "duty on" };
        }

        File.WriteAllText(_teamFile, JsonText.Stringify(team, 0));
    }

    /// <summary>The deputy's registration under its member box, at <paramref name="pid"/>: live for this process, dead for a gone pid.</summary>
    private void RegisterDeputy(int pid) =>
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(
            DeputySession, [new BoxRef($"{Deputy}@tm", _fx.Mailbox.BoxDirFor(_teamFile, Deputy))], _teamFile, "claude", pid, PidStart: pid == Self ? _fx.OwnStart : "Mon Jan  1 00:00:00 2001", Bound: true)));

    private List<string> Boxes(string session) =>
        [.. _fx.Callers.ResolveCaller(new CallerRequest(_project, session, Self, null)).Select(b => b.Address)];

    private bool Owns() => _fx.Roster.IsTeamOwnedBy(JsonText.Parse(File.ReadAllText(_teamFile)), new TeamInvoker(Self, null));

    [Fact]
    public void TheDeputyOnDutyOwnsTheTeamAndHoldsTheOrchestratorBox()
    {
        Team(GonePid, Self);

        Assert.True(Owns());
        Assert.Contains("orchestrator@tm", Boxes(DeputySession));
    }

    [Fact]
    public void NegativeTheSameRowOffDutyOwnsNothing()
    {
        Team(GonePid, Self, onDuty: false);

        Assert.False(Owns());
        Assert.DoesNotContain("orchestrator@tm", Boxes(DeputySession));
    }

    [Fact]
    public void NegativeADutyNamingALiveRowOfAnotherRoleClassOwnsNothing()
    {
        Team(GonePid, Self, role: "implementor");

        Assert.False(Owns());
    }

    [Fact]
    public void NegativeADutyNamingADeadRowOwnsNothing()
    {
        Team(GonePid, GonePid);

        Assert.False(Owns());
    }

    /// <summary>The owner proof as a marked shell of this process asks it for team tm, its ownership answered by the roster's own predicate.</summary>
    private OwnerProofResult MarkedProof() =>
        MeshModule.CheckOwnerProof(new OwnerProofInputs(
            _fx.Table, Deputy, Self, new TeamOrchestrator("tm", GonePid, "Mon Jan  1 00:00:00 2001", Deputy), [], [], _ => false, MarkedOwns: Owns));

    /// <summary>adr-58 (B16): a marked caller that owns the team as its live deputy on duty passes the owner proof.</summary>
    [Fact]
    public void TheDeputyOnDutyPassesTheOwnerProofForItsTeam()
    {
        Team(GonePid, Self);

        var proof = MarkedProof();

        Assert.True(proof.Allowed);
        Assert.Equal("deputy-on-duty", proof.Reason);
    }

    /// <summary>Negatives: the same deputy off duty, and a duty that names a row this process does not hold (any other member), keep the member-marker refusal.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void NegativeAMarkedShellThatDoesNotOwnTheTeamIsRefusedAsBefore(bool onDuty, bool rowIsThisProcess)
    {
        Team(GonePid, rowIsThisProcess ? Self : GonePid, onDuty);

        var proof = MarkedProof();

        Assert.False(proof.Allowed);
        Assert.Equal("member-marker", proof.Reason);
    }

    /// <summary>
    /// adr-58 (C1): <c>orchestrator@tm</c> is a decider box of the live deputy on duty, so the hooks keyed on it run for the deputy.
    /// Negative: the same registered session off duty decides for no team.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDeputyOnDutyHoldsItsTeamsDeciderBoxAndOffDutyNone(bool onDuty)
    {
        Team(GonePid, Self, onDuty);
        RegisterDeputy(Self);

        var boxes = _fx.Callers.SessionDeciderBoxes(_project, DeputySession);

        Assert.Equal(onDuty ? ["orchestrator@tm"] : [], boxes.Select(b => b.Address));
    }

    [Fact]
    public void TheChiefHoldsTheChiefBoxWhileTheDeputyIsLive()
    {
        Team(Self, GonePid);
        RegisterDeputy(Self);

        var boxes = Boxes(ChiefSession);

        Assert.Contains("chief@tm", boxes);
        Assert.DoesNotContain("orchestrator@tm", boxes);
    }

    [Fact]
    public void NegativeADeadDeputyLeavesTheChiefTheOrchestratorBoxWithNothingWritten()
    {
        Team(Self, GonePid);
        RegisterDeputy(GonePid);
        var before = File.ReadAllText(_teamFile);

        var boxes = Boxes(ChiefSession);

        Assert.Contains("orchestrator@tm", boxes);
        Assert.DoesNotContain("chief@tm", boxes);
        Assert.True(Owns());
        Assert.Equal(before, File.ReadAllText(_teamFile));
    }

    [Fact]
    public void AfterDutyOffUnackedMailInTheChiefBoxKeepsItTheChiefs()
    {
        Team(Self, GonePid, onDuty: false);
        var dir = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Assert.True(_fx.Mailbox.AppendEntry(dir, new JsonObject { ["v"] = 1, ["id"] = "m-left", ["kind"] = "note", ["from"] = "deputy-chief", ["to"] = "chief@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "QUESTION: x", ["route"] = "fallback" }).Ok);

        Assert.Equal(["orchestrator@tm", "chief@tm"], Boxes(ChiefSession));

        _ = _fx.Mailbox.AckIds(dir, ["m-left"], "chief");
        Assert.Equal(["orchestrator@tm"], Boxes(ChiefSession));
    }

    [Fact]
    public void NegativeATeamWithNoDutyGivesTheChiefTheOrchestratorBoxAsBefore()
    {
        Team(Self, GonePid, onDuty: false);
        RegisterDeputy(Self);

        Assert.Equal(["orchestrator@tm"], Boxes(ChiefSession));
    }

    /// <summary>A process table of one chain: 10, its parent 20 (started at <see cref="ParentStart"/>), then pid 1.</summary>
    private sealed class ChainTable : IProcessTable
    {
        internal const string ParentStart = "Sun Nov  8 12:00:00 2026";

        public IReadOnlyList<int>? Ancestors(int pid) => pid == 10 ? [20, 1] : pid == 20 ? [1] : null;

        public bool? HasAncestor(int pid, int candidate) => Ancestors(pid)?.Contains(candidate);

        public string? StartTime(long pid) => pid == 20 ? ParentStart : null;
    }

    private static NearestSession Nearest(params string[] addresses) => NearestWithDuty(Deputy, addresses);

    // the team's recorded chief (pid 5) is no ancestor of the walk; only its duty deputy matters here
    private static NearestSession NearestWithDuty(string? deputy, params string[] addresses) =>
        MeshModule.NearestRegisteredSession(new ChainTable(), 10, [new TeamOrchestrator("tm", 5, null, deputy)], [.. addresses.Select(a => new RegisteredSession(20, ChainTable.ParentStart, a))]);

    [Fact]
    public void ADeputyHoldingItsTeamsOrchestratorBoxFirstIsFoundAsItsMemberRow()
    {
        var found = Nearest("orchestrator@tm", $"{Deputy}@tm");

        Assert.Equal((NearestKind.Member, "tm", Deputy), (found.Kind, found.Team, found.Member));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tm-other")]
    public void NegativeAMemberBoxIsNotPreferredWhenTheRecordNamesNoSuchDeputyOnDuty(string? deputy)
    {
        var found = NearestWithDuty(deputy, "orchestrator@tm", $"{Deputy}@tm");

        Assert.Equal((NearestKind.Orchestrator, "tm"), (found.Kind, found.Team));
    }

    [Fact]
    public void NegativeALaneLeadOwningItsChildTeamIsStillFoundAsThatTeamsOrchestrator()
    {
        var found = Nearest("orchestrator@mo-ws1", "mo-so-ws1@mo");

        Assert.Equal((NearestKind.Orchestrator, "mo-ws1"), (found.Kind, found.Team));
    }

    [Fact]
    public void ADeadDeputyLetsTheDoorbellRingTheChiefForTheOrchestratorBoxWithNoRegistrationWrite()
    {
        Team(Self, GonePid);
        RegisterDeputy(GonePid);
        var bell = MeshModule.CreateMailDoorbell(_fx.Mailbox, _fx.Core, _fx.Files, _fx.Environment, _fx.Hooks);
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("chief@tm", _fx.Mailbox.BoxDirFor(_teamFile, "chief"))], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        var registration = JsonText.Stringify(_fx.Mailbox.ReadRegistration(ChiefSession)!, 0);
        var box = _fx.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        Directory.CreateDirectory(box);
        File.WriteAllText(box + "/entries.jsonl", JsonText.Stringify(new JsonObject { ["id"] = "1790000000000-a1", ["kind"] = "event", ["event"] = "member-down", ["from"] = "ahd", ["to"] = "orchestrator@tm", ["created"] = "2026-03-01T12:00:00.000Z", ["text"] = "member-down", ["route"] = "pull" }, 0) + "\n");

        var urgent = bell.HasUrgent(ChiefSession, DateTimeOffset.Parse("2026-03-01T12:00:01.000Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds());

        Assert.True(urgent);
        Assert.Equal(registration, JsonText.Stringify(_fx.Mailbox.ReadRegistration(ChiefSession)!, 0));
    }

    [Fact]
    public void NegativeALiveDeputyKeepsTheOrchestratorBoxOffTheChiefsDoorbell()
    {
        Team(Self, GonePid);
        RegisterDeputy(Self);
        var bell = MeshModule.CreateMailDoorbell(_fx.Mailbox, _fx.Core, _fx.Files, _fx.Environment, _fx.Hooks);
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("chief@tm", _fx.Mailbox.BoxDirFor(_teamFile, "chief"))], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        var box = _fx.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        Directory.CreateDirectory(box);
        File.WriteAllText(box + "/entries.jsonl", JsonText.Stringify(new JsonObject { ["id"] = "1790000000000-a1", ["kind"] = "event", ["event"] = "member-down", ["from"] = "ahd", ["to"] = "orchestrator@tm", ["created"] = "2026-03-01T12:00:00.000Z", ["text"] = "member-down", ["route"] = "pull" }, 0) + "\n");

        Assert.False(bell.HasUrgent(ChiefSession, DateTimeOffset.Parse("2026-03-01T12:00:01.000Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds()));
    }

    [Fact]
    public void AfterDutyOffLateChiefMailRingsTheOwnerHoldingOnlyTheOrchestratorBoxWithNoRegistrationWrite()
    {
        Team(Self, GonePid, onDuty: false);
        var bell = MeshModule.CreateMailDoorbell(_fx.Mailbox, _fx.Core, _fx.Files, _fx.Environment, _fx.Hooks);
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("orchestrator@tm", _fx.Mailbox.BoxDirFor(_teamFile, "orchestrator"))], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite("other-s", [new BoxRef("orchestrator@tm", _fx.Mailbox.BoxDirFor(_teamFile, "orchestrator"))], _teamFile, "claude", GonePid, PidStart: "Mon Jan  1 00:00:00 2001", Bound: true)));
        var registration = JsonText.Stringify(_fx.Mailbox.ReadRegistration(ChiefSession)!, 0);
        var box = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Directory.CreateDirectory(box);
        File.WriteAllText(box + "/entries.jsonl", JsonText.Stringify(new JsonObject { ["id"] = "1790000000000-a1", ["kind"] = "event", ["event"] = "member-down", ["from"] = "ahd", ["to"] = "chief@tm", ["created"] = "2026-03-01T12:00:00.000Z", ["text"] = "late report", ["route"] = "pull" }, 0) + "\n");
        var now = DateTimeOffset.Parse("2026-03-01T12:00:01.000Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

        Assert.True(bell.HasUrgent(ChiefSession, now));
        Assert.Equal(registration, JsonText.Stringify(_fx.Mailbox.ReadRegistration(ChiefSession)!, 0));
        Assert.False(bell.HasUrgent("other-s", now));
    }

    [Fact]
    public void TheChiefsTallyCountsHandledEscalatedAndWaitingAndIsToldOnlyWhenItChanges()
    {
        Team(Self, GonePid);
        RegisterDeputy(Self);
        var chief = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("chief@tm", chief)], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        var orchestrator = _fx.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        JsonObject Entry(string id, string to) => new() { ["v"] = 1, ["id"] = id, ["kind"] = "note", ["from"] = "x", ["to"] = to, ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "hi", ["route"] = "fallback" };
        Assert.True(_fx.Mailbox.AppendEntry(orchestrator, Entry("o-1", "orchestrator@tm")).Ok);
        _ = _fx.Mailbox.AckIds(orchestrator, ["o-1"], "deputy");
        var escalation = Entry("c-1", "chief@tm");
        escalation["from"] = "orchestrator@tm";
        Assert.True(_fx.Mailbox.AppendEntry(chief, escalation).Ok);

        Assert.Equal("Deputy on duty (tm): 1 handled, 1 escalated, 1 waiting on you.", _fx.Mailbox.DeputyTally(ChiefSession));
        Assert.Null(_fx.Mailbox.DeputyTally(ChiefSession));
    }

    /// <summary>ah2-1395: a member's report sent straight to the chief is direct mail, not an escalation; the deputy's own note to the chief is escalated.</summary>
    [Fact]
    public void AMemberReportSentToTheChiefIsDirectNotEscalatedAndNegativeTheDeputysForwardIsEscalated()
    {
        Team(Self, GonePid);
        RegisterDeputy(Self);
        var chief = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("chief@tm", chief)], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        Assert.True(_fx.Mailbox.AppendEntry(chief, new JsonObject { ["v"] = 1, ["id"] = "c-1", ["kind"] = "report", ["from"] = "proj-probe8@tm", ["to"] = "chief@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "DONE", ["route"] = "fallback" }).Ok);
        _ = _fx.Mailbox.AckIds(chief, ["c-1"], "chief");
        Assert.True(_fx.Mailbox.AppendEntry(chief, new JsonObject { ["v"] = 1, ["id"] = "c-2", ["kind"] = "note", ["from"] = "orchestrator@tm", ["to"] = "chief@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "QUESTION: x", ["route"] = "fallback" }).Ok);

        Assert.Equal("Deputy on duty (tm): 0 handled, 1 escalated, 1 sent to you directly, 1 waiting on you.", _fx.Mailbox.DeputyTally(ChiefSession));
    }

    /// <summary>ah2-885 S8: an entry the deputy has not acked since duty began adds a trailing clause, re-told as it changes, and is recorded on duty.tally.</summary>
    [Fact]
    public void AnEntryTheDeputyHasNotAckedSinceDutyAddsATrailingClauseAndARecordedCount()
    {
        Team(Self, GonePid);
        RegisterDeputy(Self);
        var chief = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("chief@tm", chief)], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        var orchestrator = _fx.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        JsonObject Entry(string id, string created) => new() { ["v"] = 1, ["id"] = id, ["kind"] = "report", ["from"] = "x", ["to"] = "orchestrator@tm", ["created"] = created, ["text"] = "hi", ["route"] = "fallback" };

        // negative: nothing unread, and an entry from before duty began, leave the line exactly as it was
        Assert.True(_fx.Mailbox.AppendEntry(orchestrator, Entry("o-0", "2026-03-01T11:59:59+00:00")).Ok);
        Assert.Equal("Deputy on duty (tm): 0 handled, 0 escalated, 0 waiting on you.", _fx.Mailbox.DeputyTally(ChiefSession));

        Assert.True(_fx.Mailbox.AppendEntry(orchestrator, Entry("o-1", "2026-03-01T12:00:00+00:00")).Ok);
        _fx.Clock.UtcNow = DateTimeOffset.Parse("2026-03-01T12:14:30.000Z", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal("Deputy on duty (tm): 0 handled, 0 escalated, 0 waiting on you. 1 unread in the deputy's box, oldest 14m.", _fx.Mailbox.DeputyTally(ChiefSession));
        Assert.Equal(1, JsonText.Parse(File.ReadAllText(_teamFile)).Member("duty")!.Value.Member("tally")!.Value.Member("unread")!.Value.AsNumber());

        // S8a: the age alone moving on re-tells nothing; a second unread entry (a count) does, with the age as it then stands
        _fx.Clock.UtcNow = DateTimeOffset.Parse("2026-03-01T12:20:00.000Z", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Null(_fx.Mailbox.DeputyTally(ChiefSession));
        // ah2-879, nearest non-match: an unacked entry under five minutes old is not counted yet
        Assert.True(_fx.Mailbox.AppendEntry(orchestrator, Entry("o-young", "2026-03-01T12:19:00+00:00")).Ok);
        Assert.Null(_fx.Mailbox.DeputyTally(ChiefSession));
        Assert.True(_fx.Mailbox.AppendEntry(orchestrator, Entry("o-2", "2026-03-01T12:10:00+00:00")).Ok);
        Assert.Equal("Deputy on duty (tm): 0 handled, 0 escalated, 0 waiting on you. 2 unread in the deputy's box, oldest 20m.", _fx.Mailbox.DeputyTally(ChiefSession));
        _ = _fx.Mailbox.AckIds(orchestrator, ["o-2"], "deputy");
        Assert.Equal("Deputy on duty (tm): 1 handled, 0 escalated, 0 waiting on you. 1 unread in the deputy's box, oldest 20m.", _fx.Mailbox.DeputyTally(ChiefSession));

        // negative: once the deputy acks it, the clause is gone and the line is today's text again
        _ = _fx.Mailbox.AckIds(orchestrator, ["o-1"], "deputy");
        Assert.Equal("Deputy on duty (tm): 2 handled, 0 escalated, 0 waiting on you.", _fx.Mailbox.DeputyTally(ChiefSession));
    }

    /// <summary>The chief's box after duty on with one note per text, all created at <paramref name="created"/>; returns the told tally.</summary>
    private string? TallyOfChiefNotes(string created, params string[] texts)
    {
        Team(Self, GonePid);
        RegisterDeputy(Self);
        var chief = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("chief@tm", chief)], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        for (var i = 0; i < texts.Length; i++)
        {
            Assert.True(_fx.Mailbox.AppendEntry(chief, new JsonObject { ["v"] = 1, ["id"] = $"c-{i}", ["kind"] = "note", ["from"] = Deputy, ["to"] = "chief@tm", ["created"] = created, ["text"] = texts[i], ["route"] = "fallback" }).Ok);
        }

        return _fx.Mailbox.DeputyTally(ChiefSession);
    }

    /// <summary>
    /// deputy-parity §5.2: ah's note of a deputy's chief-level act lands once in chief@tm, from orchestrator@tm, and the tally counts it on
    /// its own: not escalated, not waiting. With none the line is today's text (the tests around this one pin it).
    /// </summary>
    [Fact]
    public void ADeputyActIsOneNoteInTheChiefsBoxAndItsOwnClauseOfTheTally()
    {
        _ = TallyOfChiefNotes("2026-03-01T12:00:00+00:00");
        var hier = Path.GetDirectoryName(Path.GetDirectoryName(_teamFile))!;

        var failed = MeshModule.SendDeputyAct(_fx.Mailbox, "tm", _project, hier, "rules add", "ship-bar", "repo; said: only data loss is rework");

        Assert.Null(failed);
        var note = Assert.Single(_fx.Mailbox.ReadEntries(_fx.Mailbox.BoxDirFor(_teamFile, "chief")).Entries);
        Assert.Equal(("note", "orchestrator@tm", "DEPUTY-ACT: rules add ship-bar: repo; said: only data loss is rework"),
            (note.Member("kind")!.Value.AsString(), note.Member("from")!.Value.AsString(), note.Member("text")!.Value.AsString()));
        Assert.Equal("Deputy on duty (tm): 0 handled, 0 escalated, 1 act, 0 waiting on you.", _fx.Mailbox.DeputyTally(ChiefSession));
    }

    /// <summary>
    /// ah2-911: ahd's event mail in the chief's box is an alarm with its own clause, not an escalation; it still waits while unacked.
    /// Negatives: an event from anyone else, and a note from ahd, are escalated as before.
    /// </summary>
    [Theory]
    [InlineData("ahd", "event", "Deputy on duty (tm): 0 handled, 1 escalated, 1 alarm, 2 waiting on you.")]
    [InlineData("orchestrator@tm", "event", "Deputy on duty (tm): 0 handled, 2 escalated, 2 waiting on you.")]
    [InlineData("ahd", "note", "Deputy on duty (tm): 0 handled, 1 escalated, 1 sent to you directly, 2 waiting on you.")]
    public void AnAhdEventIsAnAlarmAndNotAnEscalation(string from, string kind, string expected)
    {
        _ = TallyOfChiefNotes("2026-03-01T12:00:00+00:00", "QUESTION: x");
        var chief = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Assert.True(_fx.Mailbox.AppendEntry(chief, new JsonObject { ["v"] = 1, ["id"] = "a-1", ["kind"] = kind, ["event"] = "member-down", ["from"] = from, ["to"] = "chief@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "ahd alarm: member-down", ["route"] = "pull" }).Ok);

        Assert.Equal(expected, _fx.Mailbox.DeputyTally(ChiefSession));
    }

    [Fact]
    public void ABriefNoteIsCountedAsABriefAndNotAsEscalatedOrWaiting() =>
        Assert.Equal("Deputy on duty (tm): 0 handled, 1 escalated, 1 brief, 1 waiting on you.", TallyOfChiefNotes("2026-03-01T12:00:00+00:00", "BRIEF 1: 2 done, 0 waits, ship no", "QUESTION: x"));

    [Fact]
    public void TwoBriefNotesArePlural() =>
        Assert.Equal("Deputy on duty (tm): 0 handled, 0 escalated, 2 briefs, 0 waiting on you.", TallyOfChiefNotes("2026-03-01T12:00:00+00:00", "BRIEF 1: a", "BRIEF 2: b"));

    [Theory]
    [InlineData("brief 1: lower case")]
    [InlineData("BRIEFING 1: no space after BRIEF")]
    [InlineData("BRIEF")]
    public void NegativeANoteNotStartingExactlyBriefSpaceIsEscalated(string text) =>
        Assert.Equal("Deputy on duty (tm): 0 handled, 1 escalated, 1 waiting on you.", TallyOfChiefNotes("2026-03-01T12:00:00+00:00", text));

    [Fact]
    public void NegativeABriefTextOfAnotherKindIsEscalated()
    {
        _ = TallyOfChiefNotes("2026-03-01T12:00:00+00:00");
        var chief = _fx.Mailbox.BoxDirFor(_teamFile, "chief");
        Assert.True(_fx.Mailbox.AppendEntry(chief, new JsonObject { ["v"] = 1, ["id"] = "k-1", ["kind"] = "brief", ["from"] = Deputy, ["to"] = "chief@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "BRIEF 1: a", ["route"] = "fallback" }).Ok);

        Assert.Equal("Deputy on duty (tm): 0 handled, 1 escalated, 1 waiting on you.", _fx.Mailbox.DeputyTally(ChiefSession));
    }

    [Fact]
    public void ABriefSentWithNoPollOnTheChiefBoxRoutesFallbackAndIsStillCountedOnce()
    {
        _ = TallyOfChiefNotes("2026-03-01T12:00:00+00:00");
        var hier = Path.GetDirectoryName(Path.GetDirectoryName(_teamFile))!;
        var brief = Path.Combine(hier, "brief-1.md");
        File.WriteAllText(brief, "# Brief 1\n");

        var sent = _fx.Mailbox.Send(new JsonObject { ["to"] = "chief@tm", ["from"] = Deputy, ["cwd"] = _project, ["hierarchy_dir"] = hier, ["kind"] = "note", ["text"] = "BRIEF 1: x", ["ref"] = brief });

        Assert.True(sent.Ok);
        Assert.Equal("fallback", sent.Value!.Get("delivery")?.AsString());
        Assert.Equal("Deputy on duty (tm): 0 handled, 0 escalated, 1 brief, 0 waiting on you.", _fx.Mailbox.DeputyTally(ChiefSession));
        Assert.Null(_fx.Mailbox.DeputyTally(ChiefSession));
    }

    [Fact]
    public void NegativeABriefCreatedBeforeDutySinceIsNotCounted() =>
        Assert.Equal("Deputy on duty (tm): 0 handled, 0 escalated, 0 waiting on you.", TallyOfChiefNotes("2026-03-01T11:59:59+00:00", "BRIEF 1: before duty"));

    [Fact]
    public void TheDoorbellServesAChiefBoxAndNotAPlainMemberBox()
    {
        var bell = MeshModule.CreateMailDoorbell(_fx.Mailbox, _fx.Core, _fx.Files, _fx.Environment, _fx.Hooks);
        Assert.True(_fx.Mailbox.WriteRegistration(new RegistrationWrite(ChiefSession, [new BoxRef("chief@tm", _fx.Mailbox.BoxDirFor(_teamFile, "chief"))], _teamFile, "claude", Self, PidStart: _fx.OwnStart, Bound: true)));
        RegisterDeputy(Self);

        Assert.True(bell.Serves(ChiefSession));
        Assert.False(bell.Serves(DeputySession));
    }
}
