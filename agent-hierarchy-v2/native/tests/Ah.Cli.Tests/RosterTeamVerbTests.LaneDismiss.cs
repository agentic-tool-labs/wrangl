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

    /// <summary>adr-57: the hold reports, and the lane lead's second call that names the member closes it with no green light.</summary>
    [Fact]
    public void ALaneLeadsDismissOfAWorkingMemberHoldsAndTheSameCallNamingItClosesItWithNoGrant()
    {
        ArrangeLaneMember();
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);
        AsSubOrchestrator();

        var held = Roster("dismiss", Impl, "--team", ChildName);

        Assert.Equal(3, held.Code);
        Assert.False(Killed("%1"));

        var (code, stdout, stderr) = Roster("dismiss", Impl, "--ignore-release", Impl, "--team", ChildName);

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("\"status\":\"ignored\"", stdout.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("close_grants", _sandbox.TeamText(ManagerPath), StringComparison.Ordinal);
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

    [Fact]
    public void ALaneLeadsBareDismissOfAMemberThatIsNotCleanClosesItWithAWarning()
    {
        ArrangeLaneMember();
        _porcelain = " M src/file.cs\n";
        AsSubOrchestrator();

        var (code, stdout, stderr) = Roster("dismiss", Impl, "--team", ChildName);

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("not clean: ", stdout, StringComparison.Ordinal);
        Assert.Contains($"dismiss: {Impl} is not clean", stderr, StringComparison.Ordinal);
    }

    /// <summary>adr-57: the deputy on duty is a lead of its own team, so its bare dismiss of a member that is not clean closes it with a warning.</summary>
    [Fact]
    public void TheDeputyOnDutysBareDismissOfAMemberThatIsNotCleanClosesItWithAWarning()
    {
        WriteTeam("proj", LiveTeamJson("tmux", OneImplementor + "," + DeputyRow, GonePid().ToString(System.Globalization.CultureInfo.InvariantCulture)).TrimEnd('}')
            + ",\"duty\":{\"deputy\":\"proj-deputy-chief\",\"since\":\"2026-11-08T00:00:00.000Z\",\"cause\":\"duty on\"}}");
        PeerUp(Impl, "%1");
        ScriptGit();
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine()));
        _porcelain = " M src/file.cs\n";
        AsMember("proj-deputy-chief");

        var (code, stdout, stderr) = Roster("dismiss", Impl, "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("not clean: ", stdout, StringComparison.Ordinal);
        Assert.Contains($"dismiss: {Impl} is not clean", stderr, StringComparison.Ordinal);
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
