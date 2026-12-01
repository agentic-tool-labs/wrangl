using Ah.Core.Json;
using Ah.Mesh;

namespace Ah.Cli.Tests;

/// <summary><c>duty on|off</c> and the deputy's carve: the chief stays the recorded owner, the deputy on duty runs its own team's owner verbs but the chief's.</summary>
public sealed partial class RosterOwnerGuardTests
{
    private const string DeputyName = "tm-deputy-chief";

    private string DeputyTeamFile => Path.Combine(Hierarchy, "teams", "tm.json");

    private void DeputyTeam(string ownerPid, bool onDuty, string role = "deputy-chief", string extra = "")
    {
        _sandbox.PlantTeam(
            DeputyTeamFile,
            "{\"version\":1,\"team_id\":\"t-tm\",\"transport\":\"terminal\",\"orchestrator\":{\"session_id\":null,\"pid\":" + ownerPid + StartPart(ownerPid)
            + "},\"members\":[{\"name\":\"" + DeputyName + "\",\"role\":\"" + role + "\",\"route\":\"peer\"},{\"name\":\"tm-implementor\",\"role\":\"implementor\",\"route\":\"peer\"}]"
            + (onDuty ? ",\"duty\":{\"deputy\":\"" + DeputyName + "\",\"since\":\"2026-11-08T00:00:00.000Z\",\"cause\":\"duty on\"}" : string.Empty) + extra + "}");
    }

    private void AsDeputy()
    {
        _env[MeshModule.MemberMarkerEnv] = DeputyName;
        _env["WRANGL_TEAM_FILE"] = DeputyTeamFile;
        _nearest = new NearestSession(NearestKind.Member, "tm", DeputyName, Environment.ProcessId);
    }

    private JsonValue StoredDeputyTeam() => JsonText.Parse(StoredTeam(DeputyTeamFile));

    [Fact]
    public void TheChiefPutsTheDeputyOnDutyAndTakesItOffAndTheOrchestratorRecordNeverMoves()
    {
        DeputyTeam(Self, onDuty: false);
        var owner = JsonText.Stringify(StoredDeputyTeam().Member("orchestrator")!.Value, 0);

        var (onCode, onOut, onErr) = Run("duty", "on", DeputyName, "--team", "tm");
        var during = StoredDeputyTeam();
        var (offCode, _, _) = Run("duty", "off", "--team", "tm");
        var after = StoredDeputyTeam();
        var (againCode, again, _) = Run("duty", "off", "--team", "tm");

        Assert.True(onCode == 0, onOut + onErr);
        Assert.Equal(DeputyName, during.Member("duty")!.Value.Member("deputy")!.Value.AsString());
        Assert.Equal(owner, JsonText.Stringify(during.Member("orchestrator")!.Value, 0));
        Assert.Equal(0, offCode);
        Assert.Null(after.Member("duty"));
        Assert.Equal(owner, JsonText.Stringify(after.Member("orchestrator")!.Value, 0));
        Assert.Equal(0, againCode);
        Assert.False(JsonText.Parse(again).Member("changed")!.Value.AsBool());
    }

    [Fact]
    public void NegativeDutyOnAMemberThatIsNotADeputyChiefIsRefusedAndWritesNothing()
    {
        DeputyTeam(Self, onDuty: false);
        var before = StoredTeam(DeputyTeamFile);

        var (code, stdout, _) = Run("duty", "on", "tm-implementor", "--team", "tm");

        Assert.Equal(2, code);
        Assert.Contains("duty-not-deputy", stdout, StringComparison.Ordinal);
        Assert.Equal(before, StoredTeam(DeputyTeamFile));
    }

    [Fact]
    public void NegativeDutyOnALaneTeamIsRefusedAndWritesNothing()
    {
        DeputyTeam(Self, onDuty: false, extra: ",\"parent\":{\"team\":\"mo\",\"stream\":\"ws1\"}");
        var before = StoredTeam(DeputyTeamFile);

        var (code, _, _) = Run("duty", "on", DeputyName, "--team", "tm");

        Assert.Equal(2, code);
        Assert.Equal(before, StoredTeam(DeputyTeamFile));
    }

    /// <summary>The deputy's shell with no member marker: the ancestor search finds its member row, as it does once its registration also holds orchestrator@tm.</summary>
    private void AsUnmarkedDeputy() =>
        _nearest = new NearestSession(NearestKind.Member, "tm", DeputyName, Environment.ProcessId);

    [Theory]
    [InlineData(true, "spawn-one")]
    [InlineData(true, "dismiss")]
    [InlineData(false, "spawn-one")]
    [InlineData(false, "dismiss")]
    public void TheDeputyOnDutyPassesTheGuardForAnOwnTeamVerb(bool marked, string verb)
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: true);
        if (marked)
        {
            AsDeputy();
        }
        else
        {
            AsUnmarkedDeputy();
        }

        string[] args = verb == "dismiss" ? ["dismiss", "tm-implementor", "--team", "tm"] : [verb, "--team", "tm"];
        var (_, stdout, _) = Run(args);

        Assert.Null(Refusal(stdout).Refused);
    }

    public static TheoryData<bool, string> ChiefsVerbs()
    {
        var data = new TheoryData<bool, string>();
        foreach (var marked in new[] { true, false })
        {
            // adr-58: only the two verbs that would write the deputy in as the record's Orchestrator stay the chief's
            foreach (var verb in new[] { "adopt", "create" })
            {
                data.Add(marked, verb);
            }
        }

        return data;
    }

    /// <summary>adr-58 (B10): the deputy on duty hands the team back itself; the duty is cleared and the record's Orchestrator never moves.</summary>
    [Fact]
    public void TheDeputyOnDutyRunsDutyOffAndTheDutyIsCleared()
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: true);
        AsDeputy();
        var owner = JsonText.Stringify(StoredDeputyTeam().Member("orchestrator")!.Value, 0);

        var (code, stdout, stderr) = Run("duty", "off", "--team", "tm");

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(StoredDeputyTeam().Member("duty"));
        Assert.Equal(owner, JsonText.Stringify(StoredDeputyTeam().Member("orchestrator")!.Value, 0));
    }

    /// <summary>
    /// adr-58 (B1, B2): the deputy on duty closes its top team as the chief does, under no lane rule: no green light is asked of it and an
    /// empty close set is not refused. The lane lead's refusals are pinned in RosterTeamVerbTests.B1 (close-no-green-light, close-empty-set).
    /// </summary>
    [Fact]
    public void TheDeputyOnDutyDisbandsItsTeamWithNoGreenLight()
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: true);
        AsDeputy();
        _withMailbox = true;
        var chiefBox = StoreGraph().Mailbox.BoxDirFor(DeputyTeamFile, "chief");

        var (code, stdout, stderr) = Run("disband", "--close", "--confirm", "--team", "tm");

        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("close-no-green-light", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("close-empty-set", stdout, StringComparison.Ordinal);

        // Amendment 2: the chief was told before the team file went, since afterwards chief@tm resolves to nothing
        Assert.DoesNotContain("was not told", stderr, StringComparison.Ordinal);
        var note = Assert.Single(StoreGraph().Mailbox.ReadEntries(chiefBox).Entries);
        Assert.StartsWith("DEPUTY-ACT: about to disband tm: ", note.Member("text")!.Value.AsString(), StringComparison.Ordinal);
    }

    /// <summary>Negative: a disband that only plans (no <c>--close</c>) tells the chief nothing.</summary>
    [Fact]
    public void NegativeADeputysDisbandPlanTellsTheChiefNothing()
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: true);
        AsDeputy();
        _withMailbox = true;

        _ = Run("disband", "--team", "tm");

        Assert.Empty(StoreGraph().Mailbox.ReadEntries(StoreGraph().Mailbox.BoxDirFor(DeputyTeamFile, "chief")).Entries);
    }

    /// <summary>adr-58 (B10) and deputy-parity §5.2: the deputy on duty raises a lane cap as the chief does, and ah tells the chief of the act.</summary>
    [Fact]
    public void TheDeputyOnDutyRaisesTheLaneCapAndTheChiefIsTold()
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: true);
        AsDeputy();
        _withMailbox = true;

        var (code, stdout, stderr) = Run("lane-caps", "--max-lanes", "8", "--team", "tm");

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(8, StoredDeputyTeam().Member("max_lanes")!.Value.AsNumber());
        var note = Assert.Single(StoreGraph().Mailbox.ReadEntries(StoreGraph().Mailbox.BoxDirFor(DeputyTeamFile, "chief")).Entries);
        Assert.StartsWith("DEPUTY-ACT: lane-caps tm: ", note.Member("text")!.Value.AsString(), StringComparison.Ordinal);
    }

    /// <summary>team-tuning S6: a raised lane cap is told once to the other live chief team; a lowering, and the same value again, tell no one.</summary>
    [Fact]
    public void ARaisedLaneCapIsToldToTheOtherLiveChiefTeamAndALoweringIsNot()
    {
        DeputyTeam(Self, onDuty: false);
        var otherPid = LivePidOfAnotherProcess().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var otherFile = Path.Combine(Hierarchy, "teams", "other.json");
        _sandbox.PlantTeam(
            otherFile,
            "{\"version\":1,\"team_id\":\"t-other\",\"transport\":\"terminal\",\"orchestrator\":{\"session_id\":\"s-other\",\"pid\":" + otherPid + StartPart(otherPid) + "},\"members\":[]}");
        Ah.Cli.Tests.FakeRunner.RegisterSelf(StoreGraph().Mailbox, "o", DeputyTeamFile, "orchestrator@tm");
        _withMailbox = true;
        string[] Told() => [.. StoreGraph().Mailbox.ReadEntries(StoreGraph().Mailbox.BoxDirFor(otherFile, "orchestrator")).Entries.Select(static e => e.Member("text")!.Value.AsString())];

        var (raised, raisedOut, raisedErr) = Run("lane-caps", "--max-lanes", "8", "--team", "tm");
        var afterRaise = Told();
        var (lowered, _, _) = Run("lane-caps", "--max-lanes", "7", "--team", "tm");
        var (same, _, _) = Run("lane-caps", "--max-lanes", "7", "--team", "tm");

        Assert.True(raised == 0, raisedOut + raisedErr);
        var note = Assert.Single(afterRaise);
        Assert.StartsWith("team tm: lane cap (max_lanes) 6 → 8. Changed by orchestrator@tm at ", note, StringComparison.Ordinal);
        Assert.Contains("told: orchestrator@other", raisedOut, StringComparison.Ordinal);
        Assert.Equal(0, lowered);
        Assert.Equal(0, same);
        Assert.Single(Told());
    }

    /// <summary>Negative: the same deputy off duty is a member and is refused the verb as before.</summary>
    [Fact]
    public void NegativeTheSameDeputyOffDutyIsRefusedLaneCaps()
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: false);
        AsDeputy();
        var before = StoredTeam(DeputyTeamFile);

        var (code, stdout, _) = Run("lane-caps", "--max-lanes", "3", "--team", "tm");

        Assert.Equal(2, code);
        Assert.NotNull(Refusal(stdout).Refused);
        Assert.Equal(before, StoredTeam(DeputyTeamFile));
    }

    [Theory]
    [MemberData(nameof(ChiefsVerbs))]
    public void NegativeTheDeputyOnDutyIsRefusedTheChiefsVerbs(bool marked, string verb)
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: true);
        if (marked)
        {
            AsDeputy();
        }
        else
        {
            AsUnmarkedDeputy();
        }

        string[] args = [verb, "--team", "tm"];
        var before = StoredTeam(DeputyTeamFile);

        var (code, stdout, _) = Run(args);

        Assert.Equal(2, code);
        Assert.Equal(($"deputy-cannot-{verb}", "member-marker"), Refusal(stdout));
        Assert.Equal(before, StoredTeam(DeputyTeamFile));
    }

    /// <summary>ah2-748: the deputy on duty runs its team's stream verbs as the chief does; the lane check is a lane lead's, not the deputy's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDeputyOnDutyPassesTheOwnerCheckForTheTeamStreamVerbs(bool marked)
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: true,
            extra: ",\"streams\":{\"ws1\":{\"state\":\"open\",\"branch\":null,\"worktree\":null,\"base\":null}}");
        if (marked)
        {
            AsDeputy();
        }
        else
        {
            AsUnmarkedDeputy();
        }

        var (_, open, _) = Run("stream-open", "ws2", "--no-worktree", "--team", "tm", "--dry-run");
        var (statusCode, status, statusErr) = Run("stream-status", "--team", "tm");
        var (_, done, _) = Run("stream-done", "ws1", "--team", "tm", "--dry-run");

        Assert.Null(RefusedCode(open));
        Assert.True(statusCode == 0, status + statusErr);
        Assert.Null(RefusedCode(done));
    }

    [Fact]
    public void NegativeTheSameDeputyOffDutyIsRefusedStreamOpen()
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: false);
        AsDeputy();
        var before = StoredTeam(DeputyTeamFile);

        var (code, stdout, _) = Run("stream-open", "ws2", "--no-worktree", "--team", "tm");

        Assert.Equal(2, code);
        Assert.NotNull(RefusedCode(stdout));
        Assert.Equal(before, StoredTeam(DeputyTeamFile));
    }

    [Fact]
    public void NegativeTheSameDeputyOffDutyIsRefusedAnOwnTeamVerb()
    {
        DeputyTeam(GonePid.ToString(System.Globalization.CultureInfo.InvariantCulture), onDuty: false);
        AsDeputy();

        var (code, stdout, _) = Run("spawn-one", "--team", "tm");

        Assert.Equal(2, code);
        Assert.NotNull(Refusal(stdout).Refused);
    }
}
