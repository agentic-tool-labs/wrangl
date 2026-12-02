using Ah.Core.Json;
using Ah.Mesh;

namespace Ah.Cli.Tests;

/// <summary><c>roster rename</c> (ah2-218 A1, A2): the team's display name on its record, set by the user or its Orchestrator, never by a member.</summary>
public sealed partial class RosterTeamVerbTests
{
    private void ArrangeRename() => WriteTeam("proj", LiveTeamJson("tmux", ""));

    private JsonValue? DisplayName() => TeamFile("proj").Member("display_name");

    [Fact]
    public void TheOrchestratorSetsTheDisplayNameTrimmedAndTheAnswerNamesTheRealName()
    {
        ArrangeRename();

        var (code, stdout, stderr) = Roster("rename", "  Night shift  ", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        var answer = JsonText.Parse(stdout);
        Assert.Equal(("proj", "Night shift"), (answer.Member("team")!.Value.AsString(), answer.Member("display_name")!.Value.AsString()));
        Assert.True(answer.Member("previous")!.Value.IsNull);
        Assert.Equal("Night shift", DisplayName()!.Value.AsString());
        Assert.Equal("t-1", TeamFile("proj").Member("team_id")!.Value.AsString());
    }

    [Fact]
    public void ClearRemovesTheFieldAndTheAnswerCarriesThePreviousName()
    {
        ArrangeRename();
        _ = Roster("rename", "Night shift", "--team", "proj");

        var (code, stdout, stderr) = Roster("rename", "--clear", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        var answer = JsonText.Parse(stdout);
        Assert.True(answer.Member("display_name")!.Value.IsNull);
        Assert.Equal("Night shift", answer.Member("previous")!.Value.AsString());
        Assert.Null(DisplayName());
    }

    [Fact]
    public void TheUserAtAPlainTerminalRenamesTheFoldersOneTeamWithNoTeamFlag()
    {
        ArrangeRename();
        _nearest = new NearestSession(NearestKind.None);
        _plainUser = true;

        var (code, stdout, stderr) = Roster("rename", "Ops");

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("Ops", DisplayName()!.Value.AsString());
    }

    [Theory]
    [InlineData("   ", "empty after trimming")]
    [InlineData("a\nb", "control character or a line break")]
    [InlineData("a<LS>b", "control character or a line break")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890", "61 characters; at most 60")]
    public void AValueThatBreaksTheRuleIsNotStoredAndTheReasonIsOneLine(string value, string why)
    {
        ArrangeRename();
        _ = Roster("rename", "Kept", "--team", "proj");

        // <LS> is U+2028, a line break that is no control character
        var (code, stdout, stderr) = Roster("rename", value.Replace("<LS>", char.ConvertFromUtf32(0x2028), StringComparison.Ordinal), "--team", "proj");

        Assert.Equal(2, code);
        Assert.Contains(why, stderr, StringComparison.Ordinal);
        Assert.Single(stderr.Trim().Split('\n'));
        Assert.Equal("Kept", DisplayName()!.Value.AsString());
        Assert.DoesNotContain("display_name", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeSixtyCharactersCountedAsScalarsAreStored()
    {
        ArrangeRename();
        // 59 ASCII plus one astral character: 61 UTF-16 units, 60 characters
        var sixty = new string('a', 59) + char.ConvertFromUtf32(0x1F680);

        var (code, stdout, stderr) = Roster("rename", sixty, "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(sixty, DisplayName()!.Value.AsString());
    }

    [Fact]
    public void NegativeAMemberIsRefusedAndNothingIsWritten()
    {
        ArrangeRename();
        _nearest = new NearestSession(NearestKind.Member, "proj", "proj-implementor", Environment.ProcessId);
        var before = _sandbox.TeamText(TeamPath("proj"));

        var (code, stdout, stderr) = Roster("rename", "Mine now", "--team", "proj");

        Assert.True(code != 0, stdout + stderr);
        Assert.Equal(before, _sandbox.TeamText(TeamPath("proj")));
    }

    [Fact]
    public void NegativeASessionlessAgentThatIsNotThePlainUserIsRefused()
    {
        ArrangeRename();
        _nearest = new NearestSession(NearestKind.None);

        var (code, stdout, _) = Roster("rename", "Ops", "--team", "proj");

        Assert.Equal(2, code);
        Assert.Equal("owner-unproven", JsonText.Parse(stdout).Member("refused")!.Value.AsString());
        Assert.Null(DisplayName());
    }

    // ---- a member's display name (ah2-856 S1)

    private void ArrangeMemberRename() => WriteTeam("proj", LiveTeamJson("tmux", TwoPeers));

    private JsonValue RenamedRow(string name) => TeamFile("proj").Member("members")!.Value.AsArray().Single(m => m.Member("name")!.Value.AsString() == name);

    [Fact]
    public void AMembersDisplayNameLandsOnItsRowAndNothingElseChanges()
    {
        ArrangeMemberRename();
        _ = Roster("rename", "Night shift", "--team", "proj");
        var rowBefore = JsonText.ToUtf8(RenamedRow("proj-implementor"), 0);
        var otherBefore = JsonText.ToUtf8(RenamedRow("proj-reviewer"), 0);

        var (code, stdout, stderr) = Roster("rename", "--member", "proj-implementor", "  Winston ", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        var answer = JsonText.Parse(stdout);
        Assert.Equal(("proj", "proj-implementor", "Winston", "orchestrator"), (answer.Member("team")!.Value.AsString(), answer.Member("member")!.Value.AsString(), answer.Member("display_name")!.Value.AsString(), answer.Member("by")!.Value.AsString()));
        Assert.True(answer.Member("previous")!.Value.IsNull);
        Assert.Empty(answer.Member("also_named")!.Value.AsArray());
        var row = RenamedRow("proj-implementor").AsObject();
        Assert.Equal("Winston", row["display_name"].AsString());
        row.Remove("display_name");
        Assert.Equal(rowBefore, JsonText.ToUtf8(JsonValue.FromObject(row), 0));
        Assert.Equal(otherBefore, JsonText.ToUtf8(RenamedRow("proj-reviewer"), 0));
        Assert.Equal("Night shift", DisplayName()!.Value.AsString());

        // an unknown --member changes nothing
        var before = _sandbox.TeamText(TeamPath("proj"));
        var (missCode, missOut, missErr) = Roster("rename", "--member", "proj-nobody", "Ada", "--team", "proj");
        Assert.Equal(2, missCode);
        Assert.Contains("no member proj-nobody in team proj", missErr, StringComparison.Ordinal);
        Assert.DoesNotContain("display_name", missOut, StringComparison.Ordinal);
        Assert.Equal(before, _sandbox.TeamText(TeamPath("proj")));
    }

    [Fact]
    public void NegativeADisplayNameIsNotAMemberNameSoRenamingByItFindsNoMember()
    {
        ArrangeMemberRename();
        _ = Roster("rename", "--member", "proj-implementor", "Winston", "--team", "proj");
        var before = _sandbox.TeamText(TeamPath("proj"));

        var (code, _, stderr) = Roster("rename", "--member", "Winston", "Ada", "--team", "proj");

        Assert.Equal(2, code);
        Assert.Contains("no member Winston in team proj", stderr, StringComparison.Ordinal);
        Assert.Equal(before, _sandbox.TeamText(TeamPath("proj")));
    }

    [Fact]
    public void NegativeTheOrchestratorIsNoMemberRowSoItGetsNoDisplayName()
    {
        ArrangeMemberRename();
        var before = _sandbox.TeamText(TeamPath("proj"));

        var (code, _, stderr) = Roster("rename", "--member", "orchestrator", "Boss", "--team", "proj");

        Assert.Equal(2, code);
        Assert.Contains("no member orchestrator in team proj", stderr, StringComparison.Ordinal);
        Assert.Equal(before, _sandbox.TeamText(TeamPath("proj")));
    }

    /// <summary>The hard invariant (ah2-856 §4): the real name is the only address. A display name names no member to dismiss or approve, and a checklist owner is kept as typed.</summary>
    [Fact]
    public void NegativeADisplayNameIsNeverAcceptedWhereAMemberNameIsExpected()
    {
        ArrangeMemberRename();
        _ = Roster("rename", "--member", "proj-implementor", "Winston", "--team", "proj");
        var before = _sandbox.TeamText(TeamPath("proj"));

        var (dismissCode, _, dismissErr) = Roster("dismiss", "Winston", "--team", "proj");
        var (ghostCode, _, ghostErr) = Roster("dismiss", "ghost", "--team", "proj");
        var (approveCode, _, _) = Roster("approve", "Winston", "worktree");
        var (ownerCode, ownerOut, ownerErr) = Roster("checklist", "add", "Owned", "--state", "dispatched", "--owner", "Winston", "--team", "proj");

        // dismiss answers a display name exactly as it answers a name nobody has
        Assert.Equal((ghostCode, ghostErr.Replace("ghost", "Winston", StringComparison.Ordinal)), (dismissCode, dismissErr));
        Assert.Equal(2, dismissCode);
        Assert.Equal(2, approveCode);
        Assert.DoesNotContain("approve", Ah.TestKit.TestGates.Text(_sandbox.AhHome, Hierarchy), StringComparison.Ordinal);
        Assert.Equal(before, _sandbox.TeamText(TeamPath("proj")));
        // the owner is stored as typed: nothing resolved it to proj-implementor
        Assert.True(ownerCode == 0, ownerOut + ownerErr);
        Assert.DoesNotContain("proj-implementor", ownerOut, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoMembersMayShareADisplayNameAndTheAnswerNamesTheOther()
    {
        ArrangeMemberRename();
        _ = Roster("rename", "--member", "proj-reviewer", "Winston", "--team", "proj");

        var (code, stdout, stderr) = Roster("rename", "--member", "proj-implementor", "Winston", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["proj-reviewer"], JsonText.Parse(stdout).Member("also_named")!.Value.AsArray().Select(static v => v.AsString()));
        Assert.Equal(("Winston", "Winston"), (RenamedRow("proj-implementor").Member("display_name")!.Value.AsString(), RenamedRow("proj-reviewer").Member("display_name")!.Value.AsString()));
    }

    [Fact]
    public void ClearingAMemberRemovesTheKeyAndClearingOneWithNoneSucceeds()
    {
        ArrangeMemberRename();
        _ = Roster("rename", "--member", "proj-implementor", "Winston", "--team", "proj");

        var (code, stdout, stderr) = Roster("rename", "--member", "proj-implementor", "--clear", "--team", "proj");
        var (again, _, _) = Roster("rename", "--member", "proj-implementor", "--clear", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("Winston", JsonText.Parse(stdout).Member("previous")!.Value.AsString());
        Assert.Equal(0, again);
        Assert.Null(RenamedRow("proj-implementor").Member("display_name"));
    }

    [Theory]
    [InlineData("   ", "empty after trimming")]
    [InlineData("a\nb", "control character or a line break")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890", "61 characters; at most 60")]
    public void NegativeAMemberValueThatBreaksTheTeamRuleIsNotStored(string value, string why)
    {
        ArrangeMemberRename();
        var before = _sandbox.TeamText(TeamPath("proj"));

        var (code, _, stderr) = Roster("rename", "--member", "proj-implementor", value, "--team", "proj");

        Assert.Equal(2, code);
        Assert.Contains(why, stderr, StringComparison.Ordinal);
        Assert.Equal(before, _sandbox.TeamText(TeamPath("proj")));
    }

    [Fact]
    public void NegativeAMemberShellCannotSetADisplayName()
    {
        ArrangeMemberRename();
        _nearest = new NearestSession(NearestKind.Member, "proj", "proj-implementor", Environment.ProcessId);
        var before = _sandbox.TeamText(TeamPath("proj"));

        var (code, stdout, stderr) = Roster("rename", "--member", "proj-implementor", "Mine", "--team", "proj");

        Assert.True(code != 0, stdout + stderr);
        Assert.Equal(before, _sandbox.TeamText(TeamPath("proj")));
    }

    [Fact]
    public void NegativeBothANameAndClearIsABadCallAndNothingIsWritten()
    {
        ArrangeRename();

        var (code, _, stderr) = Roster("rename", "Ops", "--clear", "--team", "proj");

        Assert.Equal(2, code);
        Assert.Contains("one display name", stderr, StringComparison.Ordinal);
        Assert.Null(DisplayName());
    }
}
