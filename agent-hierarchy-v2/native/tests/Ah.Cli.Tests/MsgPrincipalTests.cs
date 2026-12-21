using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs.Msg;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Mesh;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>
/// <c>ah msg</c> acts as the session its own process tree proves: a claimed session or pid only selects among the proven ones,
/// a write with several and no hint is ambiguous, and <c>inbox --address</c>, <c>new --from</c> and <c>route --session</c> are
/// limited to what that session holds.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MsgPrincipalTests : IDisposable
{
    private static readonly string Self = System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

    private readonly Sandbox _sandbox = Sandbox.PlantedFiles();
    private readonly FakeRunner _runner = FakeRunner.KnowingSelf();
    private readonly string _teamFile;
    private readonly CliContext _context;
    private readonly ServiceGraph _graph;
    private readonly Dictionary<string, string?> _variables;

    public MsgPrincipalTests()
    {
        var hierarchy = Path.Combine(_sandbox.Root, "hier");
        _teamFile = Path.Combine(hierarchy, "teams", "tm.json");
        _sandbox.PlantTeam(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},"
            + "\"members\":[{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p1\"}]}\n");
        var variables = _variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1",
            ["AH_HOME"] = _sandbox.AhHome,
            ["HOME"] = _sandbox.Home,
            ["WRANGL_HIERARCHY_DIR"] = hierarchy,
        };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, _runner, new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        _context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private void AsMember() => FakeRunner.RegisterSelf(_graph.Mailbox, "s-impl", _teamFile, "tm-implementor@tm");

    private void AsOrchestrator() => FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm");

    /// <summary>ah2-32: this test process is the Claude harness and the user granted it admin rights.</summary>
    private void AsAdmin()
    {
        _runner.Ps = argv => argv.Contains("command=") && argv[^1] == Self ? "claude\n" : FakeRunner.SelfOnly(argv);
        _graph.HomeDocs.Write("home.admin-grant", "{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"}");
    }

    [Fact]
    public void TheAdminStaysTheUserAndAlsoActsAsItsOwnSessionForNextAndAck()
    {
        AsAdmin();
        AsOrchestrator();
        _graph.Hierarchy.Peers.AppendDispatchRecord("o", "20260101-000000-t1aa", "implementor");

        var principal = _graph.Mailbox.PrincipalOf(System.Environment.ProcessId);
        var (next, nextErr) = Run("next", "--team", "tm");
        var (ack, ackErr) = Run("ack", "20260101-000000-t1aa");
        var (asUser, asUserErr) = Run("send", "tm-implementor@tm", "--text", "hi", "--from", "user"); // negative: a send is still the user's

        Assert.True(asUser == 0, asUserErr);
        Assert.Equal(PrincipalKind.User, principal.Kind);
        Assert.Equal("o", Assert.Single(principal.Sessions).SessionId);
        Assert.Contains("orchestrator@tm", principal.Sessions[0].Addresses);
        Assert.True(next == 0, nextErr);
        Assert.True(ack == 0, ackErr);
        Assert.True(_graph.Hierarchy.Peers.ReportAcked("o", "20260101-000000-t1aa"));
    }

    [Fact]
    public void TheAdminWithTwoSessionsAtItsProcessIsNeverRefusedForNoHintAndActsAsTheNewest()
    {
        AsAdmin();
        FakeRunner.RegisterSelf(_graph.Mailbox, "a-before-clear", _teamFile, "orchestrator@tm");
        Thread.Sleep(20); // the registrations' `at` must differ
        AsOrchestrator();
        _graph.Hierarchy.Peers.AppendDispatchRecord("o", "20260101-000000-t1aa", "implementor");

        var principal = _graph.Mailbox.PrincipalOf(System.Environment.ProcessId);
        var daemonChoice = MeshModule.ChooseSession(principal, null, write: true); // what every daemon route asks
        var (send, sendErr) = Run("send", "tm-implementor@tm", "--text", "hi");
        var (ack, ackErr) = Run("ack", "20260101-000000-t1aa");
        var (_, releaseErr) = Run("release", "e1");
        var (_, declineErr) = Run("decline", "e1", "--reason", "superseded");

        Assert.Equal(["o", "a-before-clear"], principal.Sessions.Select(s => s.SessionId)); // newest first, not by name
        Assert.Null(daemonChoice.Refusal);
        Assert.Equal("o", daemonChoice.Session?.SessionId);
        Assert.True(send == 0, sendErr);
        Assert.True(ack == 0, ackErr);
        Assert.True(_graph.Hierarchy.Peers.ReportAcked("o", "20260101-000000-t1aa"));
        Assert.False(_graph.Hierarchy.Peers.ReportAcked("a-before-clear", "20260101-000000-t1aa"));
        foreach (var err in new[] { releaseErr, declineErr })
        {
            Assert.DoesNotContain("ambiguous_session", err, StringComparison.Ordinal);
            Assert.DoesNotContain("cannot tell which address", err, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NegativeAGrantWhoseStartIsAnotherProcessesAttachesNothing()
    {
        AsAdmin();
        _graph.HomeDocs.Write("home.admin-grant", "{\"pid\":" + Self + ",\"pid_start\":\"2020-01-01T00:00:00.000Z\",\"session_id\":\"o\"}");
        AsOrchestrator();

        var principal = _graph.Mailbox.PrincipalOf(System.Environment.ProcessId);

        Assert.Equal(PrincipalKind.Session, principal.Kind); // a plain session, not the admin
    }

    /// <summary>ah2-150 D2'': a user caller that holds no session (the UI, a plain terminal) still sends as <c>user</c>.</summary>
    [Fact]
    public void NegativeAUserWithNoSessionStillSendsAsUser()
    {
        AsAdmin();
        Assert.Empty(_graph.Mailbox.PrincipalOf(System.Environment.ProcessId).Sessions);

        var (send, sendErr) = Run("send", "tm-implementor@tm", "--text", "hi");

        Assert.True(send == 0, sendErr);
        var box = Assert.Single(_graph.Mailbox.ListBoxes(), static b => b.Address == "tm-implementor@tm");
        Assert.Equal("user", Assert.Single(_graph.Mailbox.ReadEntries(box.Dir).Entries).Member("from")!.Value.AsString());
    }

    /// <summary>
    /// ah2-150 D5: an admin whose hint names a session or pid it does not hold still sends, as the user, as before ah2-150. With --team
    /// the verb's team resolution (MsgCommand.cs ResolveTeamArg) does not read the session, so only the send's own choice of sender meets the hint;
    /// without --team that resolution refuses the hint for every msg verb, as it did before ah2-150.
    /// </summary>
    [Theory]
    [InlineData("--session", "s-other")]
    [InlineData("--orchestrator-pid", "1")]
    public void TheAdminWithAnUnheldHintStillSendsAsUser(string option, string value)
    {
        AsAdmin();
        AsOrchestrator();

        var (send, sendErr) = Run("send", "tm-implementor@tm", "--text", "hi", "--team", "tm", option, value);

        Assert.True(send == 0, sendErr);
        var box = Assert.Single(_graph.Mailbox.ListBoxes(), static b => b.Address == "tm-implementor@tm");
        Assert.Equal("user", Assert.Single(_graph.Mailbox.ReadEntries(box.Dir).Entries).Member("from")!.Value.AsString());
    }

    /// <summary>ah2-150 D2': with several orchestrator boxes, only --team or the recipient's team decides; neither naming one leaves <c>user</c>, and an explicit --from is honoured as before.</summary>
    [Theory]
    [InlineData("b", null, "orchestrator@b")]
    [InlineData(null, "c", "orchestrator@c")]
    [InlineData(null, null, "user")]
    [InlineData("other", null, "user")]
    public void TheAdminsTeamIsTheOneTeamOrRecipientNames(string? toTeam, string? teamHint, string expected)
    {
        Assert.Equal(expected, _graph.Mailbox.ChooseFrom([], toTeam, null, ["orchestrator@b", "orchestrator@c"], teamHint).Value);
        Assert.Equal("orchestrator@b", _graph.Mailbox.ChooseFrom([], "other", null, ["orchestrator@b"]).Value); // its one team decides alone
        Assert.Equal("user", _graph.Mailbox.ChooseFrom([], "b", "user", ["orchestrator@b"]).Value); // explicit --from user is honoured
        Assert.Null(_graph.Mailbox.ChooseFrom([], "b", "orchestrator@b", ["orchestrator@b"]).Value); // nor may it be claimed explicitly
    }

    /// <summary>ah2-472 D3: with no address in a child team, the nearest ancestor holding exactly one (or, Amendment 6, its orchestrator@ among several) decides; no ancestor, or a real tie, stays ambiguous.</summary>
    [Fact]
    public void AChildTeamsRecipientTakesTheSenderFromItsNearestAncestor()
    {
        var mailbox = _graph.Mailbox;
        string[] two = ["orchestrator@pantry", "orchestrator@snackvote"];
        Assert.Equal("orchestrator@pantry", mailbox.ChooseFrom(two, "pantry-web", toTeamAncestors: ["pantry"]).Value);
        Assert.Equal("orchestrator@pantry", mailbox.ChooseFrom(two, "pantry-web-a", toTeamAncestors: ["pantry-web", "pantry"]).Value);
        Assert.Equal("ambiguous_address", mailbox.ChooseFrom(two, "pantry-web", toTeamAncestors: []).Failure?.Code);
        // lanes-deputy Amendment 6: an ancestor holding its orchestrator@ among several decides as it; a real tie is walked past or refuses
        Assert.Equal("orchestrator@pantry", mailbox.ChooseFrom(["chief@pantry", "orchestrator@pantry"], "pantry-web", toTeamAncestors: ["pantry"]).Value);
        Assert.Equal("orchestrator@m", mailbox.ChooseFrom(["chief@m", "orchestrator@m", "orchestrator@p"], "c", toTeamAncestors: ["m", "p"]).Value);
        Assert.Equal("orchestrator@p", mailbox.ChooseFrom(["a@m", "b@m", "orchestrator@p"], "c", toTeamAncestors: ["m", "p"]).Value);
        Assert.Equal("ambiguous_address", mailbox.ChooseFrom(["a@pantry", "b@pantry"], "pantry-web", toTeamAncestors: ["pantry"]).Failure?.Code);
        Assert.Equal("ambiguous_address", mailbox.ChooseFrom(["a@w", "b@w", "orchestrator@p"], "w", toTeamAncestors: ["p"]).Failure?.Code); // two in its own team: no walk

        // the walk: a child's parent chain, stopping at a missing record and at a cycle
        var teams = new Dictionary<string, string>
        {
            ["pantry-web-a"] = "{\"parent\":{\"team\":\"pantry-web\"}}",
            ["pantry-web"] = "{\"parent\":{\"team\":\"pantry\"}}",
            ["pantry"] = "{}",
            ["orphan"] = "{\"parent\":{\"team\":\"gone\"}}",
            ["x"] = "{\"parent\":{\"team\":\"y\"}}",
            ["y"] = "{\"parent\":{\"team\":\"x\"}}",
        };
        MeshTeam? Lookup(string name) => teams.TryGetValue(name, out var json) ? new MeshTeam(JsonText.Parse(json), null) : null;
        Assert.Equal(["pantry-web", "pantry"], mailbox.TeamAncestors("pantry-web-a", Lookup));
        Assert.Empty(mailbox.TeamAncestors("orphan", Lookup));
        Assert.Equal(["y"], mailbox.TeamAncestors("x", Lookup));
    }

    [Fact]
    public void NegativeTheAdminCannotTakeAnotherSessionsIdAndWithNoRegistrationHasNoSession()
    {
        AsAdmin();
        var (bare, bareErr) = Run("next");
        var bareSessions = _graph.Mailbox.PrincipalOf(System.Environment.ProcessId).Sessions;
        AsOrchestrator();

        var (other, otherErr) = Run("ack", "e1", "--session", "s-other");

        Assert.Empty(bareSessions);
        Assert.NotEqual(0, bare);
        Assert.Contains("unknown_address", bareErr, StringComparison.Ordinal);
        Assert.Equal(2, other);
        Assert.Contains("not_your_session", otherErr, StringComparison.Ordinal);
    }

    /// <summary>
    /// ah2-50: the team's Orchestrator record and registration name session <c>o</c> at a process that has ended; <paramref name="session"/>
    /// then starts at this process and SessionStart runs its rebind and registration. Only <c>o</c>, the owner, gets <c>orchestrator@tm</c>
    /// back; and with a checkin's roster row it is not listed as an untracked live session.
    /// </summary>
    private (CallerPrincipal Principal, int Next, string NextErr, JsonObject Orchestrator) ResumeAs(string session)
    {
        const int Ended = 999999; // above the macOS pid limit, so never a live process
        var hierarchy = Path.GetDirectoryName(Path.GetDirectoryName(_teamFile))!;
        _sandbox.PlantTeam(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"created\":\"2020-01-01T00:00:00.000Z\",\"orchestrator\":{\"pid\":" + Ended + ",\"pid_start\":\"2020-01-01T00:00:00.000Z\",\"session_id\":\"o\"},"
            + "\"members\":[{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p1\"}]}\n");
        Assert.True(_graph.Mailbox.WriteRegistration(new RegistrationWrite(
            "o", [new BoxRef("orchestrator@tm", _graph.Mailbox.BoxDirFor(_teamFile, "orchestrator"))], _teamFile, "claude", Ended, PidStart: "2020-01-01T00:00:00.000Z", Bound: true)));

        _ = _graph.Callers.RebindOwnedTeams(new RebindRequest(_sandbox.Root, session, System.Environment.ProcessId, RebindModes.Both));
        _ = _graph.Callers.RegisterCaller(new CallerRequest(_sandbox.Root, session, System.Environment.ProcessId, null));
        _graph.Hierarchy.StateCalls.AppendRosterRecord(hierarchy, new JsonObject
        {
            ["status"] = "up",
            ["role"] = "orchestrator",
            ["session_id"] = session,
            ["pid"] = System.Environment.ProcessId,
            ["pid_start"] = FakeRunner.SelfStart,
            ["team"] = "tm",
        });

        var (next, nextErr) = Run("next", "--team", "tm");
        var orchestrator = _graph.Roster.ReadTeamFileAt(_teamFile).AsObject().Get("orchestrator")!.Value.AsObject();
        return (_graph.Mailbox.PrincipalOf(System.Environment.ProcessId), next, nextErr, orchestrator);
    }

    private JsonArray Untracked(string? team) =>
        _graph.Launch.Teardown.UntrackedLive(
            Path.GetDirectoryName(Path.GetDirectoryName(_teamFile))!,
            team is null ? new Ah.Launch.TeamScope(null, NoTeam: true) : new Ah.Launch.TeamScope(team),
            new HashSet<string>(StringComparer.Ordinal) { "tm-implementor" },
            new Ah.Launch.LaunchContext(_sandbox.Root, null, "tm", new JsonObject()));

    [Fact]
    public void TheOwnerSessionResumedUnderANewPidIsOrchestratorOfItsTeamForMailAndNotUntracked()
    {
        var (principal, next, nextErr, orchestrator) = ResumeAs("o");

        Assert.Equal(System.Environment.ProcessId, (int)orchestrator.Get("pid")!.Value.AsNumber());
        Assert.Contains("orchestrator@tm", Assert.Single(principal.Sessions, s => s.SessionId == "o").Addresses);
        Assert.True(next == 0, nextErr);
        foreach (var team in new[] { "tm", null })
        {
            var rows = Untracked(team);
            Assert.False(
                rows.Any(row => row.Member("session_id") is { IsText: true } sid && sid.AsString() == "o"),
                $"untracked in scope {team ?? "(no team)"}: {JsonText.Stringify(rows, 0)}");
        }
    }

    [Fact]
    public void NegativeAnOrphanedTeamsOwnerSessionStillLiveStaysUntrackedSoReapKeepsTheTeam()
    {
        _ = ResumeAs("o");
        var self = System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        _sandbox.PlantTeam( // the owner released the team: orphaned, though its session lives on
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\","
            + "\"released\":{\"pid\":" + self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\"}},"
            + "\"members\":[{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p1\"}]}\n");

        Assert.Equal(Ah.Roster.TeamLife.Orphaned, _graph.Roster.TeamLifeOf(_graph.Roster.ReadTeamFileAt(_teamFile)));
        Assert.Contains(Untracked("tm"), row => row.Member("session_id") is { IsText: true } sid && sid.AsString() == "o");
    }

    [Fact]
    public void NegativeADifferentSessionIdUnderTheNewPidDoesNotTakeTheTeamsOrchestratorAddress()
    {
        var (principal, next, nextErr, orchestrator) = ResumeAs("o-other");

        Assert.Equal("o", orchestrator.Get("session_id")!.Value.AsString());
        Assert.Equal(999999, (int)orchestrator.Get("pid")!.Value.AsNumber());
        Assert.DoesNotContain(principal.Sessions, s => s.Addresses.Contains("orchestrator@tm"));
        Assert.Contains(Untracked("tm"), row => row.Member("session_id") is { IsText: true } sid && sid.AsString() == "o-other");
        Assert.NotEqual(0, next);
        Assert.Contains("unknown_address", nextErr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("note", true)]
    [InlineData("report", false)]
    public void ANoteRefusedForHavingNoTextSaysWhereALongerAddendumGoesAndNegativeAReportsRefusalDoesNot(string kind, bool hinted)
    {
        AsOrchestrator();

        var (code, err) = Run("send", "implementor@tm", "--kind", kind, "--text", "", "--session", "o");

        Assert.NotEqual(0, code);
        Assert.True(hinted == err.Contains("longer text goes in a file", StringComparison.Ordinal), err);
    }

    [Theory]
    [InlineData("note", "note needs --text or --ref <file>")]
    [InlineData("brief", "give exactly one of --ref, --text, --event")] // negative: a brief keeps the exactly-one rule
    public void ANoteWithNeitherTextNorRefGetsTheNoteRefusalAndItsHint(string kind, string refusal)
    {
        AsOrchestrator();

        var (code, err) = Run("send", "implementor@tm", "--kind", kind, "--session", "o");

        Assert.NotEqual(0, code);
        Assert.Contains(refusal, err, StringComparison.Ordinal);
        Assert.True(kind == "note" == err.Contains("longer text goes in a file", StringComparison.Ordinal), err);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // negative: --text beside --body-file - is a usage error, nothing is sent
    public void ANoteTakesItsTextFromBodyFileStdinWithItsNewlines(bool withText)
    {
        AsOrchestrator();
        string[] send = ["send", "implementor@tm", "--kind", "note", "--body-file", "-", "--session", "o"];
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var code = _sandbox.Mirrored(() => MsgVerb.Run(_context with { ReadStdin = () => "line one\nline two"u8.ToArray() },
            [.. withText ? [.. send, "--text", "x"] : send, "--cwd", _sandbox.Root], stdout, stderr));

        var box = _graph.Mailbox.ListBoxes().SingleOrDefault(static b => b.Address == "tm-implementor@tm");
        if (withText)
        {
            Assert.Equal(2, code);
            Assert.Contains("--text and --body-file - both give the note's text", stderr.ToString(), StringComparison.Ordinal);
            Assert.True(box is null || _graph.Mailbox.ReadEntries(box.Dir).Entries.Count == 0);
            return;
        }

        Assert.True(code == 0, stderr.ToString());
        Assert.Equal("line one\nline two", Assert.Single(_graph.Mailbox.ReadEntries(box!.Dir).Entries).Member("text")!.Value.AsString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // negative: --text beside --body-file <path> keeps the path as the ref and --text as the text
    public void ANoteFromABodyFileOutsideTheTreeCarriesTheFileText(bool withText)
    {
        AsOrchestrator();
        var outside = Directory.CreateTempSubdirectory("ah1427-");
        try
        {
            var file = Path.Combine(outside.FullName, "note.md");
            File.WriteAllText(file, "line one\nline two");
            string[] send = ["send", "implementor@tm", "--kind", "note", "--body-file", file, "--session", "o"];

            var (code, err) = Run(withText ? [.. send, "--text", "x"] : send);

            Assert.True(code == 0, err);
            var box = _graph.Mailbox.ListBoxes().Single(static b => b.Address == "tm-implementor@tm");
            var entry = Assert.Single(_graph.Mailbox.ReadEntries(box.Dir).Entries);
            Assert.Equal(withText ? "x" : "line one\nline two", entry.Member("text")!.Value.AsString());
            Assert.Equal(withText ? Path.GetFullPath(file) : null, entry.Member("ref")?.AsString());
        }
        finally
        {
            outside.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // negative: a note with neither --text nor --ref and no --body gets no --body line
    public void ANoteSentWithBodyNamesBodyAsNotASendFlagFirst(bool withBody)
    {
        AsOrchestrator();
        string[] send = ["send", "implementor@tm", "--kind", "note", "--session", "o"];

        var (code, err) = Run(withBody ? [.. send, "--body", "hello"] : send);

        Assert.NotEqual(0, code);
        Assert.Contains("note needs --text or --ref <file>", err, StringComparison.Ordinal);
        Assert.True(withBody == err.Contains("bad_request: --body is not a msg send flag: use --text \"<line>\" or --ref <abs file>; note needs", StringComparison.Ordinal), err);
    }

    private (int Exit, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = _sandbox.Mirrored(() => MsgVerb.Run(_context, [.. args, "--cwd", _sandbox.Root], stdout, stderr));
        _lastOut = stdout.ToString();
        return (exit, stderr.ToString());
    }

    private string _lastOut = string.Empty;

    [Fact]
    public void AMemberNamingTheOrchestratorsSessionIsRefusedAndItsOwnSessionSends()
    {
        AsMember();

        var (refused, why) = Run("send", "orchestrator@tm", "--text", "hi", "--session", "o");
        var (own, ownErr) = Run("send", "orchestrator@tm", "--text", "hi", "--session", "s-impl");

        Assert.Equal(2, refused);
        Assert.Contains("not_your_session", why, StringComparison.Ordinal);
        Assert.Contains("run `ah roster checkin` in this session to re-register", why, StringComparison.Ordinal);
        Assert.True(own == 0, ownErr);
        Assert.DoesNotContain("ah roster checkin", ownErr, StringComparison.Ordinal);
    }

    [Fact]
    public void AClaimedPidThatNoProvenSessionHoldsIsRefusedAndTheProvenOneIsAccepted()
    {
        AsMember();

        var (refused, why) = Run("inbox", "--orchestrator-pid", "1");
        var (own, ownErr) = Run("inbox", "--orchestrator-pid", Self);

        Assert.Equal(2, refused);
        Assert.Contains("not_your_session: pid", why, StringComparison.Ordinal);
        Assert.Contains("run `ah roster checkin` in this session to re-register", why, StringComparison.Ordinal);
        Assert.True(own == 0, ownErr);
    }

    [Fact]
    public void TwoProvenSessionsAndNoHintRefuseAWriteAsAmbiguousButLetAReadActForBoth()
    {
        AsMember();
        AsOrchestrator();

        var (write, why) = Run("ack", "e1");
        var (read, readErr) = Run("inbox");
        var (hinted, hintedErr) = Run("ack", "e1", "--session", "s-impl");

        Assert.Equal(2, write);
        Assert.Contains("ambiguous_session", why, StringComparison.Ordinal);
        Assert.True(read == 0, readErr);
        Assert.DoesNotContain("ambiguous_session", hintedErr, StringComparison.Ordinal);
        Assert.NotEqual(2, hinted);
    }

    [Fact]
    public void TheOwnerHoldingChiefReadsItsDeputysInboxAndAcksNothing()
    {
        _sandbox.PlantTeam(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},"
            + "\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-deputy-chief\",\"kind\":\"claude\",\"session_id\":\"s-dep\",\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\"},"
            + "{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p1\"}],"
            + "\"duty\":{\"deputy\":\"tm-deputy-chief\",\"since\":\"2026-03-01T12:00:00.000Z\",\"cause\":\"duty on\"}}\n");
        FakeRunner.RegisterSelf(_graph.Mailbox, "s-dep", _teamFile, "tm-deputy-chief@tm");
        // the spec's assumption: while a deputy is live on duty the owner's session resolves to chief@T
        var held = _graph.Callers.ResolveCaller(new CallerRequest(_sandbox.Root, "o", System.Environment.ProcessId, null)).Select(b => b.Address).ToList();
        Assert.Contains("chief@tm", held);
        Assert.DoesNotContain("orchestrator@tm", held);
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "chief@tm");
        var box = _graph.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        Assert.True(_graph.Mailbox.AppendEntry(box, new JsonObject { ["v"] = 1, ["id"] = "o-1", ["kind"] = "note", ["from"] = "x", ["to"] = "orchestrator@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "for the deputy", ["route"] = "fallback" }).Ok);

        var (read, readErr) = Run("inbox", "--address", "orchestrator@tm", "--session", "o");
        var listed = _lastOut;
        // nearest non-matches: a member's box of the same team, and the orchestrator@ box of another team
        var (member, memberErr) = Run("inbox", "--address", "tm-implementor@tm", "--session", "o");
        var (other, otherErr) = Run("inbox", "--address", "orchestrator@elsewhere", "--session", "o");

        Assert.True(read == 0, readErr);
        Assert.Contains("for the deputy", listed, StringComparison.Ordinal);
        Assert.False(_graph.Mailbox.IsAcked(box, "o-1"));
        Assert.Equal(2, member);
        Assert.Contains("not_your_session", memberErr, StringComparison.Ordinal);
        Assert.Equal(2, other);
        Assert.Contains("not_your_session", otherErr, StringComparison.Ordinal);
    }

    [Fact]
    public void AckingARequestIdRecordsTheResponseAsReadAndAnythingElseStaysUnknown()
    {
        AsOrchestrator();
        _graph.Hierarchy.Peers.AppendDispatchRecord("o", "20260101-000000-t1aa", "implementor");

        var (request, requestErr) = Run("ack", "20260101-000000-t1aa", "--session", "o");
        var (other, _) = Run("ack", "e1", "--session", "o");
        var (entryShaped, _) = Run("ack", "20260101-000000-t9zz", "--session", "o");
        var (nearMiss, _) = Run("ack", "20260101-000000-t1a", "--session", "o");

        Assert.True(request == 0, requestErr);
        Assert.True(_graph.Hierarchy.Peers.ReportAcked("o", "20260101-000000-t1aa"));
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("a-resumed-session", ["tm"])("20260101-000000-t1aa"));
        Assert.Equal(1, other);
        Assert.Equal(1, entryShaped);
        Assert.Equal(1, nearMiss);
        Assert.False(_graph.Hierarchy.Peers.ReportAcked("o", "e1"));
        Assert.False(_graph.Hierarchy.Peers.ReportAcked("o", "20260101-000000-t9zz"));
        Assert.False(_graph.Hierarchy.Peers.ReportAcked("o", "20260101-000000-t1a"));
    }

    [Fact]
    public void ShowOfAMailboxEntryIdNamesItsRequestAndNegativeAnUnknownIdIsStillNotFound()
    {
        AsOrchestrator();
        AsMember();
        var (made, madeErr) = Run("new", "--to", "implementor", "--from", "orchestrator", "--slug", "entry-show", "--title", "Fix test titles", "--team", "tm", "--json", "--session", "o");
        Assert.True(made == 0, madeErr);
        var request = JsonText.Parse(_lastOut.TrimEnd('\n')).Member("id")!.Value.AsString();
        var (sent, sentErr) = Run("send", "tm-implementor@tm", "--ref", request, "--kind", "brief", "--from", "orchestrator@tm", "--id", "20261117-154321-ygsz", "--session", "o");
        Assert.True(sent == 0, sentErr);

        var (entry, entryErr) = Run("show", "20261117-154321-ygsz", "--session", "s-impl");
        var (unknown, unknownErr) = Run("show", "20261117-154321-zzzz", "--session", "s-impl");
        var (byRequest, byRequestErr) = Run("show", request, "--session", "s-impl");

        Assert.Equal(1, entry);
        Assert.Contains($"20261117-154321-ygsz is a mailbox entry for {request}; run `ah msg show {request}`", entryErr, StringComparison.Ordinal);
        Assert.Equal(1, unknown);
        Assert.Contains("no request 20261117-154321-zzzz", unknownErr, StringComparison.Ordinal);
        Assert.DoesNotContain("mailbox entry", unknownErr, StringComparison.Ordinal);
        Assert.True(byRequest == 0, byRequestErr);
    }

    [Theory]
    [InlineData("hello there")]
    [InlineData(null)] // the box no longer holds the text: no text printed, the line says what the entry is
    public void ShowOfATextNotesEntryIdPrintsItsTextOrSaysItIsATextNote(string? text)
    {
        AsMember();
        var entry = new JsonObject { ["v"] = 1, ["id"] = "20261117-154321-n0te", ["kind"] = "note", ["from"] = "orchestrator@tm", ["to"] = "tm-implementor@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["route"] = "fallback" };
        if (text is not null)
        {
            entry["text"] = text;
        }

        Assert.True(_graph.Mailbox.AppendEntry(_graph.Mailbox.BoxDirFor(_teamFile, "tm-implementor"), entry).Ok);

        var (code, err) = Run("show", "20261117-154321-n0te", "--session", "s-impl");

        if (text is not null)
        {
            Assert.True(code == 0, err);
            Assert.Equal("hello there\n", _lastOut);
        }
        else
        {
            Assert.Equal(1, code);
            Assert.Contains("20261117-154321-n0te is a mailbox entry (a text note, no file); its text is no longer stored: `ah msg next` showed it once; `ah msg status 20261117-154321-n0te` gives its delivery state only", err, StringComparison.Ordinal);
            Assert.DoesNotContain("no request", err, StringComparison.Ordinal);
            Assert.Equal(string.Empty, _lastOut);
        }
    }

    /// <summary>ah2-97 D2: the team its last dismiss left empty still gives its owner <c>orchestrator@tm</c>: <c>new --from orchestrator</c> and <c>ack</c> work.</summary>
    [Fact]
    public void TheOwnerOfATeamWithNoMembersLeftKeepsItsAddressForNewAndAck()
    {
        _sandbox.PlantTeam(_teamFile, "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"members\":[]}\n");
        AsOrchestrator();
        _graph.Hierarchy.Peers.AppendDispatchRecord("o", "20260101-000000-t1ab", "implementor");

        var (made, madeErr) = Run("new", "--to", "implementor", "--from", "orchestrator", "--slug", "kept", "--title", "Keep the team", "--team", "tm", "--json");
        var (ack, ackErr) = Run("ack", "20260101-000000-t1ab");

        Assert.True(made == 0, madeErr);
        Assert.True(ack == 0, ackErr);
        Assert.Contains("orchestrator@tm", _graph.Mailbox.PrincipalOf(System.Environment.ProcessId).Sessions[0].Addresses);
    }

    /// <summary>ah2-78 D3: a composed line names a file only when it exists; else the message's id, else the base name. Negative: an existing file keeps its path.</summary>
    [Fact]
    public void NoComposedLineNamesAFileThatDoesNotExistAndNegativeAnExistingFileKeepsItsPath()
    {
        var gone = "/nowhere/.claude/ah2/msgs/20261117-154321-14ze--implementor--brief-mail--request.md";
        var goneOther = "/nowhere/notes/plan.md";
        var real = Path.Combine(_sandbox.Root, "plan.md");
        File.WriteAllText(real, "x");

        var inbox = _graph.Mailbox.RenderInbox([
            JsonText.Parse("{\"id\":\"e1\",\"kind\":\"brief\",\"from\":\"user\",\"ref\":\"" + gone + "\"}"),
            JsonText.Parse("{\"id\":\"e2\",\"kind\":\"note\",\"from\":\"user\",\"ref\":\"" + goneOther + "\"}"),
            JsonText.Parse("{\"id\":\"e3\",\"kind\":\"note\",\"from\":\"user\",\"ref\":\"" + real + "\"}"),
        ]);

        Assert.DoesNotContain("/nowhere", inbox, StringComparison.Ordinal);
        Assert.Contains("20261117-154321-14ze", inbox, StringComparison.Ordinal);
        Assert.Contains("plan.md", inbox, StringComparison.Ordinal);
        Assert.Contains(real, inbox, StringComparison.Ordinal);
        Assert.Equal("[hierarchy-msg plan.md]", MsgPointer.Token(goneOther));
        Assert.Equal("plan.md", MsgPointer.Id(goneOther));
        Assert.Equal($"[hierarchy-msg {real}]", MsgPointer.Token(real));
        Assert.Equal("[hierarchy-msg 20261117-154321-14ze]", MsgPointer.Token(gone));
    }

    private const string ExchangeId = "20261022-120000-aaaa";

    private string BodyFile(string text)
    {
        var path = Path.Combine(_sandbox.Root, "body-" + Guid.NewGuid().ToString("N")[..6] + ".md");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void ARequestWithABacklogItemIsLinkedAsARefAndAnUnknownBacklogIdExitsOne()
    {
        using (var open = Ah.StateDb.StateDbModule.Open(_sandbox.AhHome, mayCreate: true))
        {
            Assert.Equal(Ah.StateDb.StateDbAvailability.Ready, open.Status.Availability);
        }

        var addErr = new StringWriter();
        Assert.True(Ah.Cli.Verbs.BacklogVerb.Run(_context, ["add", "Groom loop", "--cwd", _sandbox.Root], new StringWriter(), addErr) == 0, addErr.ToString());
        AsOrchestrator();
        string[] Request(string item, string id) =>
            ["new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Build it", "--id", id, "--session", "o", "--item", item, "--body-file", BodyFile("do it")];

        var (unknown, why) = Run(Request("b9", "20261022-120002-cccc"));
        Assert.Equal(1, unknown);
        Assert.Contains("no backlog item b9", why, StringComparison.Ordinal);

        var (code, err) = Run(Request("b1", ExchangeId));
        Assert.True(code == 0, err);
        var show = new StringWriter();
        Assert.Equal(0, Ah.Cli.Verbs.BacklogVerb.Run(_context, ["show", "b1", "--history", "--json", "--cwd", _sandbox.Root], show, new StringWriter()));
        Assert.Contains(ExchangeId, show.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The team with tm-deputy-chief a member row registered with orchestrator@tm too, as duty on rewrites it; <paramref name="onDuty"/> sets duty.</summary>
    private void PlantDeputyTeam(bool onDuty)
    {
        _sandbox.PlantTeam(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},"
            + "\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-deputy-chief\",\"kind\":\"claude\",\"session_id\":\"s-dep\",\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\"},"
            + "{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"kind\":\"claude\",\"transport_id\":\"p1\"}]"
            + (onDuty ? ",\"duty\":{\"deputy\":\"tm-deputy-chief\",\"since\":\"2026-03-01T12:00:00.000Z\",\"cause\":\"duty on\"}" : string.Empty) + "}\n");
        FakeRunner.RegisterSelf(_graph.Mailbox, "s-dep", _teamFile, "tm-deputy-chief@tm", "orchestrator@tm");
    }

    /// <summary>
    /// ah2-1534: the deputy on duty acks a delivered entry of orchestrator@tm by its entry id; an id in no box says what ack takes.
    /// Nearest non-match: a member not on duty acking an entry of that box gets unknown and the entry stays unread.
    /// </summary>
    [Fact]
    public void TheDeputyOnDutyAcksAnEntryIdAndAnUnknownIdNamesBothIdKindsAndNegativeAMemberCannotAckTheBox()
    {
        PlantDeputyTeam(onDuty: true);
        AsMember();
        var box = _graph.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        foreach (var id in new[] { "o-1", "o-2" })
        {
            Assert.True(_graph.Mailbox.AppendEntry(box, new JsonObject { ["v"] = 1, ["id"] = id, ["kind"] = "note", ["from"] = "chief@tm", ["to"] = "orchestrator@tm", ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "for the deputy", ["route"] = "fallback" }).Ok);
        }

        var (ack, ackErr) = Run("ack", "o-1", "--session", "s-dep");
        var (unknown, _) = Run("ack", "o-none", "--session", "s-dep");
        var unknownText = _lastOut;
        var (member, _) = Run("ack", "o-2", "--session", "s-impl");
        var memberLeft = _graph.Mailbox.IsAcked(box, "o-2");
        // ah2-1546: the holder of chief@tm acks the entry left in orchestrator@tm
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "chief@tm");
        var (chief, chiefErr) = Run("ack", "o-2", "--session", "o");

        Assert.True(ack == 0, ackErr);
        Assert.True(_graph.Mailbox.IsAcked(box, "o-1"));
        Assert.Equal(1, unknown);
        Assert.Contains("unknown o-none: neither an entry id (the id in [ah-entry <id>])", unknownText, StringComparison.Ordinal);
        Assert.Equal(1, member);
        Assert.False(memberLeft);
        Assert.True(chief == 0, chiefErr);
        Assert.True(_graph.Mailbox.IsAcked(box, "o-2"));
    }

    /// <summary>
    /// #128: (2) the owner acks a chief@tm entry already delivered (acked) as a prompt after duty off, though chief@tm left its boxes;
    /// (3) the chief@tm holder reads the status of a brief it sent as orchestrator@tm. Nearest non-matches: a member acking that
    /// chief@tm entry is told whose box it is; a member's status of an entry it neither holds nor sent stays unknown.
    /// </summary>
    [Fact]
    public void TheOwnerAcksADrainedChiefEntryAndTheChiefReadsItsBriefStatus()
    {
        AsOrchestrator();
        AsMember();
        var chiefBox = _graph.Mailbox.BoxDirFor(_teamFile, "chief");
        var memberBox = _graph.Mailbox.BoxDirFor(_teamFile, "tm-implementor");
        var orchestratorBox = _graph.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        JsonObject Entry(string id, string from, string to) =>
            new() { ["v"] = 1, ["id"] = id, ["kind"] = "note", ["from"] = from, ["to"] = to, ["created"] = "2026-03-01T12:00:00+00:00", ["text"] = "t", ["route"] = "pull" };
        Assert.True(_graph.Mailbox.AppendEntry(chiefBox, Entry("c-1", "orchestrator@tm", "chief@tm")).Ok);
        _ = _graph.Mailbox.AckIds(chiefBox, ["c-1"], "prompt-hook", "o");
        Assert.True(_graph.Mailbox.AppendEntry(memberBox, Entry("b-1", "orchestrator@tm", "tm-implementor@tm")).Ok);
        Assert.True(_graph.Mailbox.AppendEntry(orchestratorBox, Entry("u-1", "user", "orchestrator@tm")).Ok);

        var (memberAck, _) = Run("ack", "c-1", "--session", "s-impl");
        var memberAckText = _lastOut;
        var (ownerAck, ownerAckErr) = Run("ack", "c-1", "--session", "o");
        var (memberStatus, _) = Run("status", "u-1", "--session", "s-impl");
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "chief@tm");
        var (chiefStatus, chiefStatusErr) = Run("status", "b-1", "--session", "o");

        Assert.Equal(1, memberAck);
        Assert.Contains("the entry is in chief@tm's box, which this session does not hold; only the owner of team tm", memberAckText, StringComparison.Ordinal);
        Assert.True(ownerAck == 0, ownerAckErr);
        Assert.Equal(2, memberStatus);
        Assert.True(chiefStatus == 0, chiefStatusErr);
    }

    /// <summary>
    /// #128 (6): msg new refuses a --to-name that is a past name of the team (left, or renamed) and writes no request. Nearest
    /// non-matches: a name the team never had is written with one warning; a current member is written with none.
    /// </summary>
    [Fact]
    public void NewRefusesAPastToNameWarnsOnAnUnknownOneAndIsSilentOnAMember()
    {
        _sandbox.PlantTeam(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + Self + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},"
            + "\"past_names\":[\"tm-gone\"],\"members\":[{\"role\":\"implementor\",\"name\":\"tm-implementor\",\"renamed_from\":\"tm-old\",\"kind\":\"claude\",\"transport_id\":\"p1\"}]}\n");
        AsOrchestrator();
        (int Exit, string Err) New(string toName) => Run(
            "new", "--type", "request", "--to", "implementor", "--to-name", toName, "--from", "orchestrator", "--team", "tm", "--slug", "s",
            "--title", "Build it", "--session", "o", "--body-file", BodyFile("do it"));
        int Requests() => Directory.GetFiles(Path.Combine(_sandbox.Root, "hier"), "*--request.md", SearchOption.AllDirectories).Length;

        var (gone, goneErr) = New("tm-gone");
        var (old, oldErr) = New("tm-old");
        var afterPast = Requests();
        var (never, neverErr) = New("tm-never");
        var afterNever = Requests();
        var (member, memberErr) = New("tm-implementor");

        Assert.NotEqual(0, gone);
        Assert.Contains("unknown_address: no team defines \"tm-gone@tm\"; members of tm: tm-implementor@tm; \"tm-gone\" is a past name in tm", goneErr, StringComparison.Ordinal);
        Assert.NotEqual(0, old);
        Assert.Contains("that member is now tm-implementor@tm", oldErr, StringComparison.Ordinal);
        Assert.Equal(0, afterPast);
        Assert.True(never == 0, neverErr);
        Assert.Contains("warning: tm-never@tm names no current member; msg send will refuse it until one exists (members: tm-implementor@tm)", neverErr, StringComparison.Ordinal);
        Assert.Equal(1, afterNever);
        Assert.True(member == 0, memberErr);
        Assert.DoesNotContain("names no current member", memberErr, StringComparison.Ordinal);
    }

    /// <summary>ah2-1162 A2.1: the deputy on duty, member marker set, writes a request with no --body-file.</summary>
    [Fact]
    public void TheDeputyOnDutyWritesARequestWithNoBodyFileDespiteTheMemberMarker()
    {
        PlantDeputyTeam(onDuty: true);
        _variables[MeshModule.MemberMarkerEnv] = "tm-deputy-chief";

        var (code, err) = Run("new", "--type", "request", "--to", "architect", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Design the lane wind-down", "--session", "s-dep");

        Assert.True(code == 0, err);
        Assert.DoesNotContain("members cannot edit msgs files", err, StringComparison.Ordinal);
    }

    /// <summary>ah2-1162 A2.1 negatives: the same call from the deputy after duty off, and from a plain marked member, keeps the rule.</summary>
    [Fact]
    public void NegativeTheDeputyOffDutyAndAPlainMemberStillNeedABodyFile()
    {
        PlantDeputyTeam(onDuty: false);
        AsMember();
        _variables[MeshModule.MemberMarkerEnv] = "tm-deputy-chief";

        var (offDuty, offErr) = Run("new", "--type", "request", "--to", "architect", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Design the lane wind-down", "--session", "s-dep");
        _variables[MeshModule.MemberMarkerEnv] = "tm-implementor";
        var (member, memberErr) = Run("new", "--type", "request", "--to", "architect", "--from", "implementor", "--team", "tm", "--slug", "s", "--title", "Design the lane wind-down", "--session", "s-impl");

        Assert.NotEqual(0, offDuty);
        Assert.Contains("members cannot edit msgs files", offErr, StringComparison.Ordinal);
        Assert.NotEqual(0, member);
        Assert.Contains("members cannot edit msgs files", memberErr, StringComparison.Ordinal);
        Assert.Contains("--body-file -", memberErr, StringComparison.Ordinal);
    }

    /// <summary>A request file in the pool, tagged <paramref name="team"/>, for <paramref name="toName"/>.</summary>
    private void PlantRequest(string id, string team, string toName)
    {
        var msgs = Path.Combine(_sandbox.Root, "hier", "msgs");
        Directory.CreateDirectory(msgs);
        File.WriteAllText(
            Path.Combine(msgs, $"{id}--implementor--t1--request.md"),
            $"---\nid: {id}\ntype: request\nto: implementor\nfrom: orchestrator\nslug: t1\nparent: null\nreason: null\neta: small\nto_name: {toName}\nfrom_name: null\nteam: {team}\ncreated: 2026-10-16T12:00:00+00:00\n---\n\n## [0] tldr\n- x\n");
    }

    /// <summary>A request file of team tm recorded <c>from: <paramref name="from"/></c> and, when given, <c>from_session</c>.</summary>
    private void PlantSentRequest(string id, string from, string? fromSession = null)
    {
        var msgs = Path.Combine(_sandbox.Root, "hier", "msgs");
        Directory.CreateDirectory(msgs);
        File.WriteAllText(
            Path.Combine(msgs, $"{id}--implementor--t1--request.md"),
            $"---\nid: {id}\ntype: request\nto: implementor\nfrom: {from}\nslug: t1\nparent: null\nreason: null\neta: small\nto_name: tm-implementor\nfrom_name: null\nteam: tm\ncreated: 2026-10-16T12:00:00+00:00\n"
            + (fromSession is null ? string.Empty : $"from_session: {fromSession}\n") + "---\n\n## [0] tldr\n- x\n");
    }

    /// <summary>ah2-1249 §9.5: deputy on duty; the chief closes its own <c>from: chief</c> request; a member may not.</summary>
    [Fact]
    public void TheChiefClosesItsOwnFromChiefRequestWhileADeputyIsOnDutyAndNegativeAMemberIsRefused()
    {
        PlantDeputyTeam(onDuty: true);
        PlantSentRequest("20261016-120000-cc01", "chief");
        PlantSentRequest("20261016-120000-cc02", "chief");
        AsMember();
        var (member, memberErr) = Run("close", "20261016-120000-cc02", "--reason", "abandoned", "--session", "s-impl");
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "chief@tm");

        var (chief, chiefErr) = Run("close", "20261016-120000-cc01", "--reason", "abandoned", "--session", "o");

        Assert.True(chief == 0, chiefErr);
        Assert.Contains("closed 20261016-120000-cc01", _lastOut, StringComparison.Ordinal);
        // AM2.1: the close records the chief's own address, never the deputy's seat
        Assert.Contains("chief@tm (session o)", ResponseText("20261016-120000-cc01"), StringComparison.Ordinal);
        Assert.DoesNotContain("orchestrator@tm", ResponseText("20261016-120000-cc01"), StringComparison.Ordinal);
        Assert.Equal(2, member);
        Assert.Contains("not_your_session", memberErr, StringComparison.Ordinal);
    }

    /// <summary>ah2-1249 §9.5: the session recorded as <c>from_session</c> closes its request; another session is refused.</summary>
    [Fact]
    public void TheRecordedWriterSessionClosesItsRequestAndNegativeAnotherSessionIsRefused()
    {
        PlantDeputyTeam(onDuty: true);
        PlantSentRequest("20261016-120000-cc03", "implementor", fromSession: "s-impl");
        PlantSentRequest("20261016-120000-cc04", "implementor", fromSession: "s-other");
        AsMember();

        var (mine, mineErr) = Run("close", "20261016-120000-cc03", "--reason", "abandoned", "--session", "s-impl");
        var (theirs, theirsErr) = Run("close", "20261016-120000-cc04", "--reason", "abandoned", "--session", "s-impl");

        Assert.True(mine == 0, mineErr);
        Assert.Contains("tm-implementor@tm (session s-impl)", ResponseText("20261016-120000-cc03"), StringComparison.Ordinal);
        Assert.DoesNotContain("orchestrator@tm", ResponseText("20261016-120000-cc03"), StringComparison.Ordinal);
        Assert.Equal(2, theirs);
        Assert.Contains("not_your_session", theirsErr, StringComparison.Ordinal);
    }

    /// <summary>ah2-1249 §9.5: a legacy <c>from: orchestrator</c> request is not opened to the chief while a deputy is on duty; the refusal names the way out.</summary>
    [Fact]
    public void NegativeTheChiefCannotCloseALegacyFromOrchestratorRequestOnDutyAndTheRefusalNamesTheDeputy()
    {
        PlantDeputyTeam(onDuty: true);
        PlantSentRequest("20261016-120000-cc05", "orchestrator");
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "chief@tm");

        var (code, err) = Run("close", "20261016-120000-cc05", "--reason", "abandoned", "--session", "o");

        Assert.Equal(2, code);
        Assert.Contains("not_your_session", err, StringComparison.Ordinal);
        Assert.Contains("the Orchestrator on duty (orchestrator@tm) can close it, or run it after duty off", err, StringComparison.Ordinal);
    }

    /// <summary>ah2-1249 AM2.3: with no deputy on duty the refusal of a legacy <c>from: orchestrator</c> request names no duty.</summary>
    [Fact]
    public void NegativeWithNoDeputyOnDutyTheLegacyRefusalHasNoDutyHint()
    {
        PlantDeputyTeam(onDuty: false);
        PlantSentRequest("20261016-120000-cc06", "orchestrator");
        AsMember();

        var (code, err) = Run("close", "20261016-120000-cc06", "--reason", "abandoned", "--session", "s-impl");

        Assert.Equal(2, code);
        Assert.Contains("not_your_session", err, StringComparison.Ordinal);
        Assert.Contains("or the session that wrote it can close it", err, StringComparison.Ordinal);
        Assert.DoesNotContain("duty off", err, StringComparison.Ordinal);
    }

    /// <summary>ah2-1249 §9.5 row 2: the deputy on duty closes a <c>from: chief</c> request as the team's Orchestrator, recorded as <c>orchestrator@tm</c>.</summary>
    [Fact]
    public void TheDeputyOnDutyClosesAFromChiefRequestAsTheOrchestrator()
    {
        PlantDeputyTeam(onDuty: true);
        PlantSentRequest("20261016-120000-cc07", "chief");

        var (code, err) = Run("close", "20261016-120000-cc07", "--reason", "abandoned", "--session", "s-dep");

        Assert.True(code == 0, err);
        Assert.Contains("orchestrator@tm (session s-dep)", ResponseText("20261016-120000-cc07"), StringComparison.Ordinal);
    }

    /// <summary>
    /// ah2-1249 §6.1 negative: a request written with no session id (no <c>fromSession</c>, or an empty one) records no <c>from_session</c>.
    /// At the writer: <c>msg new</c> refuses a request from a caller with no session, so the CLI cannot reach this case.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NegativeARequestWrittenWithNoSessionRecordsNoFromSession(string? session)
    {
        var options = new JsonObject { ["type"] = "request", ["to"] = "implementor", ["from"] = "orchestrator", ["slug"] = "s", ["team"] = "tm" };
        if (session is not null)
        {
            options["fromSession"] = session;
        }

        var made = _sandbox.Mirrored(() => _graph.Hierarchy.Messages.CreateMessage(Path.Combine(_sandbox.Root, "hier"), options));

        var text = File.ReadAllText(made.Member("path")!.Value.AsString());
        Assert.Contains("\nfrom: orchestrator\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("from_session", text, StringComparison.Ordinal);
    }

    private string ResponseText(string id) => File.ReadAllText(Directory.GetFiles(_sandbox.Root, $"{id}*--response.md", SearchOption.AllDirectories).Single());

    /// <summary>ah2-1249: <c>msg new</c> records the writer's session on a request.</summary>
    [Fact]
    public void ANewRequestRecordsTheWritersSession()
    {
        OpenExchange();

        var request = Directory.GetFiles(_sandbox.Root, $"{ExchangeId}*--request.md", SearchOption.AllDirectories).Single();

        Assert.Contains("\nfrom_session: o\n", File.ReadAllText(request), StringComparison.Ordinal);
    }

    /// <summary>ah2-1161 A2.2: a request in another team's pool addressed by name to the caller is listed; one to another name stays hidden.</summary>
    [Fact]
    public void ARequestAddressedToMyMemberNameInAnotherTeamIsListedAndNegativeAnotherNameStaysHidden()
    {
        AsMember();
        PlantRequest("20261016-120000-ff01", "mgr", "tm-implementor");
        PlantRequest("20261016-120000-ff02", "mgr", "mgr-implementor");

        var (code, err) = Run("list", "--json", "--session", "s-impl");

        Assert.True(code == 0, err);
        Assert.Contains("20261016-120000-ff01", _lastOut, StringComparison.Ordinal);
        Assert.DoesNotContain("20261016-120000-ff02", _lastOut, StringComparison.Ordinal);
    }

    private void OpenExchange()
    {
        AsOrchestrator();
        var (code, err) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Fix test titles", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("do it"));
        Assert.True(code == 0, err);
    }

    private void FileResponse(string text, string? sha = null)
    {
        AsMember();
        var (code, err) = Run(["new", "--type", "response", "--id", ExchangeId, "--team", "tm", "--from", "implementor", "--session", "s-impl", "--body-file", BodyFile(text), .. sha is null ? Array.Empty<string>() : ["--sha", sha]]);
        Assert.True(code == 0, err);
    }

    [Fact]
    public void ARequestToAReviewerWithNoGoalWarnsOnStderrButIsWrittenAndOneToAnImplementorDoesNot()
    {
        AsOrchestrator();
        var empty = BodyFile("## [0] tldr\n- none\n## [1] goal\n- none\n## [2] context\n- some background\n## [5] acceptance\n- none\n");

        var (review, reviewErr) = Run("new", "--type", "request", "--to", "reviewer", "--from", "orchestrator", "--team", "tm", "--slug", "r", "--title", "Review it", "--id", "20261022-120001-bbbb", "--session", "o", "--body-file", empty);
        var (impl, implErr) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "i", "--title", "Build it", "--id", "20261022-120002-cccc", "--session", "o", "--body-file", empty);

        Assert.True(review == 0, reviewErr);
        Assert.Contains("Missing: goal, acceptance", reviewErr, StringComparison.Ordinal);
        Assert.Contains("Minimal accepted shape", reviewErr, StringComparison.Ordinal);
        var warning = reviewErr.Split('\n').Single(l => l.Contains("Missing:", StringComparison.Ordinal));
        Assert.StartsWith("warning: a Reviewer brief needs its intent.", warning, StringComparison.Ordinal);
        Assert.EndsWith("The brief was written and can be sent.", warning, StringComparison.Ordinal);
        Assert.True(impl == 0, implErr);
        Assert.DoesNotContain("Missing:", implErr, StringComparison.Ordinal);
    }

    [Fact]
    public void ARequestToAReviewerWithALabelledGoalAndAcceptanceDoesNotWarn()
    {
        AsOrchestrator();
        var labelled = BodyFile("Goal: ship X, per the spec.\n\nAcceptance: the tests pass.\n");

        var (code, err) = Run("new", "--type", "request", "--to", "reviewer", "--from", "orchestrator", "--team", "tm", "--slug", "r", "--title", "Review it", "--id", "20261022-120001-bbbb", "--session", "o", "--body-file", labelled);

        Assert.True(code == 0, err);
        Assert.DoesNotContain("Missing:", err, StringComparison.Ordinal);
    }

    [Fact]
    public void AckOfAnExchangeIdFromTheDispatcherWithAFiledResponseRecordsTheAckForTheTeamsOrchestrator()
    {
        OpenExchange();
        FileResponse("DONE s\n- built");

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.True(_graph.Hierarchy.Peers.ReportAckedFor("some-later-session", ["tm"])(ExchangeId));
    }

    private string SendReportEntryNaming(string reference)
    {
        AsMember();
        var (code, err) = Run("send", "orchestrator@tm", "--kind", "report", "--ref", reference, "--session", "s-impl");
        Assert.True(code == 0, err);
        var id = System.Text.RegularExpressions.Regex.Match(_lastOut, "^entry ([A-Za-z0-9-]+) ");
        Assert.True(id.Success, _lastOut);
        return id.Groups[1].Value;
    }

    [Fact]
    public void AckOfAReportEntryThatNamesAnExchangeRecordsTheReportAckedForThatExchange()
    {
        OpenExchange();
        FileResponse("STATUS s\n- built");
        var response = Directory.GetFiles(_sandbox.Root, "*--response.md", SearchOption.AllDirectories).Single();
        var entry = SendReportEntryNaming(response);
        AsOrchestrator();

        var (code, err) = Run("ack", entry, "--session", "o");

        Assert.True(code == 0, err);
        Assert.True(_graph.Hierarchy.Peers.ReportAckedFor("some-later-session", ["tm"])(ExchangeId));
    }

    [Fact]
    public void NegativeAckOfAReportEntryWhoseRefNamesNoExchangeRecordsNothing()
    {
        OpenExchange();
        FileResponse("STATUS s\n- built");
        var response = Directory.GetFiles(_sandbox.Root, "*--response.md", SearchOption.AllDirectories).Single();
        var stray = Path.Combine(Path.GetDirectoryName(response)!, "20261022-999999-zzzz--orchestrator--s--response.md");
        File.WriteAllText(stray, "---\nid: 20261022-999999-zzzz\n---\nx\n");
        var entry = SendReportEntryNaming(stray);
        AsOrchestrator();

        var (code, err) = Run("ack", entry, "--session", "o");

        Assert.True(code == 0, err);
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("some-later-session", ["tm"])("20261022-999999-zzzz"));
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("some-later-session", ["tm"])(ExchangeId));
    }

    private string RollupFile => Path.Combine(_sandbox.Root, "hier", "progress", "tm", "rollup.md");

    // per-dir-files-to-db S11d: the rollup is a progress_docs row
    private string RollupText() => Ah.TestKit.TestProgressDocs.Read(_sandbox.AhHome, RollupFile);

    private const string BlockBegin = "<!-- ah:rollup-block:begin (managed by ah; text between the markers is rewritten) -->";

    private void SeedRollup(params string[] rows)
    {
        Ah.TestKit.TestProgressDocs.WriteFile(_sandbox.AhHome, RollupFile, "# mine\n" + BlockBegin + "\n" + string.Join("\n", rows) + "\n<!-- ah:rollup-block:end -->\n");
    }

    [Fact]
    public void AckOfAnExchangeSetsItsRollupLineToAckedKeepingStreamFromAndPathAndRestampingTheTime()
    {
        OpenExchange();
        FileResponse("DONE s\n- built");
        SeedRollup(
            "main | other | DONE | tm-reviewer | 2026-01-01T00:00:00Z | a (ah msg show a response)",
            "stream-a | s | DONE | tm-implementor | 2026-01-01T00:00:00Z | b (ah msg show b response)");

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        var rows = RollupText().Split('\n').Where(l => l.Contains(" | ", StringComparison.Ordinal)).ToList();
        Assert.Equal("main | other | DONE | tm-reviewer | 2026-01-01T00:00:00Z | a (ah msg show a response)", rows[0]);
        var cells = rows[1].Split(" | ");
        Assert.Equal(["stream-a", "s", "acked", "tm-implementor"], cells[..4]);
        Assert.NotEqual("2026-01-01T00:00:00Z", cells[4]);
        Assert.EndsWith("Z", cells[4], StringComparison.Ordinal);
        Assert.Equal("b (ah msg show b response)", cells[5]);
        Assert.StartsWith("# mine\n", RollupText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AckOfAnExchangeWhoseSlugHasNoRollupLineAddsNoLineAndCreatesNoRollup()
    {
        OpenExchange();
        FileResponse("DONE s\n- built");

        var (none, noneErr) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(none == 0, noneErr);
        Assert.False(Ah.TestKit.TestProgressDocs.Exists(_sandbox.AhHome, RollupFile));
    }

    [Fact]
    public void AckOfAnExchangeLeavesAnotherSlugsLineAndABlocklessRollupAlone()
    {
        OpenExchange();
        FileResponse("DONE s\n- built");
        SeedRollup("main | other | DONE | tm-reviewer | 2026-01-01T00:00:00Z | a (ah msg show a response)");
        var before = RollupText();

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.Equal(before, RollupText());
    }

    [Fact]
    public void NegativeAMembersAckOfAnExchangeItDidNotDispatchLeavesTheRollupLineAlone()
    {
        OpenExchange();
        FileResponse("DONE s\n- built");
        SeedRollup("main | s | DONE | tm-implementor | 2026-01-01T00:00:00Z | b (ah msg show b response)");
        var before = RollupText();

        var (member, _) = Run("ack", ExchangeId, "--session", "s-impl");

        Assert.Equal(1, member);
        Assert.Equal(before, RollupText());
    }

    [Fact]
    public void NegativeAckOfAnExchangeWithNoResponseIsRefusedAndOneTheCallerDidNotDispatchStaysUnknown()
    {
        OpenExchange();

        var (none, _) = Run("ack", ExchangeId, "--session", "o");
        var noneOut = _lastOut;
        FileResponse("DONE s\n- built");
        var (member, _) = Run("ack", ExchangeId, "--session", "s-impl");

        Assert.Equal(1, none);
        Assert.Contains($"has no response yet {ExchangeId}", noneOut, StringComparison.Ordinal);
        Assert.Equal(1, member);
        Assert.Contains($"sent by orchestrator, not this session: {ExchangeId}", _lastOut, StringComparison.Ordinal);
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("s-impl", ["tm"])(ExchangeId));
    }

    [Fact]
    public void NegativeAMembersAckOfItsOwnExchangeNeverCountsForTheOrchestrator()
    {
        const string id = "20261022-120003-dddd";
        AsMember();
        var (opened, openErr) = Run("new", "--type", "request", "--to", "orchestrator", "--from", "implementor", "--team", "tm", "--slug", "q", "--title", "Fix test titles", "--id", id, "--session", "s-impl", "--body-file", BodyFile("what now"));
        Assert.True(opened == 0, openErr);
        AsOrchestrator();
        var (answered, answerErr) = Run("new", "--type", "response", "--id", id, "--team", "tm", "--from", "orchestrator", "--session", "o", "--body-file", BodyFile("DONE q\n- answer"));
        Assert.True(answered == 0, answerErr);

        var (code, err) = Run("ack", id, "--session", "s-impl");

        Assert.True(code == 0, err);
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("o", ["tm"])(id));
        Assert.True(_graph.Hierarchy.Peers.ReportAckedFor("s-impl")(id));
    }

    private string LinkItem(string item, string requestId, string owner)
    {
        var pool = HierarchyModule.ProgressPoolOf(_graph.Config.MainHierarchyDir(_sandbox.Root), Path.Combine(_sandbox.Root, "hier"));
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(pool, "tm", "_run", "o@tm", [new PlanInput(item, "add", "Do " + item), new PlanInput(item, "next")]).Refused);
        Assert.Null(HierarchyModule.ChecklistOnDispatch(progress, pool, "tm", item, owner, requestId, "o@tm", null));
        return pool;
    }

    private string StateOf(string pool, string item) => _graph.Hierarchy.Progress.ReadPlan(pool, "tm", "_run")!.Items.Single(i => i.Item == item).State;

    private string ChecklistPool => HierarchyModule.ProgressPoolOf(_graph.Config.MainHierarchyDir(_sandbox.Root), Path.Combine(_sandbox.Root, "hier"));

    private IReadOnlyList<PlanItem> RunItems() => _graph.Hierarchy.Progress.ReadPlan(ChecklistPool, "tm", "_run")?.Items ?? [];

    private (int Exit, string Err) OrchestratorRequest(string id, string slug = "s", params string[] extra) =>
        Run(["new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", slug, "--title", "Make UI slick", "--id", id, "--session", "o", "--body-file", BodyFile("do it"), .. extra]);

    [Fact]
    public void AnOrchestratorRequestWithNoItemAddsARunItemFromItsTitleLinksItAndSaysSoOnStderr()
    {
        AsOrchestrator();

        var (code, err) = OrchestratorRequest(ExchangeId);

        Assert.True(code == 0, err);
        var item = Assert.Single(RunItems());
        Assert.Equal("Make UI slick", item.Title);
        Assert.True(HierarchyModule.ChecklistIsAuto(item), item.Item);
        Assert.Contains(ExchangeId, item.Refs ?? []);
        Assert.Equal("dispatched", HierarchyModule.ChecklistDisplayState(item.State));
        Assert.Contains($"note: {ExchangeId} was not on the checklist; added item _run/{item.Item} and linked it.", err, StringComparison.Ordinal);
        Assert.Contains("--ref", err, StringComparison.Ordinal);
        Assert.Contains("--item", err, StringComparison.Ordinal);
        Assert.Single(err.Split('\n'), static l => l.StartsWith("note: ", StringComparison.Ordinal));
    }

    [Fact]
    public void TheAutoLinkLeavesStdoutAndTheExitCodeAsAnItemLinkedRequestHasThem()
    {
        AsOrchestrator();
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "o@tm", [new PlanInput("given", "add", "Given"), new PlanInput("given", "next")]).Refused);
        const string hinted = "20261022-120010-hhhh";
        const string linked = "20261022-120011-llll";

        var (hintedCode, hintedErr) = OrchestratorRequest(hinted);
        var hintedOut = _lastOut;
        var (linkedCode, linkedErr) = OrchestratorRequest(linked, "s", "--item", "given");

        Assert.Equal(linkedCode, hintedCode);
        Assert.Equal(_lastOut, hintedOut.Replace(hinted, linked, StringComparison.Ordinal));
        Assert.Contains("note: " + hinted, hintedErr, StringComparison.Ordinal);
        Assert.DoesNotContain("not on the checklist", linkedErr, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeAnOrchestratorRequestWithAnItemAddsNoItemAndPrintsNoHint()
    {
        AsOrchestrator();
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "o@tm", [new PlanInput("given", "add", "Given"), new PlanInput("given", "next")]).Refused);

        var (code, err) = OrchestratorRequest(ExchangeId, "s", "--item", "given");

        Assert.True(code == 0, err);
        Assert.DoesNotContain("not on the checklist", err, StringComparison.Ordinal);
        Assert.Equal("given", Assert.Single(RunItems()).Item);
    }

    [Fact]
    public void NegativeTheRunsPipelineAnchorAddsNoItemAndPrintsNoHint()
    {
        AsOrchestrator();

        var (code, err) = OrchestratorRequest(ExchangeId, HierarchyModule.PipelineAnchorSlug);

        Assert.True(code == 0, err);
        Assert.DoesNotContain("not on the checklist", err, StringComparison.Ordinal);
        Assert.Empty(RunItems());
    }

    [Fact]
    public void NegativeAMembersRequestAndAResponseAddNoItemAndPrintNoHint()
    {
        AsMember();
        var (asked, askedErr) = Run("new", "--type", "request", "--to", "orchestrator", "--from", "implementor", "--team", "tm", "--slug", "q", "--title", "Fix test titles", "--id", ExchangeId, "--session", "s-impl", "--body-file", BodyFile("what now"));
        AsOrchestrator();
        var (answered, answeredErr) = Run("new", "--type", "response", "--id", ExchangeId, "--team", "tm", "--from", "orchestrator", "--session", "o", "--body-file", BodyFile("answer"));

        Assert.True(asked == 0, askedErr);
        Assert.True(answered == 0, answeredErr);
        Assert.DoesNotContain("not on the checklist", askedErr + answeredErr, StringComparison.Ordinal);
        Assert.Empty(RunItems());
    }

    [Fact]
    public void ASubOrchestratorsRequestWithNoItemIsAddedAndLinkedOnItsOwnTeam()
    {
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "sub-orchestrator@tm");

        var (code, err) = Run("new", "--type", "request", "--to", "implementor", "--from", "sub-orchestrator", "--team", "tm", "--slug", "s", "--title", "Make UI slick", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("do it"));

        Assert.True(code == 0, err);
        Assert.Contains(ExchangeId, Assert.Single(RunItems()).Refs ?? []);
        Assert.Contains($"note: {ExchangeId} was not on the checklist; added item _run/", err, StringComparison.Ordinal);
        Assert.Contains("ah msg new --item", err, StringComparison.Ordinal);
    }

    [Fact]
    public void ASubOrchestratorsRequestInItsOwnChildTeamRecordsThatTeamAsOneItLeads()
    {
        // ah2-49: tm records this process as its orchestrator, so the lane lead filing into tm leads tm
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "sub-orchestrator@tm");

        var (code, err) = Run("new", "--type", "request", "--to", "implementor", "--from", "sub-orchestrator", "--team", "tm", "--slug", "s", "--title", "Make UI slick", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("do it"));

        Assert.True(code == 0, err);
        var path = Path.Combine(Path.GetDirectoryName(_teamFile)!, "..", "msgs", $"{ExchangeId}--implementor--s--request.md");
        var leads = _graph.Hierarchy.Core.ReadMsgFile(Path.GetFullPath(path)).Member("fm")?.Member("from_leads");
        Assert.Contains("tm", (leads?.AsString() ?? "<none>").Split(','));
    }

    /// <summary>ah2-885 S4: the chief beside a deputy holds chief@tm; its <c>--from chief --item</c> request is written and the item dispatched to the addressee.</summary>
    [Fact]
    public void TheChiefsRequestLinksItsItemAndDispatchesItToTheAddressee()
    {
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "chief@tm");
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "o@tm", [new PlanInput("given", "add", "Given"), new PlanInput("given", "next")]).Refused);

        var (code, err) = Run("new", "--type", "request", "--to", "implementor", "--from", "chief", "--team", "tm", "--slug", "s", "--title", "Make UI slick", "--item", "given", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("do it"));

        Assert.True(code == 0, err);
        var item = Assert.Single(RunItems());
        Assert.Contains(ExchangeId, item.Refs ?? []);
        Assert.Equal("dispatched", HierarchyModule.ChecklistDisplayState(item.State));
        Assert.Equal("implementor", item.Holder); // the addressee: this fixture's request names the role, no to_name
    }

    private string? RequestFrom(string id)
    {
        var path = Path.Combine(Path.GetDirectoryName(_teamFile)!, "..", "msgs", $"{id}--implementor--s--request.md");
        return _graph.Hierarchy.Core.ReadMsgFile(Path.GetFullPath(path)).Member("fm")?.Member("from")?.AsString();
    }

    private (int Exit, string Err) RequestFromOrchestrator() =>
        Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Make UI slick", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("do it"));

    /// <summary>ah2-885 S5 (D2): a chief holding chief@tm and no orchestrator@tm types <c>--from orchestrator</c>: accepted, recorded as chief, one note.</summary>
    [Fact]
    public void AChiefBesideADeputyTypingFromOrchestratorIsRecordedAsChiefWithOneNote()
    {
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "chief@tm");

        var (code, err) = RequestFromOrchestrator();

        Assert.True(code == 0, err);
        Assert.Equal("chief", RequestFrom(ExchangeId));
        Assert.Single(err.Split('\n'), static l => l.Contains("--from orchestrator recorded as chief", StringComparison.Ordinal));
    }

    /// <summary>Negative: a session that also holds orchestrator@tm (duty off, chief@ left draining) stays orchestrator with no note; a member is still refused.</summary>
    [Fact]
    public void NegativeFromOrchestratorIsNotRewrittenForAHolderOfTheOrchestratorBoxNorAcceptedFromAMember()
    {
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, "orchestrator@tm", "chief@tm");

        var (code, err) = RequestFromOrchestrator();

        Assert.True(code == 0, err);
        Assert.Equal("orchestrator", RequestFrom(ExchangeId));
        Assert.DoesNotContain("recorded as chief", err, StringComparison.Ordinal);

        AsMember();
        var (refused, why) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Make UI slick", "--id", "20261022-120077-mmmm", "--session", "s-impl", "--body-file", BodyFile("do it"));
        Assert.NotEqual(0, refused);
        Assert.Contains("not_your_session", why, StringComparison.Ordinal);
        Assert.DoesNotContain("recorded as chief", why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sub-orchestrator", true)]
    [InlineData("implementor", false)]
    public void ALaneLeadsRequestLinksItsItemAtDispatchAndNegativeAMembersIsRefused(string from, bool linked)
    {
        FakeRunner.RegisterSelf(_graph.Mailbox, "o", _teamFile, from + "@tm");
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "o@tm", [new PlanInput("given", "add", "Given"), new PlanInput("given", "next")]).Refused);

        var (code, err) = Run("new", "--type", "request", "--to", "implementor", "--from", from, "--team", "tm", "--slug", "s", "--title", "Make UI slick", "--item", "given", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("do it"));

        Assert.Equal(linked, code == 0);
        if (linked)
        {
            Assert.Contains(ExchangeId, Assert.Single(RunItems()).Refs ?? []);
        }
        else
        {
            Assert.Contains("--item is for a request from the Orchestrator or a lane lead", err, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NegativeAnAutoTrackedNoteRequestAddsNoItemAndPrintsNoHint()
    {
        AsOrchestrator();

        var (code, err) = OrchestratorRequest(ExchangeId, "s", "--reason", HierarchyModule.AutoTrackedNoteReason);

        Assert.True(code == 0, err);
        Assert.DoesNotContain("not on the checklist", err, StringComparison.Ordinal);
        Assert.Empty(RunItems());
    }

    [Fact]
    public void AfterItsRefMovesToARealItemTheRequestsDoneReplyMovesTheRealItemNotTheAutoOne()
    {
        OpenExchange();
        var auto = Assert.Single(RunItems()).Item;
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(ChecklistPool, "tm", "_run", "o@tm", [new PlanInput(auto, "drop", Note: "superseded by _run/real"), new PlanInput("real", "add", "Real"), new PlanInput("real", "start"), new PlanInput("real", "ref", Ref: ExchangeId)]).Refused);
        FileResponse("DONE s\n- built");
        AsOrchestrator();

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.DoesNotContain("several items", err, StringComparison.Ordinal);
        Assert.Equal("reported", StateOf(ChecklistPool, "real")); // spec board-derive B1: a DONE waits on the Orchestrator; a ship closes it
        Assert.Equal("dropped", StateOf(ChecklistPool, auto));
    }

    [Fact]
    public void NegativeResendingAnExistingRequestAddsNoSecondItem()
    {
        AsOrchestrator();
        var (first, firstErr) = OrchestratorRequest(ExchangeId);

        var (again, againErr) = OrchestratorRequest(ExchangeId);

        Assert.True(first == 0, firstErr);
        Assert.True(again == 0, againErr);
        Assert.DoesNotContain("not on the checklist", againErr, StringComparison.Ordinal);
        Assert.Single(RunItems());
    }

    [Fact]
    public void TheTopOrchestratorsAckOfAPassApprovesTheLinkedItemAndNegativeHoldLeavesIt()
    {
        OpenExchange(); // sent without --item: msg new adds and links a _run item for it
        var linked = Assert.Single(RunItems()).Item;
        FileResponse("VERDICT PASS s@abc1234");
        AsOrchestrator();

        var (held, heldErr) = Run("ack", ExchangeId, "--hold", "--session", "o");
        Assert.True(held == 0, heldErr);
        Assert.NotEqual("approved", StateOf(ChecklistPool, linked));

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.Equal("approved", StateOf(ChecklistPool, linked));
    }

    [Fact]
    public void NegativeTheTopOrchestratorsAckOfADoneResponseLeavesTheLinkedItemReported()
    {
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;
        FileResponse("DONE s\n- built");
        AsOrchestrator();

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.Equal("reported", StateOf(ChecklistPool, linked));
    }

    [Fact]
    public void ADoneIsReportedAReviewerRequestPutsItInReviewKeepingItsHolderAWithdrawnReviewReportsItAgainAndAPassApprovesIt()
    {
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;
        FileResponse("DONE s\n- built");
        Assert.Equal("reported", StateOf(ChecklistPool, linked));
        var holder = Assert.Single(RunItems()).Holder;
        void Review(string id)
        {
            AsOrchestrator();
            var (code, err) = Run("new", "--type", "request", "--to", "reviewer", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Review it", "--id", id, "--item", linked, "--session", "o", "--body-file", BodyFile("## [1] goal\n- review s\n"));
            Assert.True(code == 0, err);
        }

        string? Event(string kind, string id, string? text = null) => HierarchyModule.ChecklistOnEvent(
            _graph.Hierarchy.Progress, ChecklistPool, "tm", new ChecklistEvent(kind, "2030-01-01T00:00:00Z", id, "tm-reviewer") { Text = text, Role = "reviewer" }, "tm-reviewer@tm", null);

        Review("20261022-120001-rrrr");
        Assert.Equal("in_review", StateOf(ChecklistPool, linked));
        Assert.Equal(holder, Assert.Single(RunItems()).Holder);

        Assert.Null(Event(HierarchyModule.ChecklistEventWithdraw, "20261022-120001-rrrr"));
        Assert.Equal("reported", StateOf(ChecklistPool, linked));

        Review("20261022-120002-rrrr");
        Assert.Null(Event(HierarchyModule.ChecklistEventReply, "20261022-120002-rrrr", "VERDICT PASS s@abc1234"));
        Assert.Equal("approved", StateOf(ChecklistPool, linked));

        // a review of work that never reported DONE is in review, and reports nothing
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(ChecklistPool, "tm", "_run", "o@tm", [new PlanInput("solo", "add", "Solo")]).Refused);
        Assert.Null(HierarchyModule.ChecklistOnDispatch(progress, ChecklistPool, "tm", "solo", "tm-reviewer", "20261022-120003-rrrr", "orchestrator@tm", null, role: "reviewer"));
        var solo = Assert.Single(RunItems(), static i => i.Item == "solo");
        Assert.Equal("in_review", solo.State);
        Assert.False(solo.ReportedDone);
    }

    [Fact]
    public void AnAckOfADispatchedIdMovesTheItemTooAsAnAckByExchangeDoes()
    {
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;
        _graph.Hierarchy.Peers.AppendDispatchRecord("o", ExchangeId, "implementor");
        FileResponse("CHANGES REQUIRED: two findings");
        AsOrchestrator();

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.Equal("waiting_orch", StateOf(ChecklistPool, linked));
        Assert.Equal("CHANGES REQUIRED: two findings", Assert.Single(RunItems()).Note);
    }

    [Fact]
    public void AnAckOfAReportWithNoItemSaysSoInOneLineAndIsNotRefused()
    {
        AsOrchestrator();
        var (opened, openErr) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", HierarchyModule.PipelineAnchorSlug, "--title", "Fix test titles", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("## [1] goal\n- g\n## [5] acceptance\n- a\n"));
        Assert.True(opened == 0, openErr);
        FileResponse("DONE s\n- built");
        AsOrchestrator();

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.Single(err.Split('\n'), l => l.Contains("moved no checklist item", StringComparison.Ordinal));
    }

    [Fact]
    public void NegativeAnAckOfAStatusSaysNothingAboutAnItem()
    {
        AsOrchestrator();
        var (opened, openErr) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", HierarchyModule.PipelineAnchorSlug, "--title", "Fix test titles", "--id", ExchangeId, "--session", "o", "--body-file", BodyFile("## [1] goal\n- g\n## [5] acceptance\n- a\n"));
        Assert.True(opened == 0, openErr);
        FileResponse("STATUS half way");
        AsOrchestrator();

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.DoesNotContain("no checklist item", err, StringComparison.Ordinal);
    }

    [Fact]
    public void ALaterDispatchMovesAnItemBackFromAnyStateButDone()
    {
        const string item = "again";
        foreach (var (state, id) in new[] { ("review", "20261022-120101-aaaa"), ("wait-user", "20261022-120102-bbbb"), ("drop", "20261022-120103-cccc") })
        {
            AsOrchestrator();
            var result = _graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput(item + state, "add", "Again"), new PlanInput(item + state, state, Note: "why")], "o");
            Assert.Null(result.Refused);

            var (code, err) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Fix test titles", "--item", item + state, "--id", id, "--session", "o", "--body-file", BodyFile("## [1] goal\n- g\n## [5] acceptance\n- a\n"));

            Assert.True(code == 0, err);
            Assert.Equal("in_progress", StateOf(ChecklistPool, item + state));
        }

        _ = _graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput("closed", "add", "Closed"), new PlanInput("closed", "done")], "o");
        var (refused, why) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Fix test titles", "--item", "closed", "--id", "20261022-120104-dddd", "--session", "o", "--body-file", BodyFile("## [1] goal\n- g\n## [5] acceptance\n- a\n"));
        Assert.NotEqual(0, refused);
        Assert.Contains("item closed is done", why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "in_progress")]
    [InlineData(true, "waiting_orch")]
    public void AMsgCloseOfTheNewerOfTwoRequestsLeavesTheItemWhileTheOlderIsOpen(bool olderClosedFirst, string expected)
    {
        const string item = "twice";
        const string older = "20261206-120101-aaaa";
        const string newer = "20261206-120102-bbbb";
        AsOrchestrator();
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput(item, "add", "Twice")], "o").Refused);
        foreach (var id in new[] { older, newer })
        {
            var (opened, openErr) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Fix test titles", "--item", item, "--id", id, "--session", "o", "--body-file", BodyFile("## [1] goal\n- g\n## [5] acceptance\n- a\n"));
            Assert.True(opened == 0, openErr);
        }

        // negative: with the older request already closed, the close of the newer parks the item, as today
        if (olderClosedFirst)
        {
            var (o, oErr) = Run("close", older, "--reason", "superseded", "--session", "o");
            Assert.True(o == 0, oErr);
            Assert.Equal("in_progress", StateOf(ChecklistPool, item));
        }

        var (code, err) = Run("close", newer, "--reason", "superseded", "--session", "o");

        Assert.True(code == 0, err);
        Assert.Equal(expected, StateOf(ChecklistPool, item));
    }

    private const string StepShip = "0123456789abcdef0123456789abcdef01234567";

    /// <summary>b525: item <c>step</c> dispatched under slug s, then closed by <c>checklist ship</c>.</summary>
    private void ShipClosedStep()
    {
        AsOrchestrator();
        _ = LinkItem("step", "20261113-100000-aaaa", "tm-implementor");
        var (moved, _, _, refused) = HierarchyModule.ChecklistOnShip(_graph.Hierarchy.Progress, ChecklistPool, "tm", StepShip, false, DateTimeOffset.Parse("2026-11-13T10:30:00Z", CultureInfo.InvariantCulture), "orchestrator@tm", "o", static _ => "s", static (_, _) => true);
        Assert.Null(refused);
        Assert.Equal(["_run/step"], moved);
    }

    /// <summary>b471: a ship closes the backlog row of the last open item it closed, as the release watch does; not while a sibling under the row is open.</summary>
    [Fact]
    public void AShipClosesTheBacklogRowOfItsLastOpenItemAndNegativeNotWhileASiblingIsOpen()
    {
        AsOrchestrator();
        var progress = _graph.Hierarchy.Progress;
        var closed = new List<string>();
        (IReadOnlyList<string> Items, IReadOnlyList<string> Skipped, IReadOnlyList<string> Unshipped, string? Refused) Ship() => HierarchyModule.ChecklistOnShip(
            progress, ChecklistPool, "tm", StepShip, false, DateTimeOffset.Parse("2026-11-13T10:30:00Z", CultureInfo.InvariantCulture), "orchestrator@tm", "o",
            static _ => "s", static (_, _) => true, (row, sha) => closed.Add(row + " " + sha));

        _ = LinkItem("step", "20261113-100000-aaaa", "tm-implementor");
        Parented("step", "b7");
        Assert.Null(progress.RecordChecklist(ChecklistPool, "tm", "_run", "o@tm", [new PlanInput("sibling", "add", "Sibling"), new PlanInput("sibling", "next")]).Refused);
        Parented("sibling", "b7");
        Assert.Equal(["_run/step"], Ship().Items);
        Assert.Empty(closed);

        _ = LinkItem("alone", "20261113-100001-bbbb", "tm-implementor");
        Parented("alone", "b8");
        Assert.Equal(["_run/alone"], Ship().Items);
        Assert.Equal(["b8 " + StepShip], closed);
    }

    private (int Exit, string Err) NextStep(string item, string id) =>
        Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Next step", "--item", item, "--id", id, "--session", "o", "--body-file", BodyFile("## [1] goal\n- g\n## [5] acceptance\n- a\n"));

    [Fact]
    public void NegativeAShipClosedItemWithNoNewRequestStaysDone()
    {
        ShipClosedStep();

        Assert.Equal("done", StateOf(ChecklistPool, "step"));
    }

    [Fact]
    public void ANewRequestForAShipClosedItemReopensItDispatchedWithANoteAndWritesTheRequest()
    {
        ShipClosedStep();
        const string id = "20261113-110000-bbbb";

        var (code, err) = NextStep("step", id);

        Assert.True(code == 0, err);
        var step = RunItems().Single(i => i.Item == "step");
        Assert.Equal("in_progress", step.State);
        Assert.Equal($"reopened by request {id} after ship {StepShip[..8]}", step.Note);
        Assert.Contains(id, step.Refs ?? []);
    }

    /// <summary>ah2-1511: an item a reviewer's PASS reply closed takes a follow-up request; the negative is the explicit-done refusal below.</summary>
    [Fact]
    public void ANewRequestForAnItemClosedByAReviewerPassReopensItDispatched()
    {
        AsOrchestrator();
        const string review = "20261113-100000-aaaa", id = "20261113-110002-dddd";
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput("passed", "add", "Passed"), new PlanInput("passed", "done", Note: "verdict PASS") { Cause = new PlanCause(HierarchyModule.ChecklistEventReply, review, "2026-11-13T10:30:00Z") }], "o").Refused);

        var (code, err) = NextStep("passed", id);

        Assert.True(code == 0, err);
        var item = RunItems().Single(i => i.Item == "passed");
        Assert.Equal("in_progress", item.State);
        Assert.Equal($"reopened by request {id} after reply {review}", item.Note);
        Assert.Contains(id, item.Refs ?? []);
    }

    [Fact]
    public void NegativeANewRequestForAnItemClosedByChecklistDoneIsRefusedAsToday()
    {
        AsOrchestrator();
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput("handdone", "add", "Hand done"), new PlanInput("handdone", "done") { Cause = HierarchyModule.ChecklistManualCause(DateTimeOffset.Parse("2026-11-13T10:30:00Z", CultureInfo.InvariantCulture)) }], "o").Refused);

        var (code, err) = NextStep("handdone", "20261113-110001-cccc");

        Assert.NotEqual(0, code);
        Assert.Contains("item handdone is done", err, StringComparison.Ordinal);
        Assert.Equal("done", StateOf(ChecklistPool, "handdone"));
    }

    private static readonly string[] Identity = ["-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false"];

    private static string InRepo(string repo, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in Identity.Concat(args))
        {
            start.ArgumentList.Add(a);
        }

        using var git = System.Diagnostics.Process.Start(start)!;
        var stderr = git.StandardError.ReadToEndAsync();
        var output = git.StandardOutput.ReadToEnd().Trim();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, string.Join(' ', args) + ": " + stderr.Result);
        return output;
    }

    private static string? Quiet(string repo, string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        using var git = System.Diagnostics.Process.Start(start)!;
        _ = git.StandardError.ReadToEndAsync();
        var output = git.StandardOutput.ReadToEnd().Trim();
        git.WaitForExit();
        return git.ExitCode == 0 ? output : null;
    }

    /// <summary>A repo with a release ref at a first commit <c>A</c>: one tick of the watch at the returned callback closes items, and rows the backlog closes land in the list.</summary>
    private (string A, string B, Action<string> ShipTo, List<(string Row, string Sha)> Closed) BacklogShip(string name)
    {
        const string release = "refs/remotes/origin/ah/release-x";
        var repo = Path.Combine(_sandbox.Root, name);
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "trunk");
        string Commit(string message)
        {
            _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", message);
            return InRepo(repo, "rev-parse", "HEAD");
        }

        var a = Commit("a");
        var b = Commit("b");
        var closed = new List<(string, string)>();
        void ShipTo(string sha)
        {
            _ = InRepo(repo, "update-ref", release, sha);
            ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm", "other"], args => Quiet(repo, args), static _ => null, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static (_, problem) => Assert.Null(problem), (row, sha) => closed.Add((row, sha)));
        }

        return (a, b, ShipTo, closed);
    }

    private void Parented(string item, string parent, string team = "tm") =>
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, team, "_run", "orchestrator@" + team, [new PlanInput(item, "parent") { Parent = parent }], "o").Refused);

    [Fact]
    public void AShipThatClosesTheLastOpenItemOfAParentClosesTheBacklogRowWithThatCommit()
    {
        var (a, b, shipTo, closed) = BacklogShip("backlog-last");
        shipTo(a);
        ReportedItem("first", b, a, "ah/first");
        ReportedItem("second", b, a, "ah/second");
        Parented("first", "b96");
        Parented("second", "b96");

        shipTo(b);

        Assert.Equal(("b96", b), Assert.Single(closed));
    }

    /// <summary>A repo with a release ref seen at its first commit, and a commit per message on top of it; the returned callback ships them all.</summary>
    private (List<string> Shas, Action Ship, List<(string Row, string Sha)> Closed) CommitsAfterBaseline(string name, params string[] messages)
    {
        var (a, _, shipTo, closed) = BacklogShip(name);
        shipTo(a);
        var repo = Path.Combine(_sandbox.Root, name);
        var shas = new List<string>();
        foreach (var message in messages)
        {
            _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", message);
            shas.Add(InRepo(repo, "rev-parse", "HEAD"));
        }

        return (shas, () => shipTo(shas[^1]), closed);
    }

    [Fact]
    public void AShipClosesTheBacklogRowsItsCommitsNameWithTheCommitThatNamedThem()
    {
        var (shas, ship, closed) = CommitsAfterBaseline("backlog-named", "fix one (b96)", "plain work", "fix two (b97, #376)");

        ship();

        Assert.Equal([("b97", shas[2]), ("b96", shas[0])], closed);
    }

    [Theory]
    [InlineData("ship batch b6-b13")]
    [InlineData("(b6-b13)")]
    [InlineData("b96 is mentioned here")]
    [InlineData("mentions (b96) in the middle")]
    [InlineData("work (part of b96)")]
    [InlineData("Revert \"fix (b96)\"")]
    [InlineData("build (b96x)")]
    public void NegativeACommitThatDoesNotEndByNamingARowClosesNone(string subject)
    {
        var (_, ship, closed) = CommitsAfterBaseline("backlog-unnamed", subject);

        ship();

        Assert.Empty(closed);
    }

    [Fact]
    public void NegativeAFirstSightClosesNoRowItsHistoryNames()
    {
        var (_, _, shipTo, closed) = BacklogShip("backlog-history");
        var repo = Path.Combine(_sandbox.Root, "backlog-history");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "old work (b96)");

        shipTo(InRepo(repo, "rev-parse", "HEAD"));

        Assert.Empty(closed);
    }

    [Fact]
    public void NegativeACommitNotYetOnTheReleaseRefClosesNoRow()
    {
        var (a, b, shipTo, closed) = BacklogShip("backlog-unshipped");
        shipTo(a);
        var repo = Path.Combine(_sandbox.Root, "backlog-unshipped");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "later work (b96)");

        shipTo(b);

        Assert.Empty(closed);
    }

    [Fact]
    public void AFirstSightThatClosesTheLastItemClosesTheBacklogRowToo()
    {
        var (_, b, shipTo, closed) = BacklogShip("backlog-first");
        ReportedItem("first", b, "0000000", "ah/first");
        Parented("first", "b96");

        shipTo(b);

        Assert.Equal(("b96", b), Assert.Single(closed));
    }

    [Fact]
    public void NegativeAParentWithAnotherOpenItemDoesNotClose()
    {
        var (a, b, shipTo, closed) = BacklogShip("backlog-open");
        shipTo(a);
        ReportedItem("first", b, a, "ah/first");
        ReportedItem("held", a, a, "ah/held");
        ReportedItem("elsewhere", a, a, "ah/elsewhere", team: "other");
        Parented("first", "b96");
        Parented("held", "b96");
        Parented("elsewhere", "b96", team: "other");

        shipTo(b);

        Assert.Equal("done", StateOf(ChecklistPool, "first"));
        Assert.Empty(closed);
    }

    [Fact]
    public void NegativeAnOpenItemOfTheParentInAnotherTeamHoldsItOpen()
    {
        var (a, b, shipTo, closed) = BacklogShip("backlog-team");
        shipTo(a);
        ReportedItem("first", b, a, "ah/first");
        ReportedItem("elsewhere", a, a, "ah/elsewhere", team: "other");
        Parented("first", "b96");
        Parented("elsewhere", "b96", team: "other");

        shipTo(b);

        Assert.Empty(closed);
    }

    [Fact]
    public void NegativeAParentlessItemClosesNoBacklogRow()
    {
        var (a, b, shipTo, closed) = BacklogShip("backlog-none");
        shipTo(a);
        ReportedItem("first", b, a, "ah/first");

        shipTo(b);

        Assert.Equal("done", StateOf(ChecklistPool, "first"));
        Assert.Empty(closed);
    }

    [Fact]
    public void NegativeAParentWhoseItemsADifferentShipClosedDoesNotCloseOnALaterShip()
    {
        var (a, b, shipTo, closed) = BacklogShip("backlog-later");
        shipTo(a);
        ReportedItem("first", a, a, "ah/first");
        Parented("first", "b96");
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput("first", "done")], "o").Refused);

        shipTo(b);

        Assert.Empty(closed);
    }

    [Fact]
    public void NegativeAFirstSightOfAnItemWhoseShaIsNotInTheTipClosesNothing()
    {
        var (a, b, shipTo, closed) = BacklogShip("first-rollback");
        ReportedItem("rolled", b, "0000000", "ah/rolled");
        Parented("rolled", "b96");

        shipTo(a);

        Assert.Equal("in_review", StateOf(ChecklistPool, "rolled"));
        Assert.Empty(closed);
    }

    private void ReportedItem(string item, string reported, string baseSha, string branch, string team = "tm")
    {
        var refused = _graph.Hierarchy.Progress.RecordChecklist(
            ChecklistPool, team, "_run", "orchestrator@" + team,
            [new PlanInput(item, "add", item), new PlanInput(item, "start"), new PlanInput(item, "ref", Ref: "20261022-110000-" + item) { Base = baseSha }, new PlanInput(item, "review", Commits: [reported], Branch: branch)],
            "o").Refused;
        Assert.Null(refused);
    }

    [Fact]
    public void TheDaemonSeesTheReleaseRefMoveAndClosesByAncestryWithNoCommandRun()
    {
        const string release = "refs/remotes/origin/ah/release-x";
        var repo = Path.Combine(_sandbox.Root, "repo");
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "trunk");
        string Commit(string message)
        {
            _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", message);
            return InRepo(repo, "rev-parse", "HEAD");
        }

        var start = Commit("start");
        void Tick() => ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm"], args => Quiet(repo, args), static _ => null, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static (_, problem) => Assert.Null(problem));

        // a first sighting is a baseline: it closes a reviewed item its tip holds, and nothing else
        _ = InRepo(repo, "switch", "-q", "-c", "ah/old");
        var old = Commit("old");
        _ = InRepo(repo, "update-ref", release, old);
        ReportedItem("nothing", start, start, "ah/empty");
        ReportedItem("cutover", old, start, "ah/old");
        ReportedItem("redispatched", old, start, "ah/old");
        _ = _graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput("redispatched", "start")], "o");
        Tick();
        Assert.Equal("done", StateOf(ChecklistPool, "cutover"));
        Assert.Equal("in_review", StateOf(ChecklistPool, "nothing"));
        Assert.Equal("in_progress", StateOf(ChecklistPool, "redispatched"));
        Assert.Empty(_graph.Hierarchy.Progress.ReadLedger(ChecklistPool, "tm"));
        ReportedItem("already", old, start, "ah/old");

        // the work reaches the release through a ship branch of another name, with fix commits on top
        _ = InRepo(repo, "switch", "-q", "-c", "ah/feat", "trunk");
        var feat = Commit("feat");
        _ = InRepo(repo, "switch", "-q", "-c", "ah/unshipped", "trunk");
        var unshipped = Commit("unshipped");
        _ = InRepo(repo, "switch", "-q", "-c", "ah/ship/some-other-name", old);
        _ = InRepo(repo, "merge", "-q", "--no-ff", "-m", "ship", feat);
        var tip = Commit("fix on top");
        ReportedItem("shipped", feat, start, "ah/feat");
        ReportedItem("open", unshipped, start, "ah/unshipped");
        ReportedItem("rework", feat, start, "ah/feat");
        _ = _graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput("rework", "start")], "o");

        // not a release ref: moving it is no ship
        _ = InRepo(repo, "update-ref", "refs/remotes/origin/ah/feature", tip);
        Tick();
        Assert.Equal("in_review", StateOf(ChecklistPool, "shipped"));

        _ = InRepo(repo, "update-ref", release, tip);
        Tick();
        Tick();

        Assert.Equal("done", StateOf(ChecklistPool, "shipped"));
        Assert.Equal("in_review", StateOf(ChecklistPool, "already"));
        Assert.Equal("in_review", StateOf(ChecklistPool, "open"));
        Assert.Equal("in_review", StateOf(ChecklistPool, "nothing"));
        Assert.Equal("in_progress", StateOf(ChecklistPool, "rework"));
        var ship = Assert.Single(_graph.Hierarchy.Progress.ReadLedger(ChecklistPool, "tm"), r => r.Member("kind")?.AsString() == "ship");
        Assert.Equal(tip, ship.Member("sha")?.AsString());
        Assert.Equal("ah/release-x", ship.Member("ref")?.AsString());
        Assert.Equal(new[] { feat }, RunItems().Single(i => i.Item == "shipped").Commits);

        // a rollback carries nothing, though the new tip contains the reported sha
        ReportedItem("rolled", old, start, "ah/old");
        _ = InRepo(repo, "update-ref", release, old);
        Tick();
        Assert.Equal("in_review", StateOf(ChecklistPool, "rolled"));
    }

    /// <summary>Progress that refuses one method while <see cref="Refusal"/> is set, and otherwise is the real one.</summary>
    public class RefusingProgress : System.Reflection.DispatchProxy
    {
        internal IHierarchyProgress Inner { get; set; } = null!;

        internal string Method { get; set; } = string.Empty;

        internal object? Refusal { get; set; }

        internal Func<object?[], bool> When { get; set; } = static _ => true;

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == Method && Refusal is { } refusal && When(args!) ? refusal : targetMethod.Invoke(Inner, args);
    }

    [Theory]
    [InlineData("AppendLedger")]
    [InlineData("RecordChecklist")]
    public void ARefusedWriteLeavesTheRefUnseenWithALogAndTheNextTickClosesTheItem(string method)
    {
        var repo = Path.Combine(_sandbox.Root, "repo");
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "trunk");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "start");
        var start = InRepo(repo, "rev-parse", "HEAD");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "work");
        var work = InRepo(repo, "rev-parse", "HEAD");
        ReportedItem("x", work, start, "ah/x");
        var progress = System.Reflection.DispatchProxy.Create<IHierarchyProgress, RefusingProgress>();
        var proxy = (RefusingProgress)(object)progress;
        proxy.Inner = _graph.Hierarchy.Progress;
        proxy.Method = method;
        proxy.Refusal = method == "AppendLedger" ? new LedgerAppend(false, false, "disk full") : new PlanWriteResult(false, 0, "disk full", null);
        var seen = new Dictionary<string, string>(StringComparer.Ordinal) { ["tm ah/release-x"] = start };
        var tips = new Dictionary<string, string>(StringComparer.Ordinal) { ["ah/release-x"] = work };
        var lines = new List<string>();
        var report = ReleaseWatch.LogChanges(new Dictionary<string, string>(StringComparer.Ordinal), lines.Add);
        bool Tick() => HierarchyModule.ChecklistOnReleaseTips(
            progress, ChecklistPool, ["tm"], tips, seen, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static _ => null, (rev, commit) => Quiet(repo, ["merge-base", "--is-ancestor", rev, commit]) is not null, report);

        Assert.False(Tick());
        Assert.False(Tick());
        Assert.Equal(start, seen["tm ah/release-x"]);
        Assert.Contains("disk full", Assert.Single(lines), StringComparison.Ordinal);
        Assert.Equal("in_review", StateOf(ChecklistPool, "x"));

        proxy.Refusal = null;
        Assert.True(Tick());
        Assert.Equal(work, seen["tm ah/release-x"]);
        Assert.Single(lines);
        Assert.Equal("done", StateOf(ChecklistPool, "x"));
        Assert.Single(_graph.Hierarchy.Progress.ReadLedger(ChecklistPool, "tm"), r => r.Member("kind")?.AsString() == "ship");
    }

    /// <summary>A repo with a start commit and a work commit, and the refusing progress over the real one.</summary>
    private (string Repo, string Start, string Work, IHierarchyProgress Progress, RefusingProgress Proxy) RefusalRig()
    {
        var repo = Path.Combine(_sandbox.Root, "repo");
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "trunk");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "start");
        var start = InRepo(repo, "rev-parse", "HEAD");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "work");
        var progress = System.Reflection.DispatchProxy.Create<IHierarchyProgress, RefusingProgress>();
        var proxy = (RefusingProgress)(object)progress;
        proxy.Inner = _graph.Hierarchy.Progress;
        return (repo, start, InRepo(repo, "rev-parse", "HEAD"), progress, proxy);
    }

    [Fact]
    public void OneTeamsRefusalDoesNotFreezeAnothersPriorTipAndNegativeTheRefusedTeamKeepsItsOwn()
    {
        var (repo, start, work, progress, proxy) = RefusalRig();
        ReportedItem("a", work, start, "ah/a", team: "ta");
        ReportedItem("b", work, start, "ah/b", team: "tb");
        proxy.Method = "AppendLedger";
        proxy.Refusal = new LedgerAppend(false, false, "disk full");
        proxy.When = static args => (string?)args[1] == "ta";
        var seen = new Dictionary<string, string>(StringComparer.Ordinal) { ["ta ah/release-x"] = start, ["tb ah/release-x"] = start };
        var heard = new List<(string Key, string? Problem)>();

        var changed = HierarchyModule.ChecklistOnReleaseTips(
            progress, ChecklistPool, ["ta", "tb"], new Dictionary<string, string>(StringComparer.Ordinal) { ["ah/release-x"] = work }, seen,
            DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static _ => null, (rev, commit) => Quiet(repo, ["merge-base", "--is-ancestor", rev, commit]) is not null, (key, problem) => heard.Add((key, problem)));

        Assert.True(changed);
        Assert.Equal(start, seen["ta ah/release-x"]);
        Assert.Equal(work, seen["tb ah/release-x"]);
        Assert.Equal([("ta ah/release-x", "disk full"), ("tb ah/release-x", null)], heard);
        Assert.Equal("done", _graph.Hierarchy.Progress.ReadPlan(ChecklistPool, "tb", "_run")!.Items.Single(i => i.Item == "b").State);
        Assert.Equal("in_review", _graph.Hierarchy.Progress.ReadPlan(ChecklistPool, "ta", "_run")!.Items.Single(i => i.Item == "a").State);
    }

    [Fact]
    public void ChecklistIsLinkedAnswersForTheItemOrItsRefAndNegativeNotForARequestOnNoItem()
    {
        var (_, start, work, _, _) = RefusalRig();
        ReportedItem("x", work, start, "ah/x");

        Assert.True(HierarchyModule.ChecklistIsLinked(_graph.Hierarchy.Progress, ChecklistPool, "tm", "20261022-110000-x", "x"));
        Assert.True(HierarchyModule.ChecklistIsLinked(_graph.Hierarchy.Progress, ChecklistPool, "tm", "20261022-110000-x", null));
        Assert.False(HierarchyModule.ChecklistIsLinked(_graph.Hierarchy.Progress, ChecklistPool, "tm", "20261022-110000-none", null));
    }

    [Fact]
    public void AnUnreadablePriorTipClosesNothingAndNegativeTheBaselineStillAdvances()
    {
        var (repo, start, work, _, _) = RefusalRig();
        ReportedItem("x", work, start, "ah/x");
        const string gone = "0123456789012345678901234567890123456789";
        var seen = new Dictionary<string, string>(StringComparer.Ordinal) { ["tm ah/release-x"] = gone };

        _ = HierarchyModule.ChecklistOnReleaseTips(
            _graph.Hierarchy.Progress, ChecklistPool, ["tm"], new Dictionary<string, string>(StringComparer.Ordinal) { ["ah/release-x"] = work }, seen,
            DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static _ => null, (rev, commit) => Quiet(repo, ["merge-base", "--is-ancestor", rev, commit]) is not null, static (_, problem) => Assert.Null(problem));

        Assert.Equal("in_review", StateOf(ChecklistPool, "x"));
        Assert.Equal(work, seen["tm ah/release-x"]);
    }

    [Fact]
    public void ARefusedItemDoesNotStopTheOtherItemsOfTheSameMoveAndNegativeItStaysToRetry()
    {
        var (repo, start, work, progress, proxy) = RefusalRig();
        ReportedItem("x", work, start, "ah/x");
        ReportedItem("y", work, start, "ah/y");
        proxy.Method = "RecordChecklist";
        proxy.Refusal = new PlanWriteResult(false, 0, "disk full", null);
        proxy.When = static args => ((IEnumerable<PlanInput>)args[4]!).Any(static input => input.Item == "x");
        var seen = new Dictionary<string, string>(StringComparer.Ordinal) { ["tm ah/release-x"] = start };
        var heard = new List<string?>();

        _ = HierarchyModule.ChecklistOnReleaseTips(
            progress, ChecklistPool, ["tm"], new Dictionary<string, string>(StringComparer.Ordinal) { ["ah/release-x"] = work }, seen,
            DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static _ => null, (rev, commit) => Quiet(repo, ["merge-base", "--is-ancestor", rev, commit]) is not null, (_, problem) => heard.Add(problem));

        Assert.Equal("done", StateOf(ChecklistPool, "y"));
        Assert.Equal("in_review", StateOf(ChecklistPool, "x"));
        Assert.Equal(start, seen["tm ah/release-x"]);
        Assert.Equal(["disk full"], heard);
    }

    [Fact]
    public void ARefusalLogsOncePerChangeOfTextAndNegativeASuccessClearsIt()
    {
        var last = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = new List<string>();
        var report = ReleaseWatch.LogChanges(last, lines.Add);

        report("a", "disk full");
        report("a", "disk full");
        report("a", "no space");
        report("a", "disk full");
        report("b", "disk full");
        report("a", null);
        Assert.False(last.ContainsKey("a"));
        report("a", "disk full");

        Assert.Equal(["a: disk full", "a: no space", "a: disk full", "b: disk full", "a: disk full"], lines);
    }

    [Fact]
    public void TheSeenFileKeepsEachTeamsTipAndNegativeAnOlderLineIsABaselineNotAMove()
    {
        const string release = "refs/remotes/origin/ah/release-x";
        var (repo, start, work, _, _) = RefusalRig();
        _ = InRepo(repo, "update-ref", release, work);
        ReportedItem("x", work, start, "ah/x");
        var file = Path.Combine(ChecklistPool, "release-watch.seen");
        File.WriteAllLines(file, ["ah/release-x " + start]);

        ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm"], args => Quiet(repo, args), static _ => null, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static (_, problem) => Assert.Null(problem));

        // a dropped line is a first sight: no ship row, and a reviewed item the tip holds closes
        Assert.Equal("done", StateOf(ChecklistPool, "x"));
        Assert.DoesNotContain(_graph.Hierarchy.Progress.ReadLedger(ChecklistPool, "tm"), static r => r.Member("kind")?.AsString() == "ship");
        // b435: the tips go to the state database; the old file is read only while the database holds none, and never written
        Assert.Equal("tm ah/release-x " + work, _graph.Hierarchy.Progress.ReleaseSeen(ChecklistPool));
        Assert.Equal(["ah/release-x " + start], File.ReadAllLines(file));
        File.WriteAllLines(file, ["tm ah/release-x " + start]);
        ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm"], args => Quiet(repo, args), static _ => null, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static (_, problem) => Assert.Null(problem));
        Assert.DoesNotContain(_graph.Hierarchy.Progress.ReadLedger(ChecklistPool, "tm"), static r => r.Member("kind")?.AsString() == "ship");
    }

    [Fact]
    public void AnUnreadableDatabaseSkipsTheTickAndNegativeNeverFallsBackToTheOldSeenFile()
    {
        const string release = "refs/remotes/origin/ah/release-x";
        var (repo, start, work, _, _) = RefusalRig();
        _ = InRepo(repo, "update-ref", release, work);
        ReportedItem("x", work, start, "ah/x");
        void Tick() => ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm"], args => Quiet(repo, args), static _ => null, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static (_, problem) => Assert.Null(problem));
        Tick();
        var file = Path.Combine(ChecklistPool, "release-watch.seen");
        File.WriteAllLines(file, ["tm ah/release-x " + start]);
        var db = Path.Combine(_sandbox.AhHome, "state", "ah.db");
        var mode = File.GetUnixFileMode(db);
        File.SetUnixFileMode(db, UnixFileMode.None);
        try
        {
            // b439: the stale file would read as a move from start to work; an unreadable database is an error, never "no tips yet"
            Assert.ThrowsAny<Exception>(() => _graph.Hierarchy.Progress.ReleaseSeen(ChecklistPool));
            Assert.ThrowsAny<Exception>(Tick);
        }
        finally
        {
            File.SetUnixFileMode(db, mode);
        }

        Assert.DoesNotContain(_graph.Hierarchy.Progress.ReadLedger(ChecklistPool, "tm"), static r => r.Member("kind")?.AsString() == "ship");
        Assert.Equal("tm ah/release-x " + work, _graph.Hierarchy.Progress.ReleaseSeen(ChecklistPool));
    }

    [Theory]
    [InlineData("STATUS still going", false)]
    [InlineData("DONE s\n- built", false)]
    [InlineData("VERDICT PASS s@abc1234", true)]
    public void NegativeNoMemberReplyMovesAnItemWaitingOnTheUser(string text, bool reviewer)
    {
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;
        Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput(linked, "wait-user", Note: "Which?")], "o").Refused);

        var problem = HierarchyModule.ChecklistOnMemberReply(_graph.Hierarchy.Progress, ChecklistPool, "tm", ExchangeId, linked, "m", reviewer ? "reviewer" : "implementor", text, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), "s", static _ => "s");

        Assert.Null(problem);
        Assert.Equal("waiting_user", StateOf(ChecklistPool, linked));
    }

    [Fact]
    public void AnItemWithNoReportedShaClosesWhenTheMoveCarriesItsBranchAndNegativeAnEmptyBranchDoesNot()
    {
        const string release = "refs/remotes/origin/ah/release-x";
        var repo = Path.Combine(_sandbox.Root, "repo");
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "trunk");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "start");
        var start = InRepo(repo, "rev-parse", "HEAD");
        _ = InRepo(repo, "update-ref", release, start);
        void Tick() => ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm"], args => Quiet(repo, args), static id => id[^1..], DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static (_, problem) => Assert.Null(problem));
        void Item(string item, string slug, params PlanInput[] more) =>
            Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput(item, "add", item), new PlanInput(item, "start"), new PlanInput(item, "ref", Ref: "20261022-110000-" + slug), .. more], "o").Refused);
        Tick();

        _ = InRepo(repo, "branch", "ah/e", start);
        Item("empty", "e");
        _ = InRepo(repo, "switch", "-q", "-c", "ah/z");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "z work");
        Item("landed", "z");
        Item("reported", "z", new PlanInput("reported", "review"));
        Item("elsewhere", "w");
        _ = InRepo(repo, "update-ref", release, InRepo(repo, "rev-parse", "HEAD"));
        Tick();

        Assert.Equal("in_progress", StateOf(ChecklistPool, "empty"));
        Assert.Equal("done", StateOf(ChecklistPool, "landed"));
        Assert.Equal("done", StateOf(ChecklistPool, "reported"));
        Assert.Equal("in_progress", StateOf(ChecklistPool, "elsewhere"));
    }

    [Fact]
    public void AShipCarryingTheCommitABranchWasCutFromLeavesItsItemOpenAndNegativeABranchWithItsOwnCommitCloses()
    {
        const string release = "refs/remotes/origin/ah/release-x";
        var repo = Path.Combine(_sandbox.Root, "repo");
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "trunk");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "start");
        var start = InRepo(repo, "rev-parse", "HEAD");
        _ = InRepo(repo, "update-ref", release, start);
        void Tick() => ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm"], args => Quiet(repo, args), static id => id[^1..], DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), static (_, problem) => Assert.Null(problem));
        void Item(string item, string slug, string baseSha) =>
            Assert.Null(_graph.Hierarchy.Progress.RecordChecklist(ChecklistPool, "tm", "_run", "orchestrator@tm", [new PlanInput(item, "add", item), new PlanInput(item, "start"), new PlanInput(item, "ref", Ref: "20261022-110000-" + slug) { Base = baseSha }], "o").Refused);
        Tick();

        // the ship commit exists before the release ref moves: a branch is cut from it, and its member has not committed yet
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "ship merge");
        var ship = InRepo(repo, "rev-parse", "HEAD");
        _ = InRepo(repo, "branch", "ah/c", ship);
        Item("cut", "c", ship);
        _ = InRepo(repo, "switch", "-q", "-c", "ah/m", start);
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "m work");
        var work = InRepo(repo, "rev-parse", "HEAD");
        Item("moved", "m", start);
        _ = InRepo(repo, "switch", "-q", "trunk");
        _ = InRepo(repo, "merge", "-q", "--no-edit", work);
        _ = InRepo(repo, "update-ref", release, InRepo(repo, "rev-parse", "HEAD"));
        Tick();

        Assert.Equal("in_progress", StateOf(ChecklistPool, "cut"));
        Assert.Equal("done", StateOf(ChecklistPool, "moved"));
    }

    /// <summary>A repository at the sandbox root that ignores the sandbox's own files, so its tree is clean. Returns the first commit.</summary>
    private string CleanRepo()
    {
        ((FakeRunner)_graph.Runner).GitPassthrough = PlatformModule.CreateProcessRunner();
        _ = InRepo(_sandbox.Root, "init", "-q", "-b", "trunk");
        File.WriteAllText(Path.Combine(_sandbox.Root, ".git", "info", "exclude"), "*\n");
        _ = InRepo(_sandbox.Root, "commit", "-q", "--allow-empty", "-m", "start");
        return InRepo(_sandbox.Root, "rev-parse", "HEAD");
    }

    [Fact]
    public void ARealDoneReportFromACleanTreeRecordsHeadAndNotItsBranchAndItsAckLeavesItInReview()
    {
        var start = CleanRepo();
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;
        _ = InRepo(_sandbox.Root, "commit", "-q", "--allow-empty", "-m", "work");

        FileResponse("DONE s\n- built");
        var item = Assert.Single(RunItems());
        Assert.Equal(new[] { InRepo(_sandbox.Root, "rev-parse", "HEAD") }, item.Commits);
        Assert.Null(item.Branch);
        Assert.Equal(start, item.Base);
        AsOrchestrator();

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.Equal("reported", StateOf(ChecklistPool, linked));
    }

    /// <summary>
    /// b830: the work reached the release ref before its report, so no later move of the ref carries it; the ack closes it, and nothing short of an accepted, shipped report does.
    /// b831: nor does a shipped HEAD that was not given with <c>--sha</c> and is not on the item's own branch; <c>checklist ship</c> still closes that item.
    /// </summary>
    [Theory]
    [InlineData("shipped", "DONE s\n- built", "done")]
    [InlineData("shipped-filled", "DONE s\n- built", "done")]
    [InlineData("shipped-own-branch", "DONE s\n- built", "done")]
    [InlineData("shipped-stream-branch", "DONE s\n- built", "done")]
    [InlineData("shipped-golden-branch", "DONE s\n- built", "reported")]
    [InlineData("shipped-head-only", "DONE s\n- built", "reported")]
    [InlineData("local-main-only", "DONE s\n- built", "reported")]
    [InlineData("side-branch", "DONE s\n- built", "reported")]
    [InlineData("git-cannot-answer", "DONE s\n- built", "reported")]
    [InlineData("shipped", "BLOCKED s: needs a decision", "waiting_orch")]
    [InlineData("shipped", "PARTIAL s: one of two", "waiting_orch")]
    [InlineData("in-review", "DONE s\n- built", "in_review")]
    public void AnAckClosesAReportedItemWhoseWorkAlreadyShippedAndNegativeNoOther(string where, string report, string state)
    {
        const string release = "refs/remotes/origin/main";
        var start = CleanRepo();
        _ = InRepo(_sandbox.Root, "update-ref", release, start);
        _ = InRepo(_sandbox.Root, "symbolic-ref", "refs/remotes/origin/HEAD", release);
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;
        var branch = where switch { "side-branch" => "ah/side", "shipped-own-branch" => "ah/s", "shipped-stream-branch" => "topic", "shipped-golden-branch" => "main", _ => null };
        if (branch is not null)
        {
            _ = InRepo(_sandbox.Root, "switch", "-q", "-c", branch);
        }

        if (where is "shipped-stream-branch" or "shipped-golden-branch")
        {
            // the item's stream records the branch; one that is golden's own is nobody's
            var team = _graph.Roster.ReadTeamFileAt(_teamFile).AsObject().Clone();
            team["streams"] = new JsonObject { ["_run"] = new JsonObject { ["state"] = "open", ["branch"] = branch! } };
            TestPlant.Team(_graph.Roster, _graph.Writer, _teamFile, JsonText.Stringify(team, 0));
        }

        _ = InRepo(_sandbox.Root, "commit", "-q", "--allow-empty", "-m", "work");
        var work = InRepo(_sandbox.Root, "rev-parse", "HEAD");
        void Tick() => ReleaseWatch.Tick(_graph.Hierarchy.Progress, ChecklistPool, ["tm"], args => Quiet(_sandbox.Root, args), static _ => null, DateTimeOffset.UtcNow, static (_, problem) => Assert.Null(problem));
        Tick();
        if (where.StartsWith("shipped", StringComparison.Ordinal) || where == "in-review")
        {
            _ = InRepo(_sandbox.Root, "update-ref", release, work);
            Tick();
        }

        if (where == "shipped-filled")
        {
            AsMember();
            var (filled, fillErr) = Run("fill", "--id", ExchangeId, "--from", "implementor", "--session", "s-impl", "--sha", work[..10], "--body-file", BodyFile(report));
            Assert.True(filled == 0, fillErr);
        }
        else
        {
            // every other case but those that lean on HEAD gives the commit, so what keeps its item open is not a missing --sha
            FileResponse(report, where.StartsWith("shipped-", StringComparison.Ordinal) ? null : work);
        }

        Tick();
        AsOrchestrator();
        if (where == "in-review")
        {
            var (asked, askErr) = Run("new", "--type", "request", "--to", "reviewer", "--from", "orchestrator", "--team", "tm", "--slug", "s", "--title", "Review it", "--id", "20261022-120001-rrrr", "--item", linked, "--session", "o", "--body-file", BodyFile("Goal: review s\n\nAcceptance: a verdict\n"));
            Assert.True(asked == 0, askErr);
        }

        if (where == "git-cannot-answer")
        {
            File.WriteAllText(Path.Combine(_sandbox.Root, ".git", "refs", "remotes", "origin", "main"), new string('a', 40) + "\n");
        }

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.Equal(state, StateOf(ChecklistPool, linked));
        if (where == "shipped-head-only")
        {
            var shipped = HierarchyModule.ChecklistOnShip(_graph.Hierarchy.Progress, ChecklistPool, "tm", work, failed: false, DateTimeOffset.UtcNow, "orchestrator@tm", null, static _ => null,
                (rev, sha) => Quiet(_sandbox.Root, ["merge-base", "--is-ancestor", rev, sha]) is not null);
            Assert.Null(shipped.Refused);
            Assert.Equal("done", StateOf(ChecklistPool, linked));
        }
    }

    [Fact]
    public void AnImplementorsCleanDoneAtTheBaseRecordsNoShaAndItsAckLeavesItReportedAndNegativeANewDispatchIsNotRefused()
    {
        _ = CleanRepo();
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;

        FileResponse("DONE s\n- nothing committed");
        Assert.Empty(Assert.Single(RunItems()).Commits);
        AsOrchestrator();
        var (code, err) = Run("ack", ExchangeId, "--session", "o");
        Assert.True(code == 0, err);
        Assert.Equal("reported", StateOf(ChecklistPool, linked));

        var (next, nextErr) = Run("new", "--type", "request", "--to", "implementor", "--from", "orchestrator", "--team", "tm", "--slug", "s2", "--title", "Fix test titles", "--id", "20261022-120009-bbbb", "--item", linked, "--session", "o", "--body-file", BodyFile("build it"));
        Assert.True(next == 0, nextErr);
    }

    [Theory]
    [InlineData("untracked")]
    [InlineData("corrupt")]
    public void ADoneFromADirtyTreeOrAFailedStatusRecordsNoShaAndAnAckLeavesItReported(string how)
    {
        _ = CleanRepo();
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;
        _ = InRepo(_sandbox.Root, "commit", "-q", "--allow-empty", "-m", "work");
        if (how == "untracked")
        {
            File.WriteAllText(Path.Combine(_sandbox.Root, ".git", "info", "exclude"), "*\n!stray.txt\n");
            File.WriteAllText(Path.Combine(_sandbox.Root, "stray.txt"), "x");
        }
        else
        {
            File.WriteAllText(Path.Combine(_sandbox.Root, ".git", "index"), "not an index");
        }

        FileResponse("DONE s\n- built");

        Assert.Empty(Assert.Single(RunItems()).Commits);
        Assert.Equal("reported", StateOf(ChecklistPool, linked));
        File.Delete(Path.Combine(_sandbox.Root, ".git", "index"));
        AsOrchestrator();
        var (code, err) = Run("ack", ExchangeId, "--session", "o");
        Assert.True(code == 0, err);
        Assert.Equal("reported", StateOf(ChecklistPool, linked));
    }

    [Theory]
    [InlineData("new")]
    [InlineData("fill")]
    public void AnExplicitShaIsRecordedFromADirtyTree(string verb)
    {
        _ = CleanRepo();
        OpenExchange();
        _ = InRepo(_sandbox.Root, "commit", "-q", "--allow-empty", "-m", "work");
        var work = InRepo(_sandbox.Root, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(_sandbox.Root, ".git", "info", "exclude"), "*\n!stray.txt\n");
        File.WriteAllText(Path.Combine(_sandbox.Root, "stray.txt"), "x");
        AsMember();

        var (code, err) = verb == "new"
            ? Run("new", "--type", "response", "--id", ExchangeId, "--team", "tm", "--from", "implementor", "--session", "s-impl", "--sha", work, "--body-file", BodyFile("DONE s\n- built"))
            : Run("fill", "--id", ExchangeId, "--from", "implementor", "--session", "s-impl", "--sha", work, "--body-file", BodyFile("DONE s\n- built"));

        Assert.True(code == 0, err);
        Assert.Equal(new[] { work }, Assert.Single(RunItems()).Commits);
    }

    [Fact]
    public void NegativeAnUnresolvedShaFromADirtyTreeRecordsNone()
    {
        _ = CleanRepo();
        OpenExchange();
        _ = InRepo(_sandbox.Root, "commit", "-q", "--allow-empty", "-m", "work");
        File.WriteAllText(Path.Combine(_sandbox.Root, ".git", "info", "exclude"), "*\n!stray.txt\n");
        File.WriteAllText(Path.Combine(_sandbox.Root, "stray.txt"), "x");
        AsMember();

        var (code, err) = Run("new", "--type", "response", "--id", ExchangeId, "--team", "tm", "--from", "implementor", "--session", "s-impl", "--sha", "0000000", "--body-file", BodyFile("DONE s\n- built"));

        Assert.True(code == 0, err);
        Assert.Empty(Assert.Single(RunItems()).Commits);
    }

    [Theory]
    [InlineData("VERDICT FAIL s@abc1234", "in_progress")]
    [InlineData("VERDICT PASS s@abc1234", "done")]
    public void TheWriterTakesAReviewersVerdictOnAnItemStillInProgress(string text, string state)
    {
        OpenExchange();
        var linked = Assert.Single(RunItems()).Item;

        var problem = HierarchyModule.ChecklistOnMemberReply(_graph.Hierarchy.Progress, ChecklistPool, "tm", ExchangeId, linked, "tm-reviewer", "reviewer", text, DateTimeOffset.Parse("2026-11-02T12:00:00Z", CultureInfo.InvariantCulture), "s", static _ => "s");

        Assert.Null(problem);
        Assert.Equal(state, StateOf(ChecklistPool, linked));
    }

    [Fact]
    public void AConfiguredReleaseRefIsTheOnlyOneWatchedAndNegativeAnUnsetOneWatchesTheConventionalOnes()
    {
        var repo = Path.Combine(_sandbox.Root, "repo2");
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "trunk");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "start");
        var sha = InRepo(repo, "rev-parse", "HEAD");
        _ = InRepo(repo, "update-ref", "refs/remotes/origin/ah/release-a", sha);
        _ = InRepo(repo, "update-ref", "refs/remotes/origin/ah/other", sha);
        _ = InRepo(repo, "update-ref", "refs/remotes/origin/main", sha);
        _ = InRepo(repo, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        _ = InRepo(repo, "update-ref", "refs/remotes/origin/line", sha);

        Assert.Equal(["ah/release-a", "main"], ReleaseWatch.Tips(args => Quiet(repo, args)).Keys.Order(StringComparer.Ordinal));

        _ = InRepo(repo, "config", "ah.releaseRef", "origin/line");
        Assert.Equal(["line"], ReleaseWatch.Tips(args => Quiet(repo, args)).Keys);
    }

    [Fact]
    public void ALocalReleaseRefIsWatchedThroughItsRemoteTrackingRefAndNegativeWithNoneThereIsNoTip()
    {
        var repo = Path.Combine(_sandbox.Root, "repo3");
        Directory.CreateDirectory(repo);
        _ = InRepo(repo, "init", "-q", "-b", "main");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "start");
        var start = InRepo(repo, "rev-parse", "HEAD");
        _ = InRepo(repo, "checkout", "-q", "-b", "F");
        _ = InRepo(repo, "commit", "-q", "--allow-empty", "-m", "local only");
        _ = InRepo(repo, "config", "ah.releaseRef", "F");

        Assert.Empty(ReleaseWatch.Tips(args => Quiet(repo, args)));

        _ = InRepo(repo, "update-ref", "refs/remotes/origin/F", start);
        Assert.Equal(new Dictionary<string, string> { ["F"] = start }, ReleaseWatch.Tips(args => Quiet(repo, args)));
    }

    [Fact]
    public void NegativeAMembersAckOfADoneResponseLeavesTheLinkedItemWhereItWas()
    {
        const string id = "20261022-120004-eeee";
        AsMember();
        var (opened, openErr) = Run("new", "--type", "request", "--to", "orchestrator", "--from", "implementor", "--team", "tm", "--slug", "q", "--title", "Fix test titles", "--id", id, "--session", "s-impl", "--body-file", BodyFile("what now"));
        Assert.True(opened == 0, openErr);
        var pool = LinkItem("q", id, "orchestrator");
        AsOrchestrator();
        var (answered, answerErr) = Run("new", "--type", "response", "--id", id, "--team", "tm", "--from", "orchestrator", "--session", "o", "--body-file", BodyFile("DONE q\n- answer"));
        Assert.True(answered == 0, answerErr);
        var before = StateOf(pool, "q");

        var (code, err) = Run("ack", id, "--session", "s-impl");

        Assert.True(code == 0, err);
        Assert.Equal(before, StateOf(pool, "q"));
        Assert.NotEqual("done", StateOf(pool, "q"));
    }

    [Fact]
    public void AckOfADispatchedIdRecordsTheOrchestratorAckForTheRequestsOwnTeamOnly()
    {
        OpenExchange();
        _graph.Hierarchy.Peers.AppendDispatchRecord("o", ExchangeId, "implementor");

        var (code, err) = Run("ack", ExchangeId, "--session", "o");

        Assert.True(code == 0, err);
        Assert.True(_graph.Hierarchy.Peers.ReportAckedFor("a-resumed-session", ["tm"])(ExchangeId));
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("a-resumed-session", ["other"])(ExchangeId));
    }

    [Fact]
    public void AckOfADispatchedIdWithNoRequestOnFileWritesOnlyTheSessionsOwnRow()
    {
        AsOrchestrator();
        _graph.Hierarchy.Peers.AppendDispatchRecord("o", "20260101-000000-t7ee", "implementor");

        var (code, err) = Run("ack", "20260101-000000-t7ee", "--session", "o");

        Assert.True(code == 0, err);
        Assert.True(_graph.Hierarchy.Peers.ReportAckedFor("o")("20260101-000000-t7ee"));
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("a-resumed-session", ["tm"])("20260101-000000-t7ee"));
    }

    [Fact]
    public void AckOfSeveralIdsGivesOneLineEachAndAFailureOnOneNeverStopsTheOthers()
    {
        OpenExchange();
        FileResponse("DONE s\n- built");
        AsOrchestrator();

        var (code, _) = Run("ack", ExchangeId, "20261022-999999-zzzz", "20261022-999998-yyyy", "--session", "o");

        Assert.Equal(1, code);
        Assert.Contains($"acked {ExchangeId} (exchange)", _lastOut, StringComparison.Ordinal);
        Assert.Contains("unknown 20261022-999999-zzzz", _lastOut, StringComparison.Ordinal);
        Assert.Contains("unknown 20261022-999998-yyyy", _lastOut, StringComparison.Ordinal);
        Assert.True(_graph.Hierarchy.Peers.ReportAckedFor("another-session", ["tm"])(ExchangeId));
    }

    [Fact]
    public void AnOrchestratorAckCountsFromAnySessionOfThatTeamButNotAMembersRowOrAnotherTeamOrAnUnscopedRead()
    {
        _graph.Hierarchy.Peers.AppendOrchestratorAck("s-old", "r1", "tm");
        _graph.Hierarchy.Peers.AppendReportRecord("report-acked", "s-member", "r2");

        var scoped = _graph.Hierarchy.Peers.ReportAckedFor("s-new", ["tm"]);

        Assert.True(scoped("r1"));
        Assert.False(scoped("r2"));
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("s-new", ["other"])("r1"));
        Assert.False(_graph.Hierarchy.Peers.ReportAckedFor("s-new")("r1"));
        Assert.True(_graph.Hierarchy.Peers.ReportAckedFor("s-member")("r2"));
    }

    [Fact]
    public void AMemberMayReadItsOwnBoxByAddressButNotTheOrchestrators()
    {
        AsMember();

        var (refused, why) = Run("inbox", "--address", "orchestrator@tm");
        var (own, ownErr) = Run("inbox", "--address", "tm-implementor@tm");

        Assert.Equal(2, refused);
        Assert.Contains("not_your_session", why, StringComparison.Ordinal);
        Assert.True(own == 0, ownErr);
    }

    [Fact]
    public void TheOrchestratorMayReadAMembersBoxByAddress()
    {
        AsOrchestrator();

        var (exit, err) = Run("inbox", "--address", "tm-implementor@tm");

        Assert.True(exit == 0, err);
    }

    [Fact]
    public void NoProvenSessionMayReadABoxByAddress()
    {
        var (exit, why) = Run("inbox", "--address", "tm-implementor@tm");

        Assert.Equal(2, exit);
        Assert.Contains("not_your_session", why, StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberMayWriteAMessageFromItsOwnRoleButNotFromTheOrchestrator()
    {
        AsMember();

        var (refused, why) = Run("new", "--type", "request", "--to", "orchestrator", "--from", "orchestrator", "--slug", "s", "--title", "Fix test titles", "--id", "20261016-130001-abcd");
        var (role, roleErr) = Run("new", "--type", "request", "--to", "orchestrator", "--from", "implementor", "--slug", "s", "--id", "20261016-130002-abcd");

        Assert.Equal(2, refused);
        Assert.Contains("not_your_session: --from", why, StringComparison.Ordinal);
        Assert.True(role == 0, roleErr);
    }

    [Fact]
    public void AMemberMaySetItsOwnRouteButNotTheOrchestratorsWhileTheOrchestratorMaySetItsMembers()
    {
        AsMember();
        var (refused, why) = Run("route", "--session", "o", "peers");
        var (own, ownErr) = Run("route", "--session", "s-impl", "peers");

        Assert.True(_graph.Writer.Invoke(
            "mailbox",
            "unregister",
            JsonText.ToUtf8(new JsonObject { ["session_id"] = "s-impl" }, 0),
            new RequestContext(_sandbox.Root, _sandbox.Root, string.Empty, string.Empty)).Ok);
        Assert.True(_graph.Mailbox.WriteRegistration(new RegistrationWrite(
            "s-impl", [new BoxRef("tm-implementor@tm", _graph.Mailbox.BoxDirFor(_teamFile, "tm-implementor"))], _teamFile, "claude", 999_999)));
        AsOrchestrator();
        var (owner, ownerErr) = Run("route", "--session", "s-impl", "peers");

        Assert.Equal(2, refused);
        Assert.Contains("not_your_session", why, StringComparison.Ordinal);
        Assert.True(own == 0, ownErr);
        Assert.True(owner == 0, ownerErr);
    }
}
