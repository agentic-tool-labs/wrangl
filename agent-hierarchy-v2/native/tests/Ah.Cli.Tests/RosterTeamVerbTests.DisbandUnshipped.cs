using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>adr-120 (S3, D7): disbanding a team whose stream branch has work not on golden parks one question for the user, and still closes.</summary>
public sealed partial class RosterTeamVerbTests
{
    /// <summary>The <c>unshipped-close:</c> questions parked in the hierarchy dir's store.</summary>
    private List<string> CloseQuestions() =>
        ComposeServices().Files.ReadAskLog(Ah.Hierarchy.ParkedQuestions.PathIn(Hierarchy)).TryLines(out var lines)
            ? [.. lines.Where(static l => l.Contains("\"unshipped_key\":\"unshipped-close:", StringComparison.Ordinal))]
            : [];

    [Fact]
    public void ADisbandWithAnUnshippedStreamBranchParksOneQuestionAndClosesAndNegativeItsPlanParksNothing()
    {
        _graphFiles = true;
        ArrangeCleanImplementor(authority: "user");
        var (open, openOut, openErr) = Roster("stream-open", "feat", "--team", "proj", "--orchestrator-pid", Self);
        Assert.True(open == 0, openOut + openErr);
        var tree = StreamRecord("feat").Member("worktree")!.Value.AsString();
        File.WriteAllText(Path.Combine(tree, "feat.txt"), "feat");
        Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "add", "feat.txt"], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
        Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "-c", "user.name=t", "-c", "user.email=t@example.test", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "feat work"], Timeout: TimeSpan.FromSeconds(30))).ExitCode);

        var (_, plan, planErr) = PlanDisband();
        var tracked = Assert.Single(plan.Member("tracked_unshipped")!.Value.AsArray());
        Assert.Equal("feat", tracked.Member("branch")!.Value.AsString());
        Assert.Equal(1, (int)tracked.Member("count")!.Value.AsNumber());
        Assert.Empty(CloseQuestions());

        var (code, stdout, stderr) = Roster(["disband", "--close", "--confirm", "--plan-token", TokenOf(plan), "--team", "proj"]);

        Assert.True(code == 0, stderr + planErr);
        Assert.True(Killed("%1"));
        var parked = Assert.Single(CloseQuestions());
        var id = JsonText.Parse(stdout).Member("unshipped_question")!.Value.AsString();
        Assert.Contains($"\"id\":\"{id}\"", parked, StringComparison.Ordinal);
        Assert.Contains($"disband: asked the user about 1 unshipped branch(es) as {id}; closing anyway", stderr, StringComparison.Ordinal);
    }
}
