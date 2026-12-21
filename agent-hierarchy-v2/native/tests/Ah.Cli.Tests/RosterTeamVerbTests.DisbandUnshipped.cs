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
        Assert.Equal("Work left unmerged by team proj", first.Member("question")!.Value.Member("header")!.Value.AsString());

        var (bCode, bOut, bErr) = Roster("stream-done", "b", "--team", "proj");
        Assert.True(bCode == 0, bOut + bErr);
        var questions = CloseQuestions();
        Assert.Equal(2, questions.Count);
        var second = JsonText.Parse(questions[1]).Member("question")!.Value;
        Assert.StartsWith("y: 1 commit not merged yet (last commit ", second.Member("detail")!.Value.AsString(), StringComparison.Ordinal);
        Assert.DoesNotContain("x: ", second.Member("detail")!.Value.AsString(), StringComparison.Ordinal);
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

    /// <summary>
    /// ah2-1545 (Amendment 1): a stream based on run15 is judged against run15 at stream-done: y, not on run15, is asked about and the question
    /// names run15. Negative: x, merged into run15 but not on golden, is not asked about.
    /// </summary>
    [Fact]
    public void AStreamDoneOnANonMainBaseAsksOnlyAboutBranchesNotOnThatBaseAndNamesIt()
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
            Assert.Null(graph.Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "s", "orchestrator@proj", [.. XY.SelectMany(br => new[] { new Ah.Hierarchy.PlanInput("on-" + br, "add", br), new Ah.Hierarchy.PlanInput("on-" + br, "done", Branch: br) })]).Refused);
        };
        RealGit("branch", "run15");
        var (open, openOut, openErr) = Roster("stream-open", "s", "--base", "run15", "--team", "proj", "--orchestrator-pid", Self);
        Assert.True(open == 0, openOut + openErr);

        // x is merged into run15 (run15 moves to it); y is on neither
        var tree = StreamRecord("s").Member("worktree")!.Value.AsString();
        foreach (var br in XY)
        {
            File.WriteAllText(Path.Combine(tree, br + ".txt"), br);
            RealGit("-C", tree, "add", br + ".txt");
            RealGit("-C", tree, "commit", "-q", "-m", br);
            RealGit("-C", tree, "branch", br);
            if (br == "x")
            {
                RealGit("-C", tree, "branch", "-f", "run15", "x");
            }

            RealGit("-C", tree, "reset", "-q", "--hard", "HEAD~1");
        }

        var (code, stdout, stderr) = Roster("stream-done", "s", "--team", "proj");
        Assert.True(code == 0, stdout + stderr);
        var asked = JsonText.Parse(Assert.Single(CloseQuestions()));
        Assert.Equal(["y"], asked.Member("unshipped_branches")!.Value.AsArray().Select(static b => b.AsString()));
        Assert.Equal("run15", asked.Member("unshipped_target")!.Value.AsString());
        Assert.Equal(
            "Team proj has closed its work stream \"s\", but it left work on 1 branch that is not merged into the shared branch (run15) yet. Should the team keep the branches for later, merge them, or abandon them? (Branches: y, 1 commit)",
            asked.Member("question")!.Value.Member("question")!.Value.AsString());

        // #128: the card is judged against run15, the ref it records, not golden: open while y is off run15, settled once run15 holds y
        var line = Assert.Single(CloseQuestions());
        var key = asked.Member("unshipped_key")!.Value.AsString();
        var root = key["unshipped-close:".Length..key.LastIndexOf(":proj:", StringComparison.Ordinal)];
        var facts = new Ah.Hierarchy.CardFacts(null, root, RealRunner(), static _ => null, static _ => null, static _ => null) { Stream = (t, s) => t == "proj" ? StreamRecord(s) : (JsonValue?)null };
        string Settle(string l, Ah.Hierarchy.CardFacts? with = null) =>
            Ah.Hierarchy.HierarchyModule.CardSettled(Ah.Hierarchy.ParkedQuestions.Fold(l).Single(), with ?? facts) is { } s ? $"{s.Settled} {s.Reason}" : "none";
        Assert.Equal("False y has commits not on run15", Settle(line));
        RealGit("branch", "-f", "run15", "y");
        Assert.Equal("True all 1 branches are on run15", Settle(line));
        // a pre-#128 line with no recorded target is judged against the ref its text names, in the words of its time
        var legacy = System.Text.RegularExpressions.Regex.Replace(
            line.Replace(",\"unshipped_target\":\"run15\"", string.Empty, StringComparison.Ordinal),
            @"""question"":""(?:[^""\\]|\\.)*""",
            "\"question\":\"proj/s closed with 1 branch(es) whose work is not on run15: y (1 commits). Keep them, merge them, or abandon them?\"");
        Assert.NotEqual(line, legacy);
        Assert.Equal("True all 1 branches are on run15", Settle(legacy));
        // Amendment 1: a pre-2.0.119 lane card (text names golden, key names proj/s) is judged against stream s's base, run15
        var golden = Ah.Hierarchy.HierarchyModule.ReleaseRef(RealRunner(), root).Name!;
        var pre119 = legacy.Replace("not on run15:", $"not on {golden}:", StringComparison.Ordinal).Replace($"unshipped-close:{root}:proj:", $"unshipped-close:{root}:proj/s:", StringComparison.Ordinal);
        Assert.Equal("True all 1 branches are on run15", Settle(pre119));
        // Amendment 3: the text's ref matches golden by branch part (main for origin/main)
        Assert.Equal("True all 1 branches are on run15", Settle(pre119.Replace($"not on {golden}:", "not on main:", StringComparison.Ordinal)));
        // negative: with no stream record it stays judged against golden, as before
        Assert.Equal($"False y has commits not on {golden}", Settle(pre119, facts with { Stream = static (_, _) => null }));
        // negative (Amendment 3): a stream whose base is a bare commit id keeps golden, as stream-done does
        var shaBase = JsonText.Parse($"{{\"base\":\"{RealGit("rev-parse", "run15")}\"}}");
        Assert.Equal($"False y has commits not on {golden}", Settle(pre119, facts with { Stream = (_, _) => shaBase }));
        // Amendment 2: a 2.0.118 card (team-only key) takes its stream from the text's "<team>/<stream> is closing with" scope
        var text118 = $"proj/s is closing with 1 branch(es) not on {golden}: y (1 commits). Keep, merge, or abandon?";
        var pre118 = System.Text.RegularExpressions.Regex.Replace(legacy, "\"question\":\"proj/s closed with [^\"]*\"", $"\"question\":\"{text118}\"");
        Assert.NotEqual(legacy, pre118);
        Assert.Equal("True all 1 branches are on run15", Settle(pre118));
        // negative: a 2.0.118 scope that names no stream stays judged against golden
        Assert.Equal($"False y has commits not on {golden}", Settle(pre118.Replace("proj/s is closing", "proj is closing", StringComparison.Ordinal)));
        // negative: the recorded target deleted is "could not tell", never a fallback to golden; a stream base that no longer resolves keeps
        // golden, as stream-done does (Amendment 3)
        RealGit("branch", "-D", "run15");
        Assert.Equal("False could not tell: run15 does not resolve", Settle(line));
        Assert.Equal($"False y has commits not on {golden}", Settle(pre119));
    }

    private static readonly string[] XY = ["x", "y"];

    /// <summary>
    /// ah2-1544: an open close-time question parked before 2.0.118 (a stream-scoped key, no branch list) counts: its text names y, so b asks only
    /// about x. Negative: an answered old question naming x does not suppress x.
    /// </summary>
    [Fact]
    public void AnOpenPre118CloseQuestionCountsByItsTextAndNegativeAnAnsweredOneDoesNot()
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
            Assert.Null(graph.Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "b", "orchestrator@proj", [.. XY.SelectMany(br => new[] { new Ah.Hierarchy.PlanInput("on-" + br, "add", br), new Ah.Hierarchy.PlanInput("on-" + br, "done", Branch: br) })]).Refused);
        };
        var (open, openOut, openErr) = Roster("stream-open", "b", "--team", "proj", "--orchestrator-pid", Self);
        Assert.True(open == 0, openOut + openErr);

        var tree = StreamRecord("b").Member("worktree")!.Value.AsString();
        foreach (var br in new[] { "x", "y" })
        {
            File.WriteAllText(Path.Combine(tree, br + ".txt"), br);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "add", br + ".txt"], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "-c", "user.name=t", "-c", "user.email=t@example.test", "-c", "commit.gpgsign=false", "commit", "-q", "-m", br], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "branch", br], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
            Assert.Equal(0, RealRunner().Run(new Ah.Abstractions.ProcessRequest(["git", "-C", tree, "reset", "-q", "--hard", "HEAD~1"], Timeout: TimeSpan.FromSeconds(30))).ExitCode);
        }

        // the two old questions, as 2.0.116 parked them: no unshipped_branches
        var calls = ComposeServices().Hierarchy.StateCalls;
        void Old(string id, string scope, string list)
        {
            var question = new JsonObject { ["question"] = $"{scope} is closing with 1 branch(es) not on main: {list}. Keep, merge, or abandon?", ["header"] = $"Unshipped work at close: {scope}", ["multiSelect"] = false, ["options"] = new JsonArray() };
            var line = Ah.Hierarchy.ParkedQuestions.ParkedLine(id, "2026-12-09T12:00:00.000Z", string.Empty, null, null, 0, question, "ah:unshipped", "Keep the branches");
            line["unshipped_key"] = $"unshipped-close:{Project}:{scope}:{id}digest";
            calls.AppendParkedQuestion(Hierarchy, line, new Ah.Abstractions.StateCallOptions(OperationId: "seed:" + id));
        }

        Old("q90", "proj/old", "y (1 commits)");
        Old("q91", "proj", "x (1 commits)");
        Ah.Hierarchy.ParkedQuestions.Answer(calls, Hierarchy, "q91", "2026-12-10T12:00:00.000Z", ["Keep the branches"], "decision-answer", "ans:q91");

        var (bCode, bOut, bErr) = Roster("stream-done", "b", "--team", "proj");
        Assert.True(bCode == 0, bOut + bErr);
        var all = CloseQuestions();
        Assert.True(all.Count == 3, string.Join("\n", all) + "\n" + bErr);
        var asked = JsonText.Parse(all[^1]);
        Assert.Equal(["x"], asked.Member("unshipped_branches")!.Value.AsArray().Select(static b => b.AsString()));
        Assert.Contains("; 1 already asked as q90; closing anyway", bErr, StringComparison.Ordinal);
    }
}
