using System.Text;
using Ah.Abstractions;
using Ah.Platform;

namespace Ah.Hierarchy.Tests;

/// <summary>
/// The one classifier of "is this commit shipped" (spec unshipped-tracking §3, §8, §10; slice S1 checks (a), (b), (c)) against a real git
/// repository built in a temp dir: golden <c>main</c>, branch <c>feat</c>.
/// </summary>
public sealed class ShipClassifierTests : IDisposable
{
    private static readonly IProcessRunner Runner = PlatformModule.CreateProcessRunner();
    private readonly string _repo = Directory.CreateTempSubdirectory("ah-ship-test-").FullName;

    public ShipClassifierTests()
    {
        Git("init", "-q", "-b", "main");
        for (var f = 'a'; f <= 'h'; f++)
        {
            Write(f + ".txt", string.Join('\n', Enumerable.Range(1, 12).Select(i => $"{f} line {i}")) + "\n");
        }

        Write("x.txt", "keep\nX\nkeep2\n");
        Commit("base");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_repo, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Git(params string[] argv)
    {
        var r = Runner.Run(new ProcessRequest(
            ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "-C", _repo, .. argv],
            Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
            Timeout: TimeSpan.FromSeconds(30)));
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', argv)}: {Encoding.UTF8.GetString(r.Stderr.Span)}");
        return Encoding.UTF8.GetString(r.Stdout.Span).Trim();
    }

    private void Write(string file, string text) => File.WriteAllText(Path.Combine(_repo, file), text);

    private void Edit(string file, int line, string to)
    {
        var lines = File.ReadAllLines(Path.Combine(_repo, file));
        lines[line - 1] = to;
        File.WriteAllText(Path.Combine(_repo, file), string.Join('\n', lines) + "\n");
    }

    private string Commit(string subject, string? author = null)
    {
        Git("add", "-A");
        if (author is null)
        {
            Git("commit", "-q", "-m", subject);
        }
        else
        {
            Git("commit", "-q", "-m", subject, "--author", author);
        }

        return Git("rev-parse", "HEAD");
    }

    /// <summary>The fixture of §10: one commit per tier on <c>feat</c>, golden's copies on <c>main</c>.</summary>
    private Dictionary<string, string> Build()
    {
        var c = new Dictionary<string, string>();
        Git("checkout", "-q", "-b", "feat");
        Edit("a.txt", 1, "a cherry");
        c["cherry"] = Commit("cherry me");
        Edit("b.txt", 1, "b squashed");
        c["squash1"] = Commit("part one");
        Edit("c.txt", 1, "c squashed");
        c["squash2"] = Commit("part two");
        Edit("d.txt", 1, "d mine");
        c["twin"] = Commit("Same subject");
        Edit("e.txt", 1, "e mine");
        c["otherAuthor"] = Commit("Shared subject", "O <other@example.invalid>");
        Edit("f.txt", 1, "f mine");
        Edit("g.txt", 1, "g mine");
        c["subset"] = Commit("Subset subject");
        Edit("h.txt", 1, "h fix");
        c["fixup"] = Commit("fixup! something");
        Write("x.txt", "keep\nkeep2\n");
        c["revert"] = Commit("Revert \"X\"");
        Write("y.txt", "plain\n");
        c["plain"] = Commit("plain work");

        Git("checkout", "-q", "main");
        Git("cherry-pick", "-x", c["cherry"]); // -x: another message, so never the same sha even within one second
        Edit("b.txt", 1, "b squashed");
        Edit("c.txt", 1, "c squashed");
        Edit("a.txt", 12, "a other change");
        c["squashOnMain"] = Commit("squash of feat");
        Edit("d.txt", 1, "d theirs");
        Edit("h.txt", 12, "h theirs");
        c["twinOnMain"] = Commit("Same subject");
        Edit("e.txt", 1, "e theirs");
        Commit("Shared subject");
        Edit("f.txt", 1, "f theirs");
        Commit("Subset subject");
        Edit("h.txt", 1, "h theirs fix");
        Commit("fixup! something");
        return c;
    }

    private static ShipTier TierOf(ShipBranch b, string sha) => b.Commits.Single(x => x.Sha == sha).Tier;

    /// <summary>
    /// wrangl #132 F3: feat (commit 2 rewrites commit 1's line) squash-merged under another subject, then main edits those lines again: every
    /// commit clears; negative: one more commit on feat that is not on main is not covered.
    /// </summary>
    [Fact]
    public void ASquashMergedBranchClearsAfterGoldenEditsItAndNegativeANewCommitDoesNot()
    {
        SquashFeat();

        var b = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30));
        Assert.Null(b.Failure);
        Assert.Equal(3, b.Commits.Count);
        Assert.All(b.Commits, x => Assert.True(HierarchyModule.ShipClears(x.Tier), $"{x.Subject}: {x.Tier}"));

        Git("checkout", "-q", "feat");
        Edit("c.txt", 3, "c not on main");
        var extra = Commit("feat four");
        Git("checkout", "-q", "main");
        Assert.False(HierarchyModule.ShipCovered(TierOf(HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30)), extra)));
    }

    /// <summary>wrangl #132 F3 (review round 1): a history-walk run that times out falls through to the per-commit tiers and never fails the branch.</summary>
    [Fact]
    public void AHistoryWalkTimeoutDoesNotFailTheBranch()
    {
        SquashFeat();

        var b = HierarchyModule.ClassifyBranch(new MergeTreeTimesOut(), _repo, "main", "feat", TimeSpan.FromSeconds(30));

        Assert.Null(b.Failure);
        Assert.Equal(3, b.Commits.Count);
    }

    private sealed class MergeTreeTimesOut : IProcessRunner
    {
        public ProcessResult Run(ProcessRequest request) =>
            request.Argv.Contains("merge-tree") ? new ProcessResult(null, null, true, false, default, default) : Runner.Run(request);
    }

    /// <summary>feat: commit 2 rewrites commit 1's line, commit 3 another file; squash-merged to main under a PR subject, then main edits that line again.</summary>
    private void SquashFeat()
    {
        Git("checkout", "-q", "-b", "feat");
        Edit("a.txt", 3, "a feat one");
        Commit("feat one");
        Edit("a.txt", 3, "a feat two");
        Commit("feat two");
        Edit("b.txt", 3, "b feat three");
        Commit("feat three");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--squash", "feat");
        Commit("Add the feature (#12)");
        Edit("a.txt", 3, "a main later");
        Commit("main later");
    }

    [Fact]
    public void EachTierIsFoundAndTheNegativesStayUnshipped()
    {
        var c = Build();
        var b = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30));
        Assert.Null(b.Failure);
        Assert.Equal(ShipTier.Cherry, TierOf(b, c["cherry"]));
        Assert.Equal(ShipTier.Present, TierOf(b, c["squash1"]));
        Assert.Equal(ShipTier.Present, TierOf(b, c["squash2"]));
        Assert.Equal(ShipTier.Twin, TierOf(b, c["twin"]));
        Assert.Equal(c["twinOnMain"], b.Commits.Single(x => x.Sha == c["twin"]).Twin);
        Assert.Equal(ShipTier.Unshipped, TierOf(b, c["otherAuthor"])); // same subject, other author: not T4
        Assert.Equal(ShipTier.Unshipped, TierOf(b, c["subset"])); // golden's paths a strict subset: not T4
        Assert.Equal(ShipTier.Unshipped, TierOf(b, c["fixup"])); // generic subject: not T4
        Assert.Equal(ShipTier.Unshipped, TierOf(b, c["revert"])); // Revert "X" while golden has X
        Assert.Equal(ShipTier.Unshipped, TierOf(b, c["plain"]));
        Assert.Equal(9, b.Commits.Count);
    }

    [Fact]
    public void T3NeedsTheForwardDiffToFailAndARevertNeverReadsPresent()
    {
        // r.txt: two identical blocks, so a one-line hunk finds a match in either (padded: git anchors a hunk at a file's first or last line)
        var block = "r1\nr2\nr3\nA\nr4\nr5\nr6\n";
        Write("r.txt", "t1\nt2\nt3\nt4\n" + block + "--\n" + block + "e1\ne2\ne3\ne4\n");
        Write("q.txt", "q1\nq2\nq3\n");
        Commit("blocks");
        Git("checkout", "-q", "-b", "feat");
        Edit("r.txt", 8, "B");
        var both = Commit("first block"); // golden has an A block and a B block: the diff applies both ways
        Edit("q.txt", 2, "Q");
        Commit("add Q");
        Edit("q.txt", 2, "q2");
        var revert = Commit("Revert \"add Q\""); // golden lacks Q: the reverse applies, the forward does not
        Edit("q.txt", 2, "Q");
        Commit("add Q again");
        Edit("q.txt", 2, "q2");
        Git("add", "-A");
        Git("commit", "-q", "-m", "Undo Q", "-m", "This reverts commit 1234567.");
        var unmarked = Git("rev-parse", "HEAD");
        Git("checkout", "-q", "main");
        Edit("r.txt", 16, "B");
        Write("z.txt", "z\n"); // another patch-id than feat's, so not T2
        Commit("second block");

        var b = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30));
        Assert.Null(b.Failure);
        Assert.Equal(ShipTier.Unshipped, TierOf(b, both));
        Assert.Equal(ShipTier.Unshipped, TierOf(b, revert));
        Assert.Equal(ShipTier.Unshipped, TierOf(b, unmarked));
    }

    [Fact]
    public void AnAncestorIsShippedAndAMergeOffGoldenIsItsOwnCommits()
    {
        var c = Build();
        var baseSha = Git("rev-parse", "main~6");
        Git("checkout", "-q", "feat");
        Git("merge", "-q", "--no-ff", "--no-edit", "-X", "theirs", "main");
        var merge = Git("rev-parse", "HEAD");

        // Amendment 4 (C1): a merge not on golden never clears; it reads as its commits not on golden
        var listed = HierarchyModule.ClassifyCommits(Runner, _repo, "main", [baseSha, merge], TimeSpan.FromSeconds(30));
        Assert.Null(listed.Failure);
        Assert.Equal(ShipTier.Shipped, TierOf(listed, baseSha));
        // A7.2 as amended by check-fixes (ah2-1244): the remerge conflicts, and the merge is judged by its resolution; -X theirs took golden's
        // side of every conflict, so golden holds the resolved lines with their context: present
        Assert.Equal(ShipTier.Present, TierOf(listed, merge));
        Assert.Equal(ShipTier.Unshipped, TierOf(listed, c["plain"]));
        Assert.Equal(ShipTier.Twin, TierOf(listed, c["twin"]));
        Assert.Equal(ShipTier.Cherry, TierOf(listed, c["cherry"])); // the expansion still runs T2 (re-review F1)
        Assert.False(HierarchyModule.ShipClears(ShipTier.Merge));

        // the negative: a merge that is on golden is T1
        Git("checkout", "-q", "-b", "side", "main");
        Write("side.txt", "s\n");
        Commit("side work");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--no-ff", "--no-edit", "side");
        var onGolden = Git("rev-parse", "HEAD");
        Assert.Equal(ShipTier.Shipped, TierOf(HierarchyModule.ClassifyCommits(Runner, _repo, "main", [onGolden], TimeSpan.FromSeconds(30)), onGolden));

        // the branch listing holds the merge only as its own content (A7.2): its resolution, golden's side, is on golden (check-fixes, ah2-1244)
        Assert.Equal(ShipTier.Present, Assert.Single(HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30)).Commits, x => x.Sha == merge).Tier);
    }

    [Fact]
    public void TheCommitsTierIsChosenNotAnotherOne()
    {
        // an unmarked revert-like commit (removes X, no Revert subject): its reverse would re-add X, which golden already has → unshipped
        Git("checkout", "-q", "-b", "feat");
        Write("x.txt", "keep\nkeep2\n");
        var drop = Commit("Drop X");
        Git("checkout", "-q", "main");
        var b = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30));
        Assert.Equal(ShipTier.Unshipped, TierOf(b, drop));
    }

    [Fact]
    public void OnlyT1ToT3ClearAnItemAndT4CountsForOrphansOnly()
    {
        Assert.True(HierarchyModule.ShipClears(ShipTier.Present));
        Assert.False(HierarchyModule.ShipClears(ShipTier.Twin));
        Assert.True(HierarchyModule.ShipCovered(ShipTier.Twin));
        Assert.False(HierarchyModule.ShipCovered(ShipTier.Unknown));
        Assert.False(HierarchyModule.ShipCovered(ShipTier.Unshipped));
    }

    [Fact]
    public void T3NeverTouchesTheRepositoryIndexOrWorkTree()
    {
        Build();
        Git("checkout", "-q", "feat");
        var index = File.ReadAllBytes(Path.Combine(_repo, ".git", "index"));
        var status = Git("status", "--porcelain");
        _ = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30));
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(_repo, ".git", "index")));
        Assert.Equal(status, Git("status", "--porcelain"));
    }

    [Fact]
    public void TheGitHelperRunsOnlyTheReadOnlyListAndATempIndex()
    {
        // an ah-ship-* temp dir no live pass made is refused (review F5); a pass's own dir is accepted, as every T3 fixture shows
        var temp = Path.Combine(Path.GetTempPath(), "ah-ship-x", "index");
        Assert.NotNull(HierarchyModule.RawGitRefusal(temp, ["apply", "--cached", "--check", "-R"]));
        Assert.NotNull(HierarchyModule.RawGitRefusal(Path.Combine(_repo, "index"), ["read-tree", "abc"])); // this test's own ah-ship-test-* dir
        Assert.Null(HierarchyModule.RawGitRefusal(null, ["merge-tree", "--write-tree", "a", "b"]));
        Assert.Null(HierarchyModule.RawGitRefusal(null, ["log", "-1"]));

        Assert.NotNull(HierarchyModule.RawGitRefusal(Path.Combine(_repo, ".git", "index"), ["read-tree", "abc"])); // the real index
        Assert.NotNull(HierarchyModule.RawGitRefusal(Path.Combine(Path.GetTempPath(), "other", "index"), ["read-tree", "abc"])); // temp, not ours
        Assert.NotNull(HierarchyModule.RawGitRefusal(temp, ["apply", "--cached", "-R"])); // no --check: would write the index
        Assert.NotNull(HierarchyModule.RawGitRefusal(temp, ["apply", "--check"])); // no --cached: reads the work tree
        Assert.NotNull(HierarchyModule.RawGitRefusal(null, ["read-tree", "abc"])); // read-tree into the real index
        Assert.NotNull(HierarchyModule.RawGitRefusal(null, ["merge-tree", "a", "b"]));
        Assert.NotNull(HierarchyModule.RawGitRefusal(null, ["update-ref", "refs/heads/x", "abc"]));
        Assert.NotNull(HierarchyModule.RawGitRefusal(temp, ["log"])); // an index on a command that does not need one
        Assert.NotNull(HierarchyModule.RawGitRefusal(null, ["worktree", "remove", "x"]));
    }

    [Fact]
    public void AnUnresolvedGoldenOrASpentBudgetFailsTheWholeCheck()
    {
        Build();
        Assert.Equal("golden-unresolved", HierarchyModule.ClassifyBranch(Runner, _repo, "nope", "feat", TimeSpan.FromSeconds(30)).Failure);
        Assert.Equal("golden-unresolved", HierarchyModule.ClassifyBranch(Runner, _repo, string.Empty, "feat", TimeSpan.FromSeconds(30)).Failure);
        Assert.Equal("budget", HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.Zero).Failure);
    }

    [Fact]
    public void ACommitGitCannotReadIsUnknown()
    {
        Build();
        var listed = HierarchyModule.ClassifyCommits(Runner, _repo, "main", [new string('f', 40)], TimeSpan.FromSeconds(30));
        Assert.Equal(ShipTier.Unknown, listed.Commits.Single().Tier);
    }

    [Fact]
    public void TheCherryFallbackNeverCountsFewerUnshippedThanTheClassifier()
    {
        Build();
        var (plus, failure) = HierarchyModule.CherryPlus(Runner, _repo, "main", "feat");
        Assert.Null(failure);
        var verb = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30)).Commits.Count(x => !HierarchyModule.ShipCovered(x.Tier));
        Assert.True(plus.Count >= verb, $"fallback {plus.Count} < classifier {verb}");
        Assert.Equal(8, plus.Count);
        Assert.Equal(5, verb);
    }

    [Fact]
    public void DriftListsTheGoldenCommitOnASharedFileAndNegativeNotOneOnAnotherFile()
    {
        var c = Build();
        var drift = HierarchyModule.ShipDriftOf(Runner, _repo, "main", "feat");
        Assert.Null(drift.Failure);
        Assert.Equal(6, drift.Behind);
        Assert.Contains(c["twinOnMain"], drift.GoldenCommits);
        Assert.Contains("d.txt", drift.Files);
        Git("checkout", "-q", "main");
        Write("z.txt", "unrelated\n");
        var unrelated = Commit("unrelated");
        Assert.DoesNotContain(unrelated, HierarchyModule.ShipDriftOf(Runner, _repo, "main", "feat").GoldenCommits);
        Assert.NotNull(drift.Conflict);
    }

    [Fact]
    public void HeadsListLocalBranchesAndDetachedTreesButNotGoldenOrArchives()
    {
        Build();
        Git("update-ref", "refs/archive/2026-12-05/old", "main");
        var tree = Path.Combine(Path.GetTempPath(), "ah-ship-wt-" + Guid.NewGuid().ToString("N"));
        Git("worktree", "add", "-q", "--detach", tree, "feat");
        try
        {
            var heads = HierarchyModule.ShipHeads(Runner, _repo, "main")!;
            Assert.Contains(heads, h => h.Branch == "feat");
            Assert.DoesNotContain(heads, h => h.Branch == "main");
            Assert.DoesNotContain(heads, h => h.Branch.Contains("archive", StringComparison.Ordinal));
            Assert.Contains(heads, h => h.Branch.StartsWith("detached:", StringComparison.Ordinal) && h.Branch.EndsWith(Path.GetFileName(tree), StringComparison.Ordinal));
        }
        finally
        {
            Git("worktree", "remove", "--force", tree);
        }
    }

    /// <summary>1yjk F1: a recorded merge whose second parent is an evil merge off golden is held by the nested merge's own content.</summary>
    [Fact]
    public void ANestedEvilMergeInARecordedMergeIsUnshipped()
    {
        var b = Git("rev-parse", "HEAD");
        Git("checkout", "-q", "-b", "side", b);
        Edit("b.txt", 2, "side");
        Commit("side work");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--no-ff", "-m", "take side", "side");
        Git("checkout", "-q", "-b", "evil", b);
        Git("merge", "-q", "--no-ff", "--no-commit", "side");
        Edit("h.txt", 5, "evil");
        Commit("merge side");
        var nested = Git("rev-parse", "HEAD");
        Git("checkout", "-q", "-b", "outer", "main");
        Git("merge", "-q", "--no-ff", "-m", "take evil", "evil");
        var outer = Git("rev-parse", "HEAD");

        var listed = HierarchyModule.ClassifyCommits(Runner, _repo, "main", [outer], TimeSpan.FromSeconds(30));
        Assert.Equal(ShipTier.Unshipped, TierOf(listed, nested));
        Assert.DoesNotContain(listed.Commits, c => c.Sha == outer); // the outer merge has no own content
    }

    /// <summary>A12.2: the stream's branch, then ah/&lt;ref slug&gt;; never ah/&lt;item id&gt;.</summary>
    [Fact]
    public void TheBranchIsTheStreamsThenTheRefSlugsAndNegativeNeverTheItemId()
    {
        Git("branch", "ah/s1");
        Git("branch", "ah/foo");
        Git("branch", "ah/a");
        var hints = new ShipBranchHints("ah/s1", "foo", []);
        Assert.Equal("ah/s1", HierarchyModule.ShipItemBranch(Runner, _repo, null, hints, null, "main"));
        Git("branch", "-D", "ah/s1");
        Assert.Equal("ah/foo", HierarchyModule.ShipItemBranch(Runner, _repo, null, hints, null, "main"));
        Git("branch", "-D", "ah/foo");
        Assert.Null(HierarchyModule.ShipItemBranch(Runner, _repo, null, hints, null, "main"));
    }

    /// <summary>A7.2 / S11: a merge's own content, four cases in one repository.</summary>
    [Fact]
    public void AMergeClearsOnlyWhenItsOwnContentIsOnGolden()
    {
        var b = Git("rev-parse", "HEAD");

        // (a) evil merge: a side branch already on golden, merged with an extra edit golden never got → unshipped
        Git("checkout", "-q", "-b", "side", b);
        Edit("b.txt", 2, "side");
        Commit("side work");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--no-ff", "-m", "take side", "side");
        Git("checkout", "-q", "-b", "evil", b);
        Git("merge", "-q", "--no-ff", "--no-commit", "side");
        Edit("h.txt", 5, "evil");
        Commit("merge side");
        var evil = Git("rev-parse", "HEAD");

        // (b) clean catch-up merge, the branch's commit on golden → clears
        Git("checkout", "-q", "-b", "catch", b);
        Edit("c.txt", 2, "catch");
        Commit("catch work");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--no-ff", "-m", "take catch", "catch");
        Edit("d.txt", 2, "golden moves on");
        Commit("golden moves on");
        Git("checkout", "-q", "catch");
        Git("merge", "-q", "--no-ff", "-m", "catch up", "main");

        // (c) conflicted merge whose resolution golden also made → clears through the whole-branch test
        Git("checkout", "-q", "-b", "cf", b);
        Edit("e.txt", 3, "cf");
        Commit("cf work");
        Git("checkout", "-q", "-b", "other", b);
        Edit("e.txt", 3, "other");
        Commit("other work");
        Git("checkout", "-q", "main");
        Git("merge", "-q", "--no-ff", "-m", "take cf", "cf");
        Resolve("other", "resolved");
        Git("checkout", "-q", "cf");
        Resolve("other", "resolved");

        // (d) octopus merge of work golden never got → unshipped (unknown)
        Git("checkout", "-q", "-b", "s1", b);
        Edit("f.txt", 4, "s1");
        Commit("s1 work");
        Git("checkout", "-q", "-b", "s2", b);
        Edit("g.txt", 4, "s2");
        Commit("s2 work");
        Git("checkout", "-q", "-b", "oct", b);
        Git("merge", "-q", "--no-ff", "-m", "octopus", "s1", "s2");

        ShipCommit Merge(string branch) => HierarchyModule.ClassifyBranch(Runner, _repo, "main", branch, TimeSpan.FromSeconds(30)).Commits.Single(c => c.Subject is "merge side" or "octopus" || c.Subject.StartsWith("Merge", StringComparison.Ordinal));
        Assert.Equal(ShipTier.Unshipped, Merge("evil").Tier);
        Assert.Equal(ShipTier.Unshipped, HierarchyModule.ClassifyCommits(Runner, _repo, "main", [evil], TimeSpan.FromSeconds(30)).Commits.Single(c => c.Sha == evil).Tier);
        Assert.All(HierarchyModule.ClassifyBranch(Runner, _repo, "main", "catch", TimeSpan.FromSeconds(30)).Commits, c => Assert.True(HierarchyModule.ShipClears(c.Tier), c.Subject));
        Assert.Equal(ShipTier.Present, Merge("cf").Tier);
        Assert.Equal(ShipTier.Unknown, Merge("oct").Tier);

        void Resolve(string branch, string text)
        {
            _ = Runner.Run(new ProcessRequest(
                ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-C", _repo, "merge", "-q", "--no-ff", "--no-commit", branch],
                Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
                Timeout: TimeSpan.FromSeconds(30)));
            Edit("e.txt", 3, text);
            Git("add", "-A");
            Git("commit", "-q", "--no-edit");
        }
    }

    /// <summary>
    /// check-fixes (ah2-1244, A7.2 step 3 as amended): a conflicted merge is judged by its resolution against golden, while golden has moved on
    /// elsewhere so the whole-branch test conflicts. (e) the resolution on golden → Present; (f) one resolved line not on golden → Unshipped;
    /// (g) the remerge failing (exit 128), or exit 1 with no tree id or with its output cut → the undecidable path (Unknown here).
    /// </summary>
    [Fact]
    public void AConflictedMergeIsJudgedByItsResolutionAndNegativeAFailedRemergeIsUndecidable()
    {
        var b = Git("rev-parse", "HEAD");

        // (e) e1 and e2 conflict on a.txt line 6; the merge resolves it; golden makes the same resolution and moves on on a.txt line 1
        Conflicted("e", "a.txt", 6, ["e resolved"], 1);
        Edit("a.txt", 6, "e resolved");
        Commit("golden takes the resolution");

        // (f) the same on c.txt, but the resolution also changes line 9 and golden takes only line 8
        Conflicted("f", "c.txt", 8, ["f resolved", "f extra"], 1);
        Edit("c.txt", 8, "f resolved");
        Commit("golden takes half the resolution");

        Assert.Equal(ShipTier.Present, MergeOf(Runner, "ce").Tier);
        Assert.Equal(ShipTier.Unshipped, MergeOf(Runner, "cf").Tier);

        // (g) the remerge of the parents fails, or exits 1 with no tree id or cut output: undecidable, and the whole-branch test conflicts
        var golden = Git("rev-parse", "main");
        var remergeTree = RemergeTree(Git("rev-parse", "ce^1"), Git("rev-parse", "ce^2"));
        Assert.Equal(ShipTier.Unknown, MergeOf(Remerge(golden, new ProcessResult(128, null, false, false, default, Encoding.UTF8.GetBytes("fatal: x"))), "ce").Tier);
        Assert.Equal(ShipTier.Unknown, MergeOf(Remerge(golden, new ProcessResult(1, null, false, false, Encoding.UTF8.GetBytes("not a tree\n"), default)), "ce").Tier);
        Assert.Equal(ShipTier.Unknown, MergeOf(Remerge(golden, new ProcessResult(1, null, false, true, Encoding.UTF8.GetBytes(remergeTree + "\n"), default)), "ce").Tier);

        // the nearest match: exit 1 whose output is whole and starts with the tree id is judged, as with the real runner
        Assert.Equal(ShipTier.Present, MergeOf(Remerge(golden, new ProcessResult(1, null, false, false, Encoding.UTF8.GetBytes(remergeTree + "\n"), default)), "ce").Tier);

        // merge-tree exits 1 on the conflict, so it is read here without the exit-0 assert of Git()
        string RemergeTree(string p1, string p2) =>
            Encoding.UTF8.GetString(Runner.Run(new ProcessRequest(["git", "-C", _repo, "merge-tree", "--write-tree", p1, p2], Timeout: TimeSpan.FromSeconds(30))).Stdout.Span).Split('\n')[0];

        ShipCommit MergeOf(IProcessRunner runner, string branch) =>
            HierarchyModule.ClassifyBranch(runner, _repo, "main", branch, TimeSpan.FromSeconds(30)).Commits.Single(c => c.Subject.StartsWith("Merge", StringComparison.Ordinal));

        // branches <p>1 and <p>2 from b change <file> line <line> two ways, and <p>1 also line <other>; c<p> merges <p>2 into <p>1 with <resolved>;
        // golden then changes line <other> its own way, so the branch no longer merges cleanly into golden
        void Conflicted(string p, string file, int line, string[] resolved, int other)
        {
            Git("checkout", "-q", "-b", p + "1", b);
            Edit(file, line, p + "1");
            Edit(file, other, p + "1 extra");
            Commit(p + "1 work");
            Git("checkout", "-q", "-b", p + "2", b);
            Edit(file, line, p + "2");
            Commit(p + "2 work");
            Git("checkout", "-q", "-b", "c" + p, p + "1");
            _ = Runner.Run(new ProcessRequest(
                ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-C", _repo, "merge", "-q", "--no-ff", "--no-commit", p + "2"],
                Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
                Timeout: TimeSpan.FromSeconds(30)));
            var lines = File.ReadAllLines(Path.Combine(_repo, file)).ToList();
            var start = lines.FindIndex(static l => l.StartsWith("<<<<<<<", StringComparison.Ordinal));
            var end = lines.FindIndex(static l => l.StartsWith(">>>>>>>", StringComparison.Ordinal));
            lines.RemoveRange(start, end - start + 1);
            lines.Insert(start, resolved[0]);
            for (var i = 1; i < resolved.Length; i++)
            {
                lines[start + i] = resolved[i];
            }

            File.WriteAllText(Path.Combine(_repo, file), string.Join('\n', lines) + "\n");
            Git("add", "-A");
            Git("commit", "-q", "--no-edit");
            Git("checkout", "-q", "main");
            Edit(file, other, "golden " + p);
            Commit("golden moves on " + p);
        }
    }

    /// <summary>conflict-merge-shipped (ah2-1244, adr-131): a resolution that only keeps both sides has no own content; one that drops a side has.</summary>
    [Fact]
    public void AMergeKeepingBothSidesIsJudgedByItsCommitsAndNegativeOneDroppingASideIsUnshipped()
    {
        Git("checkout", "-q", "-b", "k1");
        Edit("a.txt", 6, "k1");
        var k1 = Commit("k1 work");
        Git("checkout", "-q", "-b", "k2", "main");
        Edit("a.txt", 6, "k2");
        var k2 = Commit("k2 work");

        Merge("both", "k2\nk1");
        Merge("one", "k1");

        var both = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "both", TimeSpan.FromSeconds(30));
        Assert.Null(both.Failure);
        Assert.Equal(
            new[] { (k1, ShipTier.Unshipped), (k2, ShipTier.Unshipped) }.Order(),
            both.Commits.Select(static c => (c.Sha, c.Tier)).Order());

        var one = HierarchyModule.ClassifyBranch(Runner, _repo, "main", "one", TimeSpan.FromSeconds(30));
        Assert.Equal(ShipTier.Unshipped, one.Commits.Single(c => c.Sha == Git("rev-parse", "one")).Tier);

        // merges k2 into k1 on a new branch, line 6 resolved to <resolved>
        void Merge(string branch, string resolved)
        {
            Git("checkout", "-q", "-b", branch, "k1");
            _ = Runner.Run(new ProcessRequest(
                ["git", "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-C", _repo, "merge", "-q", "--no-ff", "--no-commit", "k2"],
                Environment: new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_SYSTEM"] = "/dev/null" },
                Timeout: TimeSpan.FromSeconds(30)));
            Git("checkout", "--ours", "a.txt");
            Edit("a.txt", 6, resolved);
            Git("add", "-A");
            Git("commit", "-q", "--no-edit");
        }
    }

    private const string PlainHeader = "diff --git a/f b/f\nindex 1..2 100644\n--- a/f\n+++ b/f\n@@ -1,9 +1,9 @@\n";
    private const string KeptBoth = PlainHeader + " top\n-<<<<<<< x\n one\n-=======\n two\n->>>>>>> y\n";

    /// <summary>Each condition of <see cref="HierarchyModule.KeepsBothSides"/> with the nearest diff that must not match.</summary>
    [Theory]
    [InlineData(true, KeptBoth)]
    [InlineData(true, KeptBoth + KeptBoth)]
    [InlineData(true, PlainHeader + "-<<<<<<< x\n-one\n-=======\n two\n->>>>>>> y\n+\n+one\n")] // reordered, a blank line added
    [InlineData(true, PlainHeader + "-<<<<<<< x\n--- one\n-=======\n two\n->>>>>>> y\n+-- one\n")] // "--- one" in a hunk is a removed line
    [InlineData(false, "")]
    [InlineData(false, "warning: x\n" + KeptBoth)]
    [InlineData(false, "diff --git a/f b/f\nold mode 100644\nnew mode 100755\nindex 1..2\n--- a/f\n+++ b/f\n@@ -1,5 +1,2 @@\n-<<<<<<< x\n one\n-=======\n two\n->>>>>>> y\n")]
    [InlineData(false, PlainHeader + "-one\n two\n+one\n")] // reordered with no conflict in the file
    [InlineData(false, PlainHeader + "-<<<<<<< x\n one\n-=======\n two\n-=======\n three\n->>>>>>> y\n")] // unequal markers
    [InlineData(false, PlainHeader + "-<<<<<<< x\n-=======\n two\n->>>>>>> y\n")] // an empty side
    [InlineData(false, PlainHeader + "-<<<<<<< x\n-one\n-=======\n two\n->>>>>>> y\n")] // a line dropped
    [InlineData(false, PlainHeader + "-<<<<<<< x\n one\n-=======\n two\n->>>>>>> y\n+three\n")] // a line added
    [InlineData(false, PlainHeader + "-<<<<<<< x\n-one\n-=======\n two\n->>>>>>> y\n+ one\n")] // indentation changed
    [InlineData(false, PlainHeader + "-<<<<<<< x\n-same\n one\n-=======\n same\n two\n->>>>>>> y\n")] // a line on both sides folded into one
    [InlineData(false, KeptBoth + "\\ No newline at end of file\n")]
    [InlineData(false, KeptBoth + PlainHeader + "-one\n+edited\n")] // a hand edit in another file
    [InlineData(false, PlainHeader + "-<<<<<<< x\n-\uFFFD\n-=======\n two\n->>>>>>> y\n+\uFFFD\n")] // bytes that are not UTF-8
    [InlineData(false, PlainHeader + "-<<<<<<< x\n one\n-||||||| b\n-base\n-=======\n two\n->>>>>>> y\n")] // diff3, the base dropped
    public void KeepsBothSidesMatchesOnlyAPlainKeepBothDiff(bool expected, string diff) =>
        Assert.Equal(expected, HierarchyModule.KeepsBothSides(diff));

    /// <summary>The real runner, except that the remerge of a merge's two parents (a merge-tree not naming golden) returns <paramref name="result"/>.</summary>
    private static FakeRemerge Remerge(string golden, ProcessResult result) => new(golden, result);

    private sealed class FakeRemerge(string golden, ProcessResult result) : IProcessRunner
    {
        public ProcessResult Run(ProcessRequest request) =>
            request.Argv.Contains("merge-tree") && !request.Argv.Contains(golden) ? result : Runner.Run(request);
    }
}
