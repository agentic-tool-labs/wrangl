using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>ah2-881 A4: the <c>approvals</c> row of <c>roster doctor</c>.</summary>
public sealed partial class RosterDoctorVerbTests
{
    private static JsonObject GateRow(string outcome, string? member, string session, string rule = "worktree")
    {
        var row = new JsonObject { ["type"] = "soft-gate", ["rule"] = rule, ["outcome"] = outcome, ["session_id"] = session };
        if (member is not null)
        {
            row["member"] = member;
        }

        return row;
    }

    private static string TreeDir(string tree) => Path.Combine(tree, ".claude", "ah2");

    [Fact]
    public void TheApprovalsRowListsAWaitingAndAUsedApprovalWithMemberAndDirAndTheCallsRefusedSince()
    {
        var gates = PlantGraph().Hierarchy.Roster;
        gates.AppendGateRouted(Hierarchy, GateRow("bounce", "impl-b", "s-early"));
        gates.AppendGateRouted(Hierarchy, GateRow("approve", "impl-b", "s-o"));
        gates.AppendGateRouted(Hierarchy, GateRow("approved", "impl-b", "s-b"));
        gates.AppendGateRouted(Hierarchy, GateRow("approve", "impl-a", "s-o"));
        gates.AppendGateRouted(Hierarchy, GateRow("bounce", null, "s-x"));
        gates.AppendGateRouted(Hierarchy, GateRow("bounce", null, "s-x"));
        gates.AppendGateRouted(Hierarchy, GateRow("bounce", "impl-c", "s-c", rule: "conduit"));

        var row = Row(Parse(Roster(null, "doctor").Stdout), "approvals");
        var detail = row["detail"].AsString();

        Assert.Equal("ok", row["status"].AsString());
        Assert.StartsWith(Hierarchy + ": ", detail, StringComparison.Ordinal);
        Assert.Matches(@"impl-a worktree: approved \S+, waiting", detail);
        Assert.Matches(@"impl-b worktree: approved \S+, used \S+ by session s-b", detail);
        Assert.Contains("worktree refused since the last approval: 2 by no member (session s-x)", detail, StringComparison.Ordinal);
        // negatives: a refusal before the last approval, and one of a rule no approval lifts, are not listed
        Assert.DoesNotContain("s-early", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("impl-c", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void TheApprovalsRowReadsTheDirOfAnOpenStreamsWorkTreeAndNotAClosedOnes()
    {
        var open = Path.Combine(_sandbox.Root, "lane-open");
        var closed = Path.Combine(_sandbox.Root, "lane-closed");
        foreach (var tree in new[] { open, closed })
        {
            Directory.CreateDirectory(Path.Combine(tree, ".git"));
            Directory.CreateDirectory(TreeDir(tree));
        }

        _sandbox.PlantTeam(
            Path.Combine(Hierarchy, "teams", "proj.json"),
            "{\"version\":1,\"team_id\":\"t-1\",\"members\":[],\"streams\":{"
            + $"\"s1\":{{\"state\":\"open\",\"branch\":\"b1\",\"worktree\":\"{open}\"}},"
            + $"\"s2\":{{\"state\":\"closed\",\"branch\":\"b2\",\"worktree\":\"{closed}\"}}}}}}");
        var gates = PlantGraph().Hierarchy.Roster;
        gates.AppendGateRouted(TreeDir(open), GateRow("approve", "so-s1", "s-o"));
        gates.AppendGateRouted(TreeDir(closed), GateRow("approve", "so-s2", "s-o"));

        // no hierarchy-dir override: each tree derives its own dir
        var detail = Row(Parse(Roster(new() { ["WRANGL_HIERARCHY_DIR"] = string.Empty }, "doctor").Stdout), "approvals")["detail"].AsString();

        Assert.Contains(TreeDir(open) + ": so-s1 worktree: approved ", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("so-s2", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeTheApprovalsRowSaysSoWhenNothingIsOnRecord() =>
        Assert.Equal(
            "no approvals and no refused calls of an approvable rule on record",
            Row(Parse(Roster(null, "doctor").Stdout), "approvals")["detail"].AsString());
}
