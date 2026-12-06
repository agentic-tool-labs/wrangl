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
        // A7.2: the -X theirs remerge conflicts, so the merge's own content is undecidable and the branch adds to golden: unknown, held
        Assert.Equal(ShipTier.Unknown, TierOf(listed, merge));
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

        // the branch listing holds the merge only as its own content (A7.2), and it does not clear
        Assert.All(HierarchyModule.ClassifyBranch(Runner, _repo, "main", "feat", TimeSpan.FromSeconds(30)).Commits.Where(x => x.Sha == merge), x => Assert.False(HierarchyModule.ShipClears(x.Tier)));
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
}
