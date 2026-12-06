using Ah.Core.Json;
using Ah.Mesh;

namespace Ah.Cli.Tests;

/// <summary>A lane lead's dismiss of a released member of its own child team, which needs no green light from the manager.</summary>
public sealed partial class RosterTeamVerbTests
{
    private void ArrangeLaneMember(bool answered = true)
    {
        ArrangeManaged();
        PeerUp(Impl, "%1");
        AskRelease("20261016-010000-aaaa");
        if (answered)
        {
            Answer("20261016-010000-aaaa", StatusSection(ReadyLine()));
        }
    }

    private (int Code, string Stdout, string Stderr) LaneLeadDismissesTheMember()
    {
        var plan = Roster("dismiss", Impl, "--plan", "--team", ChildName);
        var token = JsonText.Parse(plan.Stdout).Member("close_token") is { IsText: true } t ? t.AsString() : "none";
        AsSubOrchestrator();
        return Roster("dismiss", Impl, "--close", "--confirm", "--plan-token", token, "--team", ChildName);
    }

    [Fact]
    public void ALaneLeadClosesAnIdleMemberWithCommitsAheadWithoutAGreenLightAndTheWarningNamesThem()
    {
        ArrangeLaneMember();
        var scripted = _runner.Output;
        _runner.Output = argv => argv.Contains("rev-list") ? "2\n" : scripted!(argv);

        var (code, stdout, stderr) = LaneLeadDismissesTheMember();

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("2 commit(s) in", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void ALaneLeadsDismissOfAWorkingMemberStillHolds()
    {
        ArrangeLaneMember();
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);

        var (code, _, _) = LaneLeadDismissesTheMember();

        Assert.NotEqual(0, code);
        Assert.False(Killed("%1"));
    }

    /// <summary>adr-76: a lane lead's dismiss of a working member is refused with the plan token; the call <c>next</c> names closes it with no green light.</summary>
    [Fact]
    public void ALaneLeadsDismissOfAWorkingMemberIsRefusedWithThePlanTokenAndTheNextCallClosesItWithNoGrant()
    {
        ArrangeLaneMember();
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);
        AsSubOrchestrator();

        // this call names the member with --ignore-release, so next carries it
        var refused = Roster("dismiss", Impl, "--ignore-release", Impl, "--team", ChildName);

        _ = AssertRefusedNotCleanWithToken(refused, Impl, ChildName, "%1");
        var next = JsonText.Parse(refused.Stdout).Member("next")!.Value.AsString().Split(' ');
        var (code, stdout, stderr) = Roster(next[(Array.IndexOf(next, "roster") + 1)..]);

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.DoesNotContain("close_grants", _sandbox.TeamText(ManagerPath), StringComparison.Ordinal);
    }

    /// <summary>ah2-1117: a lead's bare dismiss of a working member is refused, and its <c>next</c> names the member with --ignore-release, so running it closes the member: two calls.</summary>
    [Fact]
    public void ALeadsBareDismissOfAWorkingMemberClosesItInTwoCallsThroughNext()
    {
        ArrangeLaneMember();
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);
        AsSubOrchestrator();

        var refused = Roster("dismiss", Impl, "--team", ChildName);

        _ = AssertRefusedNotCleanWithToken(refused, Impl, ChildName, "%1");
        var nextText = JsonText.Parse(refused.Stdout).Member("next")!.Value.AsString();
        Assert.Contains($"--ignore-release {Impl}", nextText, StringComparison.Ordinal);
        var next = nextText.Split(' ');
        var (code, stdout, stderr) = Roster(next[(Array.IndexOf(next, "roster") + 1)..]);

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
    }

    [Fact]
    public void NegativeALaneLeadsDismissNamingAMemberOnATeamThatIsNotItsChildIsStillRefused()
    {
        ArrangeLaneMember();
        AsSubOrchestrator();

        Assert.Equal("not-child-team", RefusalCode("dismiss", SoName, "--ignore-release", SoName, "--team", "mo"));
    }

    private void IdleOnBackgroundWork() =>
        ActivityRecord("sess-impl.json", $"{{\"activity\":\"idle\",\"at\":\"{Stamp(DateTimeOffset.UtcNow.AddMinutes(-5))}\",\"bg_open\":1}}");

    /// <summary>ah2-887 B2: an answered member that is idle with a background task open is not held, so the lane lead closes it on its own.</summary>
    [Fact]
    public void ALaneLeadClosesAnAnsweredMemberIdleOnBackgroundWorkWithAWarningAndNoGreenLight()
    {
        ArrangeLaneMember();
        IdleOnBackgroundWork();

        var (code, stdout, stderr) = LaneLeadDismissesTheMember();

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("background work still open", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeALaneLeadsDismissOfAMemberIdleOnBackgroundWorkWithARequestStillOpenHolds()
    {
        ArrangeLaneMember(answered: false);
        IdleOnBackgroundWork();

        var (code, _, _) = LaneLeadDismissesTheMember();

        Assert.NotEqual(0, code);
        Assert.False(Killed("%1"));
    }

    [Fact]
    public void ALaneLeadClosesAReleasedMemberOfItsChildTeamWithoutAGreenLight()
    {
        ArrangeLaneMember();

        var (code, _, stderr) = LaneLeadDismissesTheMember();

        Assert.True(code == 0, stderr);
        Assert.True(Killed("%1"));
    }

    [Fact]
    public void ALaneLeadClosesAnIdleMemberWithAnOpenRequestAndTheWarningNamesIt()
    {
        ArrangeLaneMember(answered: false);

        var (code, stdout, stderr) = LaneLeadDismissesTheMember();

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("20261016-010000-aaaa has no response yet", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void ALaneLeadClosesAnIdleMemberWithUncommittedChangesAndTheWarningNamesThem()
    {
        ArrangeLaneMember();
        _porcelain = " M src/file.cs\n";

        var (code, stdout, stderr) = LaneLeadDismissesTheMember();

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("uncommitted work in", stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// ah2-1104, adr-76: a lead's bare dismiss of member <paramref name="name"/> of <paramref name="team"/> that is not clean closes nothing:
    /// it is refused <c>not-clean</c>, the member row stays, and <c>next</c> carries the plan token, which this returns.
    /// </summary>
    private string AssertRefusedNotCleanWithToken((int Code, string Stdout, string Stderr) run, string name, string team, string pane)
    {
        Assert.NotEqual(0, run.Code);
        var refusal = JsonText.Parse(run.Stdout);
        Assert.Equal("not-clean", refusal.Member("refused")!.Value.AsString());
        Assert.False(Killed(pane));
        Assert.Contains($"\"{name}\"", _sandbox.TeamText(TeamPath(team)), StringComparison.Ordinal);
        var next = refusal.Member("next")!.Value.AsString();
        var token = System.Text.RegularExpressions.Regex.Match(next, "--plan-token (\\S+)");
        Assert.True(token.Success, next);
        return token.Groups[1].Value;
    }

    [Fact]
    public void ALaneLeadsBareDismissOfAMemberThatIsNotCleanIsRefusedWithThePlanToken()
    {
        ArrangeLaneMember();
        _porcelain = " M src/file.cs\n";
        AsSubOrchestrator();

        var refused = Roster("dismiss", Impl, "--team", ChildName);
        var token = AssertRefusedNotCleanWithToken(refused, Impl, ChildName, "%1");
        // ah2-1117 negative: uncommitted work is no release hold, so next names no member with --ignore-release
        Assert.DoesNotContain("--ignore-release", JsonText.Parse(refused.Stdout).Member("next")!.Value.AsString(), StringComparison.Ordinal);

        // the second call with the token closes it: the two-phase path end to end for a lead
        var (code, stdout, stderr) = Roster("dismiss", Impl, "--close", "--confirm", "--plan-token", token, "--team", ChildName);
        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
    }

    /// <summary>Records <paramref name="tree"/> as the work tree of the lane stream ws1 on the manager team.</summary>
    private void LaneTreeIs(string tree) =>
        WriteTeam("mo", _sandbox.TeamText(ManagerPath).Replace(
            $"\"sub_orchestrator\":\"{SoName}\"", $"\"sub_orchestrator\":\"{SoName}\",\"worktree\":{JsonText.Stringify(JsonValue.FromString(tree), 0)}", StringComparison.Ordinal));

    /// <summary>lane-run2 D4 (ah2-1223): dirt in the lane lead's own lane tree, which its member shares, stays with the lane: a note, not a dirty verdict.</summary>
    [Fact]
    public void ALaneLeadsBareDismissOfAMemberSharingItsLaneTreeClosesItWithTheSharedTreeNote()
    {
        ArrangeLaneMember();
        LaneTreeIs(Project);
        _porcelain = " M src/file.cs\n";
        AsSubOrchestrator();

        var (code, stdout, stderr) = Roster("dismiss", Impl, "--team", ChildName);

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains($"shared tree: uncommitted work stays with the lane ({Project})", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\"status\":\"dirty\"", stdout, StringComparison.Ordinal);

        // lane-run3 §8.1 (ah2-1252): the note reaches the top-level warnings and release.warnings; the verdict stays ready
        var json = JsonText.Parse(stdout);
        Assert.Contains($"note: {Impl}: shared tree: uncommitted work stays with the lane ({Project})", TopWarnings(json));
        var release = json.Member("release")!.Value;
        Assert.Contains(release.Member("warnings")!.Value.AsArray(), w => FieldOf(w, "member") == Impl && FieldOf(w, "status") == "ready");
    }

    private static string FieldOf(JsonValue v, string key) => v.Member(key) is { IsText: true } t ? t.AsString() : string.Empty;

    private static List<string> TopWarnings(JsonValue json) =>
        json.Member("warnings") is { IsArray: true } w ? w.AsArray().Select(static x => x.AsString()).ToList() : [];

    /// <summary>Negative of ah2-1252: an idle-clean member sharing the lane tree gets no shared-tree warning.</summary>
    [Fact]
    public void NegativeALaneLeadsDismissOfAnIdleCleanMemberSharingItsLaneTreeAddsNoSharedTreeWarning()
    {
        ArrangeLaneMember();
        LaneTreeIs(Project);
        _porcelain = string.Empty;
        AsSubOrchestrator();

        var (code, stdout, stderr) = Roster("dismiss", Impl, "--team", ChildName);

        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain(TopWarnings(JsonText.Parse(stdout)), w => w.Contains("shared tree", StringComparison.Ordinal));
        Assert.DoesNotContain("shared tree", stdout, StringComparison.Ordinal);
    }

    /// <summary>Negative of D4: a member whose own work tree is not the lane tree is held dirty as before.</summary>
    [Fact]
    public void NegativeALaneLeadsBareDismissOfAMemberWithItsOwnDirtyTreeIsStillRefusedNotClean()
    {
        ArrangeLaneMember();
        LaneTreeIs(Path.Combine(Project, "elsewhere"));
        _porcelain = " M src/file.cs\n";
        AsSubOrchestrator();

        var refused = Roster("dismiss", Impl, "--team", ChildName);

        _ = AssertRefusedNotCleanWithToken(refused, Impl, ChildName, "%1");
        Assert.DoesNotContain("shared tree", refused.Stdout, StringComparison.Ordinal);
    }

    /// <summary>Negative of D4: the managing Orchestrator is not the lane's lead, so the same shared dirty tree holds as before.</summary>
    [Fact]
    public void NegativeTheManagersDismissOfAMemberSharingTheLaneTreeStillSeesItDirty()
    {
        ArrangeLaneMember();
        LaneTreeIs(Project);
        _porcelain = " M src/file.cs\n";

        var (_, stdout, stderr) = Roster("dismiss", Impl, "--plan", "--team", ChildName);

        Assert.Contains("uncommitted work in", stdout + stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("shared tree", stdout + stderr, StringComparison.Ordinal);
    }

    /// <summary>adr-76: the deputy on duty is a lead of its own team; its bare dismiss of a member that is not clean is refused with the plan token.</summary>
    [Fact]
    public void TheDeputyOnDutysBareDismissOfAMemberThatIsNotCleanIsRefusedWithThePlanToken()
    {
        WriteTeam("proj", LiveTeamJson("tmux", OneImplementor + "," + DeputyRow, GonePid().ToString(System.Globalization.CultureInfo.InvariantCulture)).TrimEnd('}')
            + ",\"duty\":{\"deputy\":\"proj-deputy-chief\",\"since\":\"2026-11-08T00:00:00.000Z\",\"cause\":\"duty on\"}}");
        PeerUp(Impl, "%1");
        ScriptGit();
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine()));
        _porcelain = " M src/file.cs\n";
        AsMember("proj-deputy-chief");

        _ = AssertRefusedNotCleanWithToken(Roster("dismiss", Impl, "--team", "proj"), Impl, "proj", "%1");
    }

    private void AsMember(string name)
    {
        _extraEnv[MeshModule.MemberMarkerEnv] = name;
        _extraEnv["WRANGL_TEAM_FILE"] = TeamPath("proj");
        _nearest = new NearestSession(NearestKind.Member, "proj", name, Environment.ProcessId, false);
    }

    [Fact]
    public void NegativeAnOrdinaryMembersBareDismissIsStillRefusedAsAMember()
    {
        WriteTeam("proj", LiveTeamJson("tmux", TwoPeers, GonePid().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        ScriptGit();
        AsMember("proj-reviewer");

        Assert.Equal("member-cannot-dismiss", RefusalCode("dismiss", Impl, "--team", "proj"));
        Assert.False(Killed("%1"));
    }

    [Fact]
    public void NegativeACarveWhoseMarkerDisagreesIsStillRefusedABareDismiss()
    {
        ArrangeLaneMember();
        _porcelain = " M src/file.cs\n";
        AsSubOrchestrator();
        _extraEnv[MeshModule.MemberMarkerEnv] = "mo-so-ws2";

        Assert.Equal("member-marker-disagrees", RefusalCode("dismiss", Impl, "--team", ChildName));
        Assert.False(Killed("%1"));
    }

    /// <summary>ah2-923: a lane lead's disband of its own child team closes it with no grant recorded.</summary>
    [Fact]
    public void ALaneLeadsDisbandOfTheChildTeamNeedsNoGreenLight()
    {
        ArrangeLaneMember();
        var token = PlanToken();
        AsSubOrchestrator();

        var (code, stdout, stderr) = SoDisband(token);

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.DoesNotContain("close_grants", _sandbox.TeamText(ManagerPath), StringComparison.Ordinal);
    }

    /// <summary>ah2-923: the safety report still comes first. A member working now is held, and only the call that names it closes it.</summary>
    [Fact]
    public void ALaneLeadsDisbandWithAMemberWorkingNowHoldsAndTheCallNamingItCloses()
    {
        ArrangeLaneMember();
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);
        var token = PlanToken();
        AsSubOrchestrator();

        var held = SoDisband(token);

        Assert.Equal(3, held.Code);
        Assert.False(Killed("%1"));

        var (code, stdout, stderr) = Roster("disband", "--close", "--confirm", "--plan-token", token, "--ignore-release", Impl, "--team", ChildName);

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
    }

    /// <summary>Negative: a lane lead disbands only its own child team; a member that is no lead is refused as before.</summary>
    [Fact]
    public void NegativeALaneLeadCannotDisbandATeamThatIsNotItsChildAndAMemberCannotDisband()
    {
        ArrangeLaneMember();
        AsSubOrchestrator();

        Assert.Equal("not-child-team", RefusalCode("disband", "--close", "--confirm", "--team", "mo"));
        Assert.False(Killed("%1"));

        WriteTeam("proj", LiveTeamJson("tmux", TwoPeers, GonePid().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        AsMember("proj-reviewer");

        Assert.Equal("member-cannot-disband", RefusalCode("disband", "--close", "--confirm", "--team", "proj"));
        Assert.False(Killed("%1"));
    }
}
