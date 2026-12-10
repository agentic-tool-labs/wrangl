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

    /// <summary>
    /// ah2-1531: stream a's item names branch x, b's items x and y, c's item x. Stream-done a asks about x; b asks only about y, the branch
    /// a's open question does not list; negative: c, with only x, parks nothing and names a's question. Amendment 2: with a's question answered,
    /// d (x at the same tip) asks nothing new and e, after x gains a commit, parks a new question.
    /// </summary>
    [Fact]
    public void AStreamDoneAsksOnlyAboutBranchesNoOpenCloseQuestionListsAndNegativeParksNothingWhenAllAreListed()
    {
        _graphFiles = true;
        ArrangeCleanImplementor(authority: "user");
        var seeded = false;
        _seedGraph = graph =>
        {
            if (seeded)
            {
                return;
            }

            seeded = true;
            foreach (var (stream, branches) in new[] { ("a", new[] { "x" }), ("b", ["x", "y"]), ("c", ["x"]), ("d", ["x"]), ("e", ["x"]) })
            {
                Assert.Null(graph.Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", stream, "orchestrator@proj", [.. branches.SelectMany(br => new[] { new Ah.Hierarchy.PlanInput("on-" + br, "add", br), new Ah.Hierarchy.PlanInput("on-" + br, "done", Branch: br) })]).Refused);
            }
        };
        foreach (var s in new[] { "a", "b", "c", "d", "e" })
        {
            var (open, openOut, openErr) = Roster("stream-open", s, "--team", "proj", "--orchestrator-pid", Self);
            Assert.True(open == 0, openOut + openErr);
        }

        // x and y each hold one commit not on golden; the stream branches hold none
        var tree = StreamRecord("a").Member("worktree")!.Value.AsString();
        foreach (var br in new[] { "x", "y" })
        {
            File.WriteAllText(Path.Combine(tree, br + ".txt"), br);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "add", br + ".txt"], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "-c", "user.name=t", "-c", "user.email=t@example.test", "-c", "commit.gpgsign=false", "commit", "-q", "-m", br], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "branch", br], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "reset", "-q", "--hard", "HEAD~1"], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
        }

        var (aCode, aOut, aErr) = Roster("stream-done", "a", "--team", "proj");
        Assert.True(aCode == 0, aOut + aErr);
        var first = JsonText.Parse(Assert.Single(CloseQuestions()));
        Assert.Equal(["x"], first.Member("unshipped_branches")!.Value.AsArray().Select(static b => b.AsString()));
        Assert.Equal("Unshipped work at close: proj: 1 branches", first.Member("question")!.Value.Member("header")!.Value.AsString());

        var (bCode, bOut, bErr) = Roster("stream-done", "b", "--team", "proj");
        Assert.True(bCode == 0, bOut + bErr);
        var questions = CloseQuestions();
        Assert.Equal(2, questions.Count);
        var second = JsonText.Parse(questions[1]).Member("question")!.Value;
        Assert.StartsWith("y ", second.Member("detail")!.Value.AsString(), StringComparison.Ordinal);
        Assert.DoesNotContain("x ", second.Member("detail")!.Value.AsString(), StringComparison.Ordinal);
        Assert.Contains($"; 1 already asked as {first.Member("id")!.Value.AsString()}; closing anyway", bErr, StringComparison.Ordinal);

        var (cCode, cOut, cErr) = Roster("stream-done", "c", "--team", "proj");
        Assert.True(cCode == 0, cOut + cErr);
        Assert.Equal(2, CloseQuestions().Count);
        var q1 = first.Member("id")!.Value.AsString();
        Assert.Contains($"stream-done: already asked as {q1}", cErr, StringComparison.Ordinal);

        // Amendment 2: q1 answered; d, x at the same tip, asks nothing new; e, after x gained a commit, parks a new question
        Ah.Hierarchy.ParkedQuestions.Answer(ComposeServices().Hierarchy.StateCalls, Hierarchy, q1, "2026-12-10T12:00:00.000Z", ["Keep the branches"], "decision-answer", "ans:" + q1);
        var (dCode, dOut, dErr) = Roster("stream-done", "d", "--team", "proj");
        Assert.True(dCode == 0, dOut + dErr);
        Assert.Equal(2, CloseQuestions().Count);
        Assert.Contains($"stream-done: already asked as {q1}", dErr, StringComparison.Ordinal);

        var eTree = StreamRecord("e").Member("worktree")!.Value.AsString();
        var moved = RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", eTree, "-c", "user.name=t", "-c", "user.email=t@example.test", "commit-tree", "x^{tree}", "-p", "x", "-m", "x2"], Timeout: TimeSpan.FromSeconds(30)));
        Assert.Equal(0, moved.ExitCode);
        Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", eTree, "branch", "-f", "x", System.Text.Encoding.UTF8.GetString(moved.Stdout.Span).Trim()], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
        var (eCode, eOut, eErr) = Roster("stream-done", "e", "--team", "proj");
        Assert.True(eCode == 0, eOut + eErr);
        var after = CloseQuestions();
        Assert.Equal(3, after.Count);
        Assert.Equal(["x"], JsonText.Parse(after[2]).Member("unshipped_branches")!.Value.AsArray().Select(static b => b.AsString()));
    }
}
