namespace Ah.Cli.Tests;

/// <summary>The housekeeping re-plan marks (spec housekeeping Amendment 5): stream events touch them; nothing else changes.</summary>
public sealed partial class RosterTeamVerbTests
{
    private const string StreamPeer =
        "{\"role\":\"implementor\",\"name\":\"proj-implementor\",\"route\":\"peer\",\"transport_id\":\"%1\",\"model\":\"sonnet\",\"stream\":\"s1\"},"
        + "{\"role\":\"reviewer\",\"name\":\"proj-reviewer\",\"route\":\"peer\",\"transport_id\":\"%2\",\"model\":\"sonnet\"}";

    private string[] Marks() =>
        Directory.Exists(Hierarchy) ? [.. Directory.GetFileSystemEntries(Hierarchy, "housekeeping-replan-*").Select(Path.GetFileName).Order(StringComparer.Ordinal)!] : [];

    private (int Code, string Stdout, string Stderr) DismissClose(string member)
    {
        var token = TokenOf(Roster("dismiss", member, "--plan", "--team", "proj").Stdout);
        return Roster("dismiss", member, "--close", "--confirm", "--plan-token", token, "--team", "proj");
    }

    [Theory]
    [InlineData("proj-implementor", true)]
    [InlineData("proj-reviewer", false)] // negative: a member with no stream marks nothing
    public void ADismissedStreamMemberMarksTheStreamsAndWorkTreePlansAndAnotherMemberMarksNothing(string member, bool marks)
    {
        WriteTeam("proj", LiveTeamJson("tmux", StreamPeer));

        var (code, _, err) = DismissClose(member);

        Assert.True(code == 0, err);
        var found = Marks();
        if (marks)
        {
            Assert.Equal(2, found.Length);
            Assert.Contains("housekeeping-replan-streams", found);
            Assert.StartsWith("housekeeping-replan-worktrees-", found.Single(f => f != "housekeeping-replan-streams"), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(found);
        }
    }

    [Fact]
    public void ADisbandWithAStreamMemberMarksTheStreamsPlan()
    {
        WriteTeam("proj", LiveTeamJson("tmux", StreamPeer));
        var token = TokenOf(Roster("disband", "--ignore-release", "--team", "proj").Stdout);

        var (code, _, stderr) = Roster("disband", "--close", "--confirm", "--ignore-release", "--plan-token", token, "--team", "proj");

        Assert.True(code == 0, stderr);
        Assert.Contains("housekeeping-replan-streams", Marks());
    }

    [Fact]
    public void StreamDoneMarksBothPlansAndADryRunMarksNothing()
    {
        WriteTeam("proj", LiveTeamJson("terminal", TwoPeers));
        Assert.Equal(0, OpenStream().Code);
        Assert.Equal(0, Roster("stream-done", "feature-1", "--dry-run", "--team", "proj").Code);
        Assert.Empty(Marks());

        var (code, _, err) = Roster("stream-done", "feature-1", "--team", "proj");

        Assert.True(code == 0, err);
        Assert.Equal(2, Marks().Length);
    }

    [Fact]
    public void AMarkThatCannotBeWrittenLeavesTheDismissExitAndOutputAsTheyAre()
    {
        var team = LiveTeamJson("tmux", StreamPeer);
        WriteTeam("proj", team);
        var clean = DismissClose("proj-implementor");
        foreach (var mark in Directory.GetFiles(Hierarchy, "housekeeping-replan-*"))
        {
            File.Delete(mark);
        }

        WriteTeam("proj", team);
        _ = Directory.CreateDirectory(Path.Combine(Hierarchy, "housekeeping-replan-streams", "blocked")); // a directory: the touch fails

        var faulted = DismissClose("proj-implementor");

        Assert.True(clean.Code == 0, clean.Stderr);
        Assert.Equal(clean.Code, faulted.Code);
        Assert.Equal(clean.Stdout, faulted.Stdout);
        Assert.Equal(clean.Stderr, faulted.Stderr);
    }
}
