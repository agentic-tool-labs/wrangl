using System.Diagnostics;
using System.Text;
using Ah.Abstractions;

namespace Ah.Hierarchy;

/// <summary>
/// How a commit stands against the integration branch (spec unshipped-tracking §3): first tier that matches wins. <c>Shipped</c> T1,
/// <c>Cherry</c> T2, <c>Present</c> T3 and <c>Twin</c> T4 are not unshipped; <c>Unknown</c> (a git call failed) counts as unshipped;
/// <c>Merge</c> marks a merge commit not on golden and never clears; its own commits not on golden are classified instead (Amendment 4).
/// </summary>
public enum ShipTier
{
    Shipped,
    Cherry,
    Present,
    Twin,
    Unshipped,
    Unknown,
    Merge,
}

/// <summary>One classified commit: its full sha, subject, tier, and for <see cref="ShipTier.Twin"/> the golden commit it twins.</summary>
public sealed record ShipCommit(string Sha, string Subject, ShipTier Tier, string? Twin = null);

/// <summary>
/// A classification pass: golden's sha, the tip classified (empty for a list of commits), every commit classified (oldest first), and why
/// the whole check could not finish (<c>golden-unresolved</c>, <c>git-error &lt;exit&gt;</c>, <c>budget</c>), null when it did.
/// </summary>
public sealed record ShipBranch(string GoldenSha, string Tip, IReadOnlyList<ShipCommit> Commits, string? Failure);

/// <summary>
/// A12.2: what the caller knows of an item's branch beyond its record: the stream record's branch (checklist items), the request slug of
/// the item's first ref that has one, and the commits <c>work_log</c> recorded for it.
/// </summary>
public sealed record ShipBranchHints(string? StreamBranch = null, string? RefSlug = null, IReadOnlyList<string>? LoggedCommits = null);

/// <summary>
/// A held branch's drift against golden (§8): commits golden has that the branch lacks, the files both sides changed since their merge
/// base, golden's commits that touch them, and whether a merge would conflict (null when git could not tell).
/// </summary>
public sealed record ShipDrift(int Behind, IReadOnlyList<string> Files, IReadOnlyList<string> GoldenCommits, bool? Conflict, string? Failure);

/// <summary>A local branch or a detached work-tree HEAD the unshipped check enumerates: its name (<c>detached:&lt;path&gt;</c> when detached), tip and work tree.</summary>
public sealed record ShipHead(string Branch, string Tip, string? Worktree);

/// <summary>
/// unshipped-repair (ah2-1278): the outcome of one item's periodic re-check (§6.2 step 4). <c>Off</c>: no git; <c>Unverified</c>: git could not
/// classify; <c>Shipped</c>: nothing held (a done item is stamped, an unshipped one cleared); <c>Nothing</c>: an unshipped item with no
/// branch and no commit classified, never cleared on nothing; <c>Held</c>: commits not on golden.
/// </summary>
public enum ShipRecheckKind
{
    Off,
    Unverified,
    Shipped,
    Nothing,
    Held,
}

/// <summary>
/// One item's periodic re-check, shared by the watch's <c>Verify</c> and <c>ah work unshipped --recheck</c>: the outcome, the <c>ShipCheck</c>
/// it read, the item's own commits, every commit classified, the held ones, and the reason in words.
/// </summary>
public sealed record ShipRecheck(ShipRecheckKind Kind, Ah.Core.Json.JsonObject Check, IReadOnlyList<string> Own, IReadOnlyList<ShipCommit> Tiers, IReadOnlyList<string> Held, string Reason);

/// <summary>
/// ah2-1194: the one classifier of "is this commit shipped" (spec unshipped-tracking §3, Amendment 2 G1). Read-only git; a temporary index
/// for T3, never the repository's index or a work tree. The stream-done gate, the read verb, the write-path substitution and the watch all
/// call these.
/// </summary>
public static partial class HierarchyModule
{
    /// <summary>The time a write's classification may take (§4.7).</summary>
    public static readonly TimeSpan ShipBudget = TimeSpan.FromSeconds(5);

    /// <summary>The unshipped settings of hierarchy dir <paramref name="dir"/> (adr-120): its <c>agent-hierarchy.json</c>, then the user's.</summary>
    public static UnshippedSettings UnshippedSettingsOf(IFileReader files, string dir, string? userHome) => UnshippedConfig.Read(files, dir, userHome);

    /// <summary>The <c>unshipped</c> object of an <c>unship</c> row or a backlog <c>unship</c> arg.</summary>
    public static Ah.Core.Json.JsonObject UnshipJson(UnshipRecord record) => ProgressFormat.UnshipJson(record);

    /// <summary>The <c>why</c> a hold stores for <paramref name="why"/> as typed: free text gets the code of <paramref name="decider"/>; text that names a code is unchanged.</summary>
    public static string UnshipCodedWhy(string why, string decider) => ProgressFormat.CodedWhy(why, decider);

    /// <summary>The <c>abandon</c> object of a <c>drop</c> row or a backlog <c>abandon</c> arg.</summary>
    public static Ah.Core.Json.JsonObject AbandonJson(AbandonRecord record) => ProgressFormat.AbandonJson(record);

    /// <summary>The team file a team name maps to (the default team has none): the one spelling of that mapping.</summary>
    public static string? TeamFileOf(string team) => ProgressReader.TeamFileOf(team);

    /// <summary>Whether <paramref name="tier"/> lets an item close (T1–T3 only; a twin never closes an item, §3).</summary>
    public static bool ShipClears(ShipTier tier) => tier is ShipTier.Shipped or ShipTier.Cherry or ShipTier.Present;

    /// <summary>Whether <paramref name="tier"/> is not unshipped for orphan detection and the sweep (T1–T4).</summary>
    public static bool ShipCovered(ShipTier tier) => ShipClears(tier) || tier == ShipTier.Twin;

    /// <summary>
    /// The <c>+</c> commits of <c>git cherry -v &lt;target&gt; &lt;branch&gt;</c>: the non-merge commits of <c>target..branch</c> whose patch-id
    /// has no match in <paramref name="target"/>, each re-checked from itself when the branch holds a catch-up merge of the target. The body
    /// the stream-done gate's count had; it forwards here.
    /// </summary>
    public static (IReadOnlyList<ShipCommit> Plus, string? Failure) CherryPlus(IProcessRunner runner, string root, string target, string branch) =>
        CherryPlus(argv => TreeGit(runner, root, argv) is var r ? (r.Ok, r.Stdout, r.Detail) : default, target, branch);

    /// <summary><see cref="CherryPlus(IProcessRunner, string, string, string)"/> through <paramref name="git"/>; a null run (budget spent) fails the count.</summary>
    private static (IReadOnlyList<ShipCommit> Plus, string? Failure) CherryPlus(Func<string[], (bool Ok, string Stdout, string Detail)?> git, string target, string branch)
    {
        if (target.StartsWith('-') || branch.StartsWith('-'))
        {
            return ([], $"refusing a ref that starts with '-': {(target.StartsWith('-') ? target : branch)}");
        }

        if (git(["cherry", "-v", target, branch]) is not { } cherry)
        {
            return ([], "budget");
        }

        if (!cherry.Ok)
        {
            return ([], cherry.Detail);
        }

        var plus = cherry.Stdout.Split('\n').Where(l => l.StartsWith("+ ", StringComparison.Ordinal)).ToList();

        // A catch-up merge of the target into the branch (`merge -X theirs <tip>`) makes the target's copies of the branch's commits
        // reachable from the branch, so `git cherry <target> <branch>` no longer compares against them. Re-check each '+' commit
        // against the target from that commit itself, where the target's copies are still on the other side.
        if (git(["rev-list", "--merges", "-n", "1", target + ".." + branch]) is not { } merges)
        {
            return ([], "budget");
        }

        if (!merges.Ok)
        {
            return ([], merges.Detail);
        }

        if (merges.Stdout.Trim().Length > 0)
        {
            // a re-check git could not run (failed or out of budget) keeps the commit as '+'
            plus = plus.Where(l =>
            {
                var sha = l[2..].Split(' ', 2)[0];
                return git(["cherry", target, sha]) is not { Ok: true } alone || alone.Stdout.Split('\n').Any(a => a.Trim() == "+ " + sha);
            }).ToList();
        }

        return ([.. plus.Select(static l =>
        {
            var rest = l[2..];
            var space = rest.IndexOf(' ', StringComparison.Ordinal);
            return new ShipCommit(space < 0 ? rest : rest[..space], space < 0 ? string.Empty : rest[(space + 1)..], ShipTier.Unshipped);
        })], null);
    }

    /// <summary>
    /// Classifies the commits of <c>golden..tip</c>, oldest first: a merge by its own content (A7.2), any other by T2–T4. Ancestors of golden are not listed (they are T1). A failed
    /// whole-branch read, or the budget running out, sets <see cref="ShipBranch.Failure"/>; a failed read of one commit makes it
    /// <see cref="ShipTier.Unknown"/>.
    /// </summary>
    public static ShipBranch ClassifyBranch(IProcessRunner runner, string root, string golden, string tip, TimeSpan budget)
    {
        var pass = new ShipPass(runner, root, golden, budget);
        if (pass.Start() is { } failed)
        {
            return new ShipBranch(pass.GoldenSha, string.Empty, [], failed);
        }

        try
        {
            if (pass.Git(null, null, "rev-parse", "--verify", "--quiet", "--end-of-options", tip + "^{commit}") is not { Ok: true } at)
            {
                return new ShipBranch(pass.GoldenSha, string.Empty, [], pass.Failed ?? "git-error tip");
            }

            var tipSha = at.Stdout.Trim();
            if (pass.Git(null, null, "rev-list", "--reverse", "--parents", tipSha, "^" + pass.GoldenSha) is not { Ok: true } listed)
            {
                return new ShipBranch(pass.GoldenSha, tipSha, [], pass.Failed ?? "git-error rev-list");
            }

            var (plus, cherryFailure) = CherryPlus(argv => pass.Git(null, null, argv) is { } r ? (r.Ok, r.Stdout, r.Failure) : null, pass.GoldenSha, tipSha);
            if (pass.Failed is { } spent)
            {
                return new ShipBranch(pass.GoldenSha, tipSha, [], spent);
            }

            if (cherryFailure is not null)
            {
                return new ShipBranch(pass.GoldenSha, tipSha, [], "git-error cherry");
            }

            var unmatched = plus.Select(static p => p.Sha).ToHashSet(StringComparer.Ordinal);
            var lines = listed.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // wrangl #132 F3: the branch's whole content already on golden clears every commit cherry did not match, merges included
            if ((unmatched.Count > 0 || lines.Any(static l => l.Split(' ').Length > 2)) && pass.Landed(tipSha))
            {
                var subjects = (pass.Subjects(tipSha) ?? string.Empty)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static s => s.Split('\0')).Where(static s => s.Length == 2)
                    .ToDictionary(static s => s[0], static s => s[1], StringComparer.Ordinal);
                return new ShipBranch(pass.GoldenSha, tipSha, [.. lines.Select(l => l.Split(' ')).Select(ids =>
                    new ShipCommit(ids[0], subjects.GetValueOrDefault(ids[0], string.Empty), ids.Length > 2 || unmatched.Contains(ids[0]) ? ShipTier.Present : ShipTier.Cherry))], null);
            }

            var commits = new List<ShipCommit>();
            foreach (var line in lines)
            {
                var ids = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var sha = ids[0];
                if (ids.Length > 2)
                {
                    // A7.2: a merge's own content; null when it has none
                    if (pass.MergeOwn(sha, tipSha) is { } own)
                    {
                        commits.Add(own);
                    }
                }
                else
                {
                    commits.Add(unmatched.Contains(sha) ? pass.Classify(sha, tipSha, knownNotAncestor: true, cherryDone: true) : new ShipCommit(sha, pass.Subject(sha), ShipTier.Cherry));
                }

                if (pass.Failed is { } over)
                {
                    return new ShipBranch(pass.GoldenSha, tipSha, commits, over);
                }
            }

            return new ShipBranch(pass.GoldenSha, tipSha, commits, null);
        }
        finally
        {
            pass.Dispose();
        }
    }

    /// <summary>
    /// adr-119 (ah2-1466): <paramref name="first"/>'s commits not covered on golden, classified again on the default ref
    /// (<paramref name="defaultRef"/>, asked only when there is one such commit; null: no second pass), each covered there taking that tier.
    /// Returns the result and the commits the second pass covered. A failed second pass fails the whole, never counted shipped.
    /// </summary>
    public static (ShipBranch Branch, IReadOnlyList<string> OnDefault) CoverOnDefault(IProcessRunner runner, string root, ShipBranch first, Func<string?> defaultRef, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(defaultRef);
        if (first.Failure is not null || first.Commits.All(static c => ShipCovered(c.Tier)) || defaultRef() is not { } onto)
        {
            return (first, []);
        }

        var again = ClassifyCommits(runner, root, onto, first.Commits.Where(static c => !ShipCovered(c.Tier)).Select(static c => c.Sha).Distinct(StringComparer.Ordinal), budget);
        if (again.Failure is { } failed)
        {
            return (first with { Failure = failed }, []);
        }

        var covered = again.Commits.Where(static c => ShipCovered(c.Tier)).GroupBy(static c => c.Sha, StringComparer.Ordinal).ToDictionary(static g => g.Key, static g => g.First(), StringComparer.Ordinal);
        var onDefault = first.Commits.Where(c => !ShipCovered(c.Tier) && covered.ContainsKey(c.Sha)).Select(static c => c.Sha).Distinct(StringComparer.Ordinal).ToList();
        return (first with { Commits = [.. first.Commits.Select(c => !ShipCovered(c.Tier) && covered.TryGetValue(c.Sha, out var d) ? c with { Tier = d.Tier, Twin = d.Twin } : c)] }, onDefault);
    }

    /// <summary>
    /// Classifies each of <paramref name="shas"/> (an item's recorded commits) on its own, T1 first. A merge not on golden is replaced by
    /// its commits not on golden (<c>rev-list &lt;merge&gt; ^golden</c>), each classified (Amendment 4), a nested merge and the merge itself by their
    /// own content (A7.2): it clears only if they all do.
    /// </summary>
    public static ShipBranch ClassifyCommits(IProcessRunner runner, string root, string golden, IEnumerable<string> shas, TimeSpan budget)
    {
        var pass = new ShipPass(runner, root, golden, budget);
        if (pass.Start() is { } failed)
        {
            return new ShipBranch(pass.GoldenSha, string.Empty, [], failed);
        }

        try
        {
            var commits = new List<ShipCommit>();
            foreach (var sha in shas)
            {
                var c = pass.Classify(sha, null, knownNotAncestor: false);
                if (c.Tier != ShipTier.Merge)
                {
                    commits.Add(c);
                }
                else if (pass.Git(null, null, "rev-list", "--reverse", "--parents", c.Sha, "^" + pass.GoldenSha) is { Ok: true } inside)
                {
                    foreach (var line in inside.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var ids = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var own = ids[0];
                        if (own == c.Sha)
                        {
                            continue;
                        }

                        if (ids.Length > 2)
                        {
                            // 1yjk F1: a merge nested in the expansion is judged by its own content too (A7.2), the recorded merge its tip
                            if (pass.MergeOwn(own, c.Sha) is { } nested)
                            {
                                commits.Add(nested);
                            }
                        }
                        else
                        {
                            // each commit is its own tip: from the merge, golden is reachable and T4 would see no golden side
                            commits.Add(pass.Classify(own, null, knownNotAncestor: true));
                        }

                        if (pass.Failed is not null)
                        {
                            break;
                        }
                    }

                    // A7.2: and the merge's own content, the merge its own tip for the whole-branch test
                    if (pass.Failed is null && pass.MergeOwn(c.Sha, c.Sha) is { } mine)
                    {
                        commits.Add(mine);
                    }
                }
                else
                {
                    commits.Add(c with { Tier = ShipTier.Unknown });
                }

                if (pass.Failed is { } over)
                {
                    return new ShipBranch(pass.GoldenSha, string.Empty, commits, over);
                }
            }

            return new ShipBranch(pass.GoldenSha, string.Empty, commits, null);
        }
        finally
        {
            pass.Dispose();
        }
    }

    /// <summary>
    /// The pre-op classification of a write (Amendment 2 G4 step 2): the <c>ship_check</c> arg the in-transaction step reads. Every git
    /// call shares <paramref name="budget"/> (Amendment 4). Shapes: <c>{off:true}</c> when <paramref name="dir"/> is in no git checkout or its repository is gone;
    /// else <c>{golden, golden_ref, branch_input, branch, tip, branch_commits, recorded, mismatches, unverified?}</c>, each commit
    /// <c>{sha, tier, twin?}</c>, <c>recorded</c> holding <paramref name="current"/>'s commits and <paramref name="rowCommits"/>.
    /// </summary>
    public static Ah.Core.Json.JsonObject ShipCheck(IProcessRunner? runner, string dir, PlanItem? current, IReadOnlyList<string> rowCommits, ShipBranchHints? hints, TimeSpan budget, bool noGit = false, string? workTree = null, string? cwd = null)
    {
        var clock = Stopwatch.StartNew();
        // unshipped-repair (ah2-1278, amends A12.2 and A16.1): an item with commits of its own is judged by them alone. The record's ids count
        // beside them only when the user decided it; with no own commit, the record's ids and its branch decide (A16.1 as before)
        var own = ShipOwnCommits(current, rowCommits, hints);
        var logged = (current?.Commits.Count ?? 0) + rowCommits.Count == 0 ? own : [];
        var record = current?.Unshipped?.Unshipped ?? [];
        var counted = own.Count == 0 || current?.Unshipped?.Decider == "user" ? record : [];
        var recordedShas = (current?.Commits ?? []).Concat(counted).Concat(rowCommits).Concat(logged).Distinct(StringComparer.Ordinal).ToList();
        // every id the write names is listed, a team record's too, so the write path sees the item checked as a whole (ShipSubstitution.Covers)
        var check = new Ah.Core.Json.JsonObject { ["branch_input"] = current?.JudgedBranch is { } bi ? bi : Ah.Core.Json.JsonValue.Null, ["recorded"] = Shas((current?.Commits ?? []).Concat(record).Concat(rowCommits).Concat(logged).Distinct(StringComparer.Ordinal)) };

        // Amendment 8: off only when the composition declares no git, the directory's repository is gone (b607) or it is in no repository; a missing runner is otherwise loud
        if (noGit || RootGone(dir) || (runner is null && !GitAbove(dir)))
        {
            return new Ah.Core.Json.JsonObject { ["off"] = true };
        }

        if (runner is null)
        {
            return Unverified("no-runner");
        }

        var timed = new BudgetRunner(runner, clock, budget);
        // A20.2: git never runs in a directory that does not exist; a hierarchy dir not yet created is checked from its nearest existing ancestor
        var (chosen, mismatch) = ShipTree(timed, NearestExisting(dir), workTree, cwd, budget);
        if (mismatch is not null)
        {
            return Unverified(mismatch);
        }

        dir = chosen;
        var top = RawGit(timed, dir, null, null, budget, "rev-parse", "--show-toplevel");
        if (top.Exit is null)
        {
            return Unverified("budget");
        }

        if (!top.Ok || top.Stdout.Trim().Length == 0)
        {
            // A6.2: only "not a git repository" turns the check off (§4.7); every other fatal error (exit 128 too) is unverified
            return top.Ok || (top.Detail.Contains("not a git repository", StringComparison.OrdinalIgnoreCase) || !GitAbove(dir))
                ? new Ah.Core.Json.JsonObject { ["off"] = true }
                : Unverified($"git-error {top.Exit}");
        }

        var root = top.Stdout.Trim();
        var golden = ReleaseRef(timed, root);
        if (golden.State != GoldenRefState.Valid)
        {
            return Unverified(clock.Elapsed >= budget ? "budget" : golden.State == GoldenRefState.Invalid ? "release-ref-invalid" : "golden-unresolved");
        }

        var goldenLocal = ReleaseBranchPart(timed, root, golden.Ref!);
        check["golden_ref"] = goldenLocal;

        // unshipped-repair AM1.1: the own-commits rule holds only when git finds every own commit; a missing one may stand for rebased,
        // unshipped work, so the item is then judged as if it had none (fold, record and row ids, and the branch, as before). AM1.2: the
        // not-found mismatch is still reported below
        if (own.Any(s => s.StartsWith('-') || RawGit(timed, root, null, null, Remaining(), "rev-parse", "--verify", "--quiet", "--end-of-options", s + "^{commit}").Exit == 1))
        {
            own = [];
            recordedShas = [.. (current?.Commits ?? []).Concat(record).Concat(rowCommits).Distinct(StringComparer.Ordinal)];
        }

        // A6.5: golden's own local branch is never the item's branch; such an item is judged by its recorded commits only
        var recordedBranch = current?.JudgedBranch ?? current?.Unshipped?.Branch;
        var branch = ShipItemBranch(timed, root, recordedBranch == goldenLocal ? null : recordedBranch, hints, recordedShas.Count > 0 ? recordedShas[^1] : null, goldenLocal);
        branch = branch == goldenLocal ? null : branch;
        check["branch"] = branch ?? string.Empty;
        // unshipped-repair: with own commits the branch only names the item's branch and tip; its other commits are not the item's
        // adr-119: the default ref, read at most once and only when a commit is not covered on golden
        string? fallback = null;
        var looked = false;
        var onBranch = branch is null || own.Count > 0 ? null : OnDefault(ClassifyBranch(timed, root, golden.Ref!, branch, Remaining()));
        if (onBranch?.Failure is { } branchFailure)
        {
            return Unverified(branchFailure);
        }

        // A6.1: a recorded id git answers "no such commit" for (exit 1 under --quiet) is a not-found mismatch, never held; a failed call is classified (unknown)
        var mismatches = new Ah.Core.Json.JsonArray();
        // 1brb F1: a recorded id is classified as its full sha, so a hold can keep it in the record (which takes only full shas)
        var resolved = new List<string>();
        foreach (var sha in recordedShas)
        {
            var probe = sha.StartsWith('-') ? default : RawGit(timed, root, null, null, Remaining(), "rev-parse", "--verify", "--quiet", "--end-of-options", sha + "^{commit}");
            if (sha.StartsWith('-') || probe.Exit == 1)
            {
                mismatches.Add("not-found:" + sha);
            }
            else
            {
                resolved.Add(probe.Ok && probe.Stdout.Trim() is { Length: 40 } full ? full : sha);
            }
        }

        var recorded = OnDefault(ClassifyCommits(timed, root, golden.Ref!, resolved.Distinct(StringComparer.Ordinal), Remaining()));
        if (recorded.Failure is { } recordedFailure)
        {
            return Unverified(recordedFailure);
        }

        check["golden"] = recorded.GoldenSha;
        check["tip"] = onBranch?.Tip ?? (branch is null ? null : GitHeadOf(timed, root, branch)) ?? string.Empty;
        check["branch_commits"] = Tiers(onBranch?.Commits ?? []);
        check["recorded_tiers"] = Tiers(recorded.Commits);
        // the own commits the verdict used: empty when there were none, or when git could not find one of them (AM1.1)
        check["own"] = Shas(own);

        // §4.4: predates-item, off-branch, per recorded commit that exists (not-found is above); a failed read adds nothing
        var added = DateTimeOffset.TryParse(current?.AddedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;
        foreach (var sha in resolved.Distinct(StringComparer.Ordinal))
        {
            var time = RawGit(timed, root, null, null, Remaining(), "log", "-1", "--format=%ct", sha + "^{commit}");
            if (!time.Ok || !long.TryParse(time.Stdout.Trim(), System.Globalization.CultureInfo.InvariantCulture, out var ct))
            {
                continue;
            }

            if (added is { } addedAt && DateTimeOffset.FromUnixTimeSeconds(ct) < addedAt)
            {
                mismatches.Add("predates-item:" + sha);
            }

            if (branch is not null && recorded.Commits.FirstOrDefault(c => c.Sha == sha)?.Tier != ShipTier.Shipped
                && RawGit(timed, root, null, null, Remaining(), "rev-list", "-n", "1", sha, "^" + branch, "--") is { Ok: true } outside && outside.Stdout.Trim().Length > 0)
            {
                mismatches.Add("off-branch:" + sha);
            }
        }

        check["mismatches"] = mismatches;
        if (clock.Elapsed >= budget)
        {
            return Unverified("budget");
        }

        return check;

        TimeSpan Remaining() => budget - clock.Elapsed is var left && left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);

        ShipBranch OnDefault(ShipBranch first) => CoverOnDefault(timed, root, first, () =>
        {
            if (!looked)
            {
                looked = true;
                fallback = ShipDefaultRef(timed, root, first.GoldenSha)?.Ref;
            }

            return fallback;
        }, Remaining()).Branch;

        Ah.Core.Json.JsonObject Unverified(string reason)
        {
            check["unverified"] = reason;
            return check;
        }

        static Ah.Core.Json.JsonArray Shas(IEnumerable<string> shas)
        {
            var list = new Ah.Core.Json.JsonArray();
            foreach (var s in shas)
            {
                list.Add(s);
            }

            return list;
        }

        static Ah.Core.Json.JsonArray Tiers(IEnumerable<ShipCommit> commits)
        {
            var list = new Ah.Core.Json.JsonArray();
            foreach (var c in commits)
            {
                var o = new Ah.Core.Json.JsonObject { ["sha"] = c.Sha, ["tier"] = c.Tier.ToString().ToLowerInvariant() };
                if (c.Twin is { } twin)
                {
                    o["twin"] = twin;
                }

                list.Add(o);
            }

            return list;
        }
    }

    /// <summary>
    /// unshipped-repair (ah2-1278): an item's own commits, the fold's <see cref="PlanItem.Commits"/> and the write's <paramref name="rowCommits"/>;
    /// when both are empty, the commits <c>work_log</c> recorded for it stand in.
    /// </summary>
    private static List<string> ShipOwnCommits(PlanItem? current, IReadOnlyList<string> rowCommits, ShipBranchHints? hints)
    {
        var own = (current?.Commits ?? []).Concat(rowCommits).Distinct(StringComparer.Ordinal).ToList();
        return own.Count > 0 ? own : [.. (hints?.LoggedCommits ?? []).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// §6.2 step 4: one item re-checked as the periodic pass does, by <see cref="ShipCheck"/> with no row commits (the record is read there).
    /// Null for an item the pass never re-checks (a container or a gate). The one decision the watch's <c>Verify</c> and the dry run share.
    /// </summary>
    public static ShipRecheck? ShipRecheckOf(IProcessRunner runner, string dir, PlanItem plan, ShipBranchHints? hints)
    {
        if (WorkIsContainerKind(plan.Kind) || plan.Kind == WorkGateKind)
        {
            return null;
        }

        // A12.2 (A17.2): the record's branch stands in for the item's; a detached head is no branch. The one candidate list, never ah/<item id>
        var recordBranch = plan.Unshipped?.Branch is { Length: > 0 } rb && !rb.StartsWith("detached:", StringComparison.Ordinal) ? rb : null;
        var check = ShipCheck(runner, dir, plan with { Branch = plan.Branch ?? recordBranch }, [], hints, ShipBudget);
        // the own commits ShipCheck judged by (none when one was missing, AM1.1); before it got that far, the item's own commits as recorded
        List<string> own = check.Get("own") is { IsArray: true } judged
            ? [.. judged.AsArray().Where(static s => s.IsText).Select(static s => s.AsString())]
            : ShipOwnCommits(plan, [], hints);
        var golden = check.Get("golden_ref") is { IsText: true } gr && gr.AsString().Length > 0 ? gr.AsString() : "the integration branch";
        if (check.Get("off") is { IsTruthy: true })
        {
            return new ShipRecheck(ShipRecheckKind.Off, check, own, [], [], "check off: no git");
        }

        if (check.Get("unverified") is { IsText: true } why)
        {
            return new ShipRecheck(ShipRecheckKind.Unverified, check, own, [], [], "unverified: " + why.AsString());
        }

        var tiers = Tiers("branch_commits").Concat(Tiers("recorded_tiers")).ToList();
        var held = tiers.Where(static c => !ShipClears(c.Tier)).Select(static c => c.Sha).Distinct(StringComparer.Ordinal).ToList();
        if (held.Count == 0)
        {
            var resolved = check.Get("branch") is { IsText: true } b && b.AsString().Length > 0;
            return plan.State != PlanStates.Done && tiers.Count == 0 && !resolved
                ? new ShipRecheck(ShipRecheckKind.Nothing, check, own, tiers, held, "no own commit")
                : new ShipRecheck(ShipRecheckKind.Shipped, check, own, tiers, held, own.Count > 0 ? $"own commits on {golden}" : $"recorded commits on {golden}");
        }

        var reason = held.FirstOrDefault(own.Contains) is { } mine ? $"own commit {mine[..Math.Min(7, mine.Length)]} not on {golden}"
            : plan.Unshipped?.Decider == "user" ? "user hold"
            : "no own commit";
        return new ShipRecheck(ShipRecheckKind.Held, check, own, tiers, held, reason);

        IEnumerable<ShipCommit> Tiers(string key) =>
            check.Get(key) is { IsArray: true } list
                ? list.AsArray().Where(static c => c.IsMap).Select(static c => new ShipCommit(
                    c.Member("sha") is { IsText: true } s ? s.AsString() : string.Empty,
                    string.Empty,
                    c.Member("tier") is { IsText: true } t && Enum.TryParse<ShipTier>(t.AsString(), true, out var tier) ? tier : ShipTier.Unknown,
                    c.Member("twin") is { IsText: true } tw ? tw.AsString() : null))
                : [];
    }

    /// <summary>A runner whose every run is cut to what is left of one budget; once it is spent, runs return timed out without starting.</summary>
    private sealed class BudgetRunner(IProcessRunner inner, Stopwatch clock, TimeSpan budget) : IProcessRunner
    {
        public ProcessResult Run(ProcessRequest request)
        {
            var left = budget - clock.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                return new ProcessResult(null, null, true, false, default, default);
            }

            return inner.Run(request with { Timeout = request.Timeout is { } t && t < left ? t : left });
        }
    }

    /// <summary>The drift of <paramref name="branch"/> against <paramref name="golden"/> (§8). No work tree is touched: the merge is <c>merge-tree --write-tree</c>.</summary>
    public static ShipDrift ShipDriftOf(IProcessRunner runner, string root, string golden, string branch)
    {
        if (golden.StartsWith('-') || branch.StartsWith('-'))
        {
            return new ShipDrift(0, [], [], null, "a ref starts with '-'");
        }

        var mb = TreeGit(runner, root, "merge-base", golden, branch);
        var behind = TreeGit(runner, root, "rev-list", "--count", branch + ".." + golden);
        if (!mb.Ok || !behind.Ok || !int.TryParse(behind.Stdout.Trim(), out var count))
        {
            return new ShipDrift(0, [], [], null, mb.Ok ? behind.Detail : mb.Detail);
        }

        var b = mb.Stdout.Trim();
        var mine = TreeGit(runner, root, "diff", "--name-only", b, branch);
        var theirs = TreeGit(runner, root, "log", "--no-merges", "--format=%x01%H", "--name-only", b + ".." + golden);
        if (!mine.Ok || !theirs.Ok)
        {
            return new ShipDrift(count, [], [], null, mine.Ok ? theirs.Detail : mine.Detail);
        }

        var branchFiles = mine.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var files = new SortedSet<string>(StringComparer.Ordinal);
        var commits = new List<string>();
        foreach (var entry in LogEntries(theirs.Stdout))
        {
            var touched = entry.Files.Where(branchFiles.Contains).ToList();
            if (touched.Count > 0)
            {
                commits.Add(entry.Head);
                files.UnionWith(touched);
            }
        }

        var merge = RawGit(runner, root, null, null, TimeSpan.FromSeconds(30), "merge-tree", "--write-tree", golden, branch);
        bool? conflict = merge.Exit switch
        {
            0 => false,
            1 => true,
            _ => null,
        };
        return new ShipDrift(count, [.. files], commits, conflict, null);
    }

    /// <summary>
    /// Every local branch except <paramref name="skip"/> (golden's local name) and every detached work-tree HEAD (§6.2 step 1). Archive refs
    /// and remote refs are never listed. Null when git fails.
    /// </summary>
    public static IReadOnlyList<ShipHead>? ShipHeads(IProcessRunner runner, string root, string? skip)
    {
        var refs = TreeGit(runner, root, "for-each-ref", "--format=%(refname:short)%00%(objectname)", "refs/heads");
        var trees = TreeGit(runner, root, "worktree", "list", "--porcelain");
        if (!refs.Ok || !trees.Ok)
        {
            return null;
        }

        var detached = new List<ShipHead>();
        var checkedOut = new Dictionary<string, string>(StringComparer.Ordinal);
        string? path = null;
        string? head = null;
        foreach (var line in (trees.Stdout + "\n").Split('\n'))
        {
            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                path = line[9..];
                head = null;
            }
            else if (line.StartsWith("HEAD ", StringComparison.Ordinal))
            {
                head = line[5..].Trim();
            }
            else if (line.StartsWith("branch refs/heads/", StringComparison.Ordinal) && path is not null)
            {
                checkedOut[line[18..]] = path;
            }
            else if (line == "detached" && path is not null && head is { Length: > 0 })
            {
                detached.Add(new ShipHead("detached:" + path, head, path));
            }
        }

        var heads = new List<ShipHead>();
        foreach (var line in refs.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\0');
            if (parts.Length == 2 && parts[0] != skip)
            {
                heads.Add(new ShipHead(parts[0], parts[1].Trim(), checkedOut.GetValueOrDefault(parts[0])));
            }
        }

        return [.. heads, .. detached];
    }

    /// <summary>
    /// The item's branch, one list for every caller (A12.2, replacing §4.6), first that exists and is not <paramref name="goldenBranch"/>:
    /// <paramref name="recorded"/> (<see cref="PlanItem.Branch"/>), the stream record's branch, <c>ah/&lt;ref slug&gt;</c> (never the item id),
    /// a branch holding a commit <c>work_log</c> recorded for the item, a branch holding <paramref name="newestCommit"/>. Null when none.
    /// </summary>
    public static string? ShipItemBranch(IProcessRunner runner, string root, string? recorded, ShipBranchHints? hints, string? newestCommit, string? goldenBranch)
    {
        foreach (var candidate in new[] { recorded, hints?.StreamBranch, hints?.RefSlug is { Length: > 0 } slug ? "ah/" + slug : null })
        {
            if (candidate is { Length: > 0 } && candidate != goldenBranch && !candidate.StartsWith('-') && GitHeadOf(runner, root, candidate) is not null)
            {
                return candidate;
            }
        }

        foreach (var commit in (hints?.LoggedCommits ?? []).Append(newestCommit))
        {
            if (commit is not { Length: > 0 } || commit.StartsWith('-'))
            {
                continue;
            }

            var holding = TreeGit(runner, root, "branch", "--format=%(refname:short)", "--contains", commit);
            if (holding.Ok && holding.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(b => b != goldenBranch) is { } branch)
            {
                return branch;
            }
        }

        return null;
    }

    /// <summary>The <c>%x01%H</c> entries of a <c>log --name-only</c> listing: each head line and the files under it.</summary>
    private static IEnumerable<(string Head, List<string> Files)> LogEntries(string text)
    {
        foreach (var block in text.Split('\x01', StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length > 0)
            {
                yield return (lines[0], [.. lines.Skip(1)]);
            }
        }
    }

    /// <summary>The name every temporary T3 index directory starts with; <see cref="RawGit"/> takes an index only inside such a directory.</summary>
    private const string ShipIndexPrefix = "ah-ship-";


    /// <summary>
    /// <see cref="TreeGit"/> with the same variables unset, plus what it does not offer: a temporary <c>GIT_INDEX_FILE</c>, stdin, and the
    /// exit code. T3's <c>apply --cached --check</c> and drift's <c>merge-tree</c> need them. The only place in the feature that sets an
    /// index or passes stdin (Amendment 3 G9): an index outside a fresh <see cref="ShipIndexPrefix"/> temp directory, or a subcommand off
    /// the read-only allow-list, is not run and reads not-Ok.
    /// </summary>
    /// <summary>
    /// A12.1: where a check runs. The stream's recorded <paramref name="workTree"/>, unless git cannot run there and it is gone from disk;
    /// else <paramref name="cwd"/> when it shares <paramref name="pool"/>'s git common dir; else the pool. A recorded tree in another
    /// repository is <c>repo-mismatch</c>. Every probe runs in the candidate tree.
    /// </summary>
    private static (string Dir, string? Failure) ShipTree(IProcessRunner runner, string pool, string? workTree, string? cwd, TimeSpan budget)
    {
        foreach (var (tree, recorded) in new[] { (workTree, true), (cwd, false) })
        {
            if (tree is not { Length: > 0 })
            {
                continue;
            }

            var mine = RawGit(runner, tree, null, null, budget, "rev-parse", "--path-format=absolute", "--git-common-dir");
            if (!mine.Ok)
            {
                // 1qtr F1: a recorded tree that is no longer a checkout falls through (never off); another git failure there is the check's to report
                if (recorded && Directory.Exists(tree) && !mine.Detail.Contains("not a git repository", StringComparison.OrdinalIgnoreCase))
                {
                    return (tree, null);
                }

                continue;
            }

            var pools = RawGit(runner, tree, null, null, budget, "-C", pool, "rev-parse", "--path-format=absolute", "--git-common-dir");
            if (pools.Ok && pools.Stdout.Trim() == mine.Stdout.Trim())
            {
                return (tree, null);
            }

            if (recorded)
            {
                return (tree, "repo-mismatch");
            }
        }

        return (pool, null);
    }

    /// <summary>
    /// A12.2, A20.3: the one hint builder (the periodic check, <c>ah work</c>, backlog and checklist writes). A lookup that throws skips its
    /// candidate and is reported to <paramref name="failed"/> with the candidate's name (<c>stream branch</c>, <c>ref slug</c>, <c>logged commits</c>).
    /// </summary>
    public static ShipBranchHints ShipHintsOf(Func<string?> streamBranch, IReadOnlyList<string>? refs, Func<string, string?> refSlug, Func<IReadOnlyList<string>> logged, Action<string, string>? failed = null)
    {
        T Try<T>(string candidate, Func<T> read, T skipped)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                failed?.Invoke(candidate, e.Message);
                return skipped;
            }
        }

        return new ShipBranchHints(
            Try("stream branch", streamBranch, null),
            Try("ref slug", () => (refs ?? []).Select(refSlug).FirstOrDefault(static s => s is { Length: > 0 }), null),
            Try("logged commits", logged, []));
    }

    /// <summary><paramref name="dir"/>, or its nearest ancestor that exists.</summary>
    private static string NearestExisting(string dir)
    {
        var d = new DirectoryInfo(Path.GetFullPath(dir));
        while (!d.Exists && d.Parent is { } parent)
        {
            d = parent;
        }

        return d.FullName;
    }

    /// <summary>
    /// Whether the repository of hierarchy directory <paramref name="dir"/> no longer exists (b607): its root is the parent of the outermost <c>.claude</c>
    /// component, so a removed linked tree under a living repository is not gone. A path with no such component has no known root: false.
    /// </summary>
    private static bool RootGone(string dir)
    {
        DirectoryInfo? root = null;
        for (var d = new DirectoryInfo(Path.GetFullPath(dir)); d is not null; d = d.Parent)
        {
            root = d.Name == ".claude" ? d.Parent : root;
        }

        return root is { Exists: false };
    }

    /// <summary>Whether a <c>.git</c> (directory or file) exists in <paramref name="dir"/> or above it.</summary>
    private static bool GitAbove(string dir)
    {
        for (var d = new DirectoryInfo(Path.GetFullPath(dir)); d is not null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git")))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One git run; <paramref name="indexDir"/>, when given, is the calling pass's own temp directory, whose <c>index</c> the run uses.</summary>
    private static (bool Ok, int? Exit, string Stdout, string Detail, bool Cut) RawGit(IProcessRunner runner, string tree, string? indexDir, byte[]? stdin, TimeSpan timeout, params string[] argv)
    {
        var index = indexDir is null ? null : Path.Combine(indexDir, "index");
        if (RawGitRefusal(index, argv, indexDir) is { } refused)
        {
            return (false, -1, string.Empty, refused, false);
        }

        string[] env = index is null
            ? ["env", "-u", "GIT_DIR", "-u", "GIT_WORK_TREE", "-u", "GIT_INDEX_FILE", "-u", "GIT_COMMON_DIR", "-u", "GIT_CONFIG_PARAMETERS", "-u", "GIT_CONFIG_COUNT"]
            : ["env", "-u", "GIT_DIR", "-u", "GIT_WORK_TREE", "-u", "GIT_COMMON_DIR", "-u", "GIT_CONFIG_PARAMETERS", "-u", "GIT_CONFIG_COUNT", "GIT_INDEX_FILE=" + index];
        // A12.1: the process runs in the tree it asks about, so every git call of a check is in the one chosen tree
        var result = runner.Run(new ProcessRequest([.. env, "git", "-C", tree, .. argv], WorkingDirectory: tree, Stdin: stdin ?? default(ReadOnlyMemory<byte>), Timeout: timeout));
        var stderr = Encoding.UTF8.GetString(result.Stderr.Span).Trim();
        // output cut at the runner's cap is not a full answer (a cut patch, a cut list): not Ok
        return (result.ExitCode == 0 && !result.TimedOut && !result.Truncated, result.TimedOut ? null : result.ExitCode, Encoding.UTF8.GetString(result.Stdout.Span), result.TimedOut ? "budget" : result.Truncated ? "output truncated" : stderr, result.Truncated);
    }

    /// <summary>Why <see cref="RawGit"/> will not run <paramref name="argv"/> (with <paramref name="index"/>), or null when it may.</summary>
    internal static string? RawGitRefusal(string? index, IReadOnlyList<string> argv, string? ownDir = null)
    {
        // one leading -C <absolute dir> (A12.1's common-dir probe of the pool from the candidate tree); the subcommand after it decides
        if (argv.Count > 2 && argv[0] == "-C")
        {
            return index is null && Path.IsPathRooted(argv[1]) ? RawGitRefusal(null, [.. argv.Skip(2)]) : "refused: -C with an index or a relative dir";
        }

        var sub = argv.Count > 0 ? argv[0] : string.Empty;
        if (index is not null)
        {
            // only the temp directory the calling pass made itself (G9 (1)), not any ah-ship-* directory
            var dir = Path.GetDirectoryName(Path.GetFullPath(index)) ?? string.Empty;
            var temp = Path.GetFullPath(Path.GetTempPath());
            if (!dir.StartsWith(temp, StringComparison.Ordinal) || !Path.GetFileName(dir).StartsWith(ShipIndexPrefix, StringComparison.Ordinal)
                || ownDir is null || dir != Path.GetFullPath(ownDir))
            {
                return "refused: an index outside the classifier's temp directory";
            }

            if (sub is not ("read-tree" or "apply"))
            {
                return $"refused: {sub} with an index";
            }
        }

        return sub switch
        {
            "read-tree" when index is not null => null,
            "apply" when index is not null && argv.Contains("--cached") && argv.Contains("--check") => null,
            "merge-tree" when argv.Contains("--write-tree") => null,
            "worktree" when argv.Count > 1 && argv[1] == "list" => null,
            "diff" or "log" or "cherry" or "merge-base" or "rev-parse" or "rev-list" or "for-each-ref" => null,
            _ => $"refused: git {sub} is not on the classifier's read-only list",
        };
    }

    /// <summary>Subjects that repeat across unrelated commits: T4 never matches them (§3).</summary>
    internal static bool GenericSubject(string subject) =>
        subject.StartsWith("fixup!", StringComparison.Ordinal) || subject.StartsWith("squash!", StringComparison.Ordinal) || subject.StartsWith("amend!", StringComparison.Ordinal)
        || subject.StartsWith("wip", StringComparison.Ordinal) || subject.StartsWith("WIP", StringComparison.Ordinal)
        || subject.StartsWith("Merge ", StringComparison.Ordinal) || subject.StartsWith("Revert ", StringComparison.Ordinal)
        || (subject.StartsWith("Release ", StringComparison.Ordinal) && subject.Length > 8 && char.IsAsciiDigit(subject[8]));

    /// <summary>A revert: its subject starts <c>Revert "</c> or its message holds <c>This reverts commit </c> (§3). Classified by T1/T2 only.</summary>
    internal static bool IsRevert(string subject, string message) =>
        subject.StartsWith("Revert \"", StringComparison.Ordinal) || message.Contains("This reverts commit ", StringComparison.Ordinal);

    /// <summary>
    /// adr-131: the diff from a conflicted remerge (markers included) to its merge only keeps both sides of each conflict. Every file has
    /// a plain header, loses its conflict markers, had no empty side, and removes and adds the same lines, order and blank lines aside.
    /// Anything not recognised is false.
    /// </summary>
    internal static bool KeepsBothSides(string diff)
    {
        // git's bytes that are not UTF-8 all decode to U+FFFD, so two different lines could compare equal
        if (diff.Contains('\uFFFD', StringComparison.Ordinal))
        {
            return false;
        }

        var lines = diff.Split('\n');
        var i = 0;
        var end = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        while (i < end)
        {
            if (!lines[i++].StartsWith("diff --git ", StringComparison.Ordinal))
            {
                return false;
            }

            // "--- " and "+++ " are headers only before the file's first hunk; in a hunk they are changed lines
            for (; i < end && !lines[i].StartsWith("@@ ", StringComparison.Ordinal); i++)
            {
                if (!lines[i].StartsWith("index ", StringComparison.Ordinal) && !lines[i].StartsWith("--- ", StringComparison.Ordinal) && !lines[i].StartsWith("+++ ", StringComparison.Ordinal))
                {
                    return false;
                }
            }

            var (ours, middle, theirs) = (0, 0, 0);
            var afterMarker = false;
            List<string> removed = [], added = [];
            for (; i < end && !lines[i].StartsWith("diff --git ", StringComparison.Ordinal); i++)
            {
                if (lines[i].StartsWith("@@ ", StringComparison.Ordinal))
                {
                    afterMarker = false;
                    continue;
                }

                if (lines[i].Length == 0 || lines[i][0] is not (' ' or '-' or '+'))
                {
                    return false;
                }

                var (kind, text) = (lines[i][0], lines[i][1..]);
                if (kind == '+')
                {
                    added.Add(text);
                    continue;
                }

                var (isOurs, isMiddle, isTheirs) = (text.StartsWith("<<<<<<< ", StringComparison.Ordinal), text == "=======", text.StartsWith(">>>>>>> ", StringComparison.Ordinal));
                var marker = isOurs || isMiddle || isTheirs;
                if (marker && afterMarker)
                {
                    return false;
                }

                afterMarker = marker;
                if (kind == '-')
                {
                    ours += isOurs ? 1 : 0;
                    middle += isMiddle ? 1 : 0;
                    theirs += isTheirs ? 1 : 0;
                    if (!marker)
                    {
                        removed.Add(text);
                    }
                }
            }

            if (ours == 0 || ours != middle || ours != theirs || !Sorted(removed).SequenceEqual(Sorted(added), StringComparer.Ordinal))
            {
                return false;
            }
        }

        return end > 0;

        static IEnumerable<string> Sorted(List<string> text) => text.Where(static l => !string.IsNullOrWhiteSpace(l)).Order(StringComparer.Ordinal);
    }

    /// <summary>One classification pass: golden read once, one temporary index for T3, golden-side logs for T4 cached per merge base, one budget.</summary>
    private sealed class ShipPass(IProcessRunner runner, string root, string golden, TimeSpan budget) : IDisposable
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Dictionary<string, List<(string Sha, string Email, string Subject, HashSet<string> Files)>> _goldenLogs = new(StringComparer.Ordinal);
        private string? _indexDir;
        private bool _indexRead;

        internal string Root { get; private set; } = root;

        internal string GoldenSha { get; private set; } = string.Empty;

        /// <summary>Why the pass stopped (<c>budget</c>, <c>git-error …</c>), or null.</summary>
        internal string? Failed { get; private set; }

        /// <summary>Resolves the repository top and golden's sha; the failure reason, or null.</summary>
        internal string? Start()
        {
            if (golden.Length == 0 || golden.StartsWith('-'))
            {
                return "golden-unresolved";
            }

            if (Git(null, null, "rev-parse", "--show-toplevel") is not { Ok: true } top)
            {
                return Failed ?? "git-error toplevel";
            }

            Root = top.Stdout.Trim();
            if (Git(null, null, "rev-parse", "--verify", "--quiet", "--end-of-options", golden + "^{commit}") is not { Ok: true } at)
            {
                return Failed ?? "golden-unresolved";
            }

            GoldenSha = at.Stdout.Trim();
            return null;
        }

        /// <summary>
        /// A git run inside the budget; null (and <see cref="Failed"/> set to <c>budget</c>) when the budget is spent. <c>Exit</c> is the exit
        /// code of a run whose output is whole, null when it was cut.
        /// </summary>
        internal (bool Ok, string Stdout, string Failure, int? Exit)? Git(string? index, byte[]? stdin, params string[] argv)
        {
            var left = budget - _clock.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                Failed = "budget";
                return null;
            }

            var r = RawGit(runner, Root, index, stdin, left, argv);
            if (r.Exit is null)
            {
                Failed = "budget";
                return null;
            }

            return (r.Ok, r.Stdout, $"git-error {r.Exit}", r.Cut ? null : r.Exit);
        }

        internal string Subject(string sha) => Git(null, null, "log", "-1", "--format=%s", sha) is { Ok: true } s ? s.Stdout.Trim() : string.Empty;

        /// <summary>T1 (unless known not an ancestor), merge marker, T2 (unless the branch's cherry already did it), T3, T4, else unshipped; a failed read is unknown.</summary>
        internal ShipCommit Classify(string sha, string? tip, bool knownNotAncestor, bool cherryDone = false)
        {
            if (sha.StartsWith('-') || Git(null, null, "log", "-1", "--format=%P%x00%ae%x00%s%x00%B", sha) is not { Ok: true } meta)
            {
                return new ShipCommit(sha, string.Empty, ShipTier.Unknown);
            }

            var parts = meta.Stdout.Split('\0');
            if (parts.Length < 4)
            {
                return new ShipCommit(sha, string.Empty, ShipTier.Unknown);
            }

            var parents = parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var (email, subject, message) = (parts[1], parts[2], parts[3]);
            if (!knownNotAncestor)
            {
                // T1, before the merge check (Amendment 4): golden..c is empty exactly when c is an ancestor of golden
                if (Git(null, null, "rev-list", "-n", "1", sha, "^" + GoldenSha) is not { Ok: true } past)
                {
                    return new ShipCommit(sha, subject, ShipTier.Unknown);
                }

                if (past.Stdout.Trim().Length == 0)
                {
                    return new ShipCommit(sha, subject, ShipTier.Shipped);
                }
            }

            // a merge not on golden: the caller classifies its own commits
            if (parents.Length > 1)
            {
                return new ShipCommit(sha, subject, ShipTier.Merge);
            }

            if (!cherryDone)
            {
                // T2 for a commit on its own: the cherry of golden against this one commit
                var cherry = parents.Length == 1 ? Git(null, null, "cherry", GoldenSha, sha, parents[0]) : Git(null, null, "cherry", GoldenSha, sha);
                if (cherry is not { Ok: true } line)
                {
                    return new ShipCommit(sha, subject, ShipTier.Unknown);
                }

                if (line.Stdout.Split('\n').Any(l => l.Trim().StartsWith("- ", StringComparison.Ordinal)))
                {
                    return new ShipCommit(sha, subject, ShipTier.Cherry);
                }
            }

            // a revert is classified by T1/T2 only
            if (!IsRevert(subject, message))
            {
                switch (Present(sha))
                {
                    case null:
                        return new ShipCommit(sha, subject, ShipTier.Unknown);
                    case true:
                        return new ShipCommit(sha, subject, ShipTier.Present);
                }

                if (!GenericSubject(subject) && Twin(sha, tip ?? sha, email, subject) is { } twin)
                {
                    return new ShipCommit(sha, subject, ShipTier.Twin, twin);
                }
            }

            return new ShipCommit(sha, subject, Failed is null ? ShipTier.Unshipped : ShipTier.Unknown);
        }

        /// <summary>
        /// T3: the reverse of the commit's diff applies cleanly to golden's tree and the forward diff does not, both checked with
        /// <c>apply --cached --check</c> against a temporary index read once from golden. Null when git failed.
        /// </summary>
        private bool? Present(string sha)
        {
            return Git(null, null, "log", "-1", "-p", "--format=", "--binary", "--full-index", "--no-color", "--no-ext-diff", sha) is { Ok: true } diff ? PresentPatch(diff.Stdout) : null;
        }

        /// <summary>T3's two-sided check of one patch against golden's tree; an empty patch is not present. Null when git failed.</summary>
        private bool? PresentPatch(string text)
        {
            if (!_indexRead)
            {
                if (_indexDir is null)
                {
                    _indexDir = Directory.CreateTempSubdirectory(ShipIndexPrefix).FullName;
                }

                if (Git(Index, null, "read-tree", GoldenSha) is not { Ok: true })
                {
                    return null;
                }

                _indexRead = true;
            }

            if (text.Trim().Length == 0)
            {
                return false;
            }

            var patch = Encoding.UTF8.GetBytes(text);
            if (Git(Index, patch, "apply", "--cached", "--check", "-R") is not { } reverse)
            {
                return null;
            }

            if (!reverse.Ok)
            {
                return false;
            }

            return Git(Index, patch, "apply", "--cached", "--check") is { } forward ? !forward.Ok : null;
        }

        /// <summary>This pass's own temp index directory: the one directory <see cref="RawGitRefusal"/> lets its index runs use.</summary>
        private string Index => _indexDir!;

        private readonly Dictionary<string, bool> _addsNothing = new(StringComparer.Ordinal);

        /// <summary>
        /// A7.2: the own content of merge <paramref name="merge"/> (not on golden). Null when the remerge of its two parents is clean and
        /// equals its tree (no own content: its commits decide), or when it conflicted, its resolution is not on golden and that resolution
        /// only keeps both sides (adr-131, <see cref="KeepsBothSides"/>). Otherwise a <see cref="ShipTier.Merge"/>-sha entry: <c>Present</c> when the
        /// own content (the diff from the remerge tree, a conflicted one's with its markers, to the merge) is on golden two-sided (T3), or
        /// when the merge is undecidable (octopus, failure) and <paramref name="tip"/> merged into golden changes nothing; <c>Unshipped</c>
        /// for own content not on golden; else <c>Unknown</c>.
        /// </summary>
        internal ShipCommit? MergeOwn(string merge, string tip)
        {
            var subject = Subject(merge);
            // check-fixes (ah2-1244, amends A7.2 step 3): merge-tree exits 1 on a conflict and still prints the remerge tree first
            if (Git(null, null, "log", "-1", "--format=%P%x00%T", merge) is { Ok: true } meta && meta.Stdout.Trim().Split('\0') is [var ps, var tree]
                && ps.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, var second]
                && Git(null, null, "merge-tree", "--write-tree", first, second) is { } remerge && (remerge.Ok || remerge.Exit == 1)
                && remerge.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var remergeTree, ..]
                && (remerge.Ok || (remergeTree.Length is 40 or 64 && remergeTree.All(char.IsAsciiHexDigit))))
            {
                if (remergeTree == tree.Trim())
                {
                    return null;
                }

                // own content present: T3 two-sided only (T2 and T4 do not apply)
                if (Git(null, null, "diff", "--binary", "--full-index", "--no-color", "--no-ext-diff", remergeTree, merge) is { Ok: true } own && PresentPatch(own.Stdout) is { } present)
                {
                    if (!present && !remerge.Ok && KeepsBothSides(own.Stdout))
                    {
                        return null;
                    }

                    return new ShipCommit(merge, subject, present ? ShipTier.Present : ShipTier.Unshipped);
                }
            }

            // undecidable: clears only when the whole branch adds nothing to golden
            return new ShipCommit(merge, subject, AddsNothing(GoldenSha, tip) ? ShipTier.Present : ShipTier.Unknown);
        }

        /// <summary>
        /// Merging <paramref name="tip"/> into commit <paramref name="at"/> is clean and changes nothing: its tree is <paramref name="at"/>'s. Cached per pair.
        /// With <paramref name="until"/> (pass time), its runs are <see cref="Soft"/> runs cut there: a cut answers false, is not cached, and never fails the pass.
        /// </summary>
        private bool AddsNothing(string at, string tip, TimeSpan? until = null)
        {
            var key = at + " " + tip;
            if (_addsNothing.TryGetValue(key, out var known))
            {
                return known;
            }

            (bool Ok, string Stdout)? Run(params string[] argv) =>
                until is { } end ? Soft(end - _clock.Elapsed, argv) : Git(null, null, argv) is { } r ? (r.Ok, r.Stdout) : null;

            (bool Ok, string Stdout)? no = (false, string.Empty);
            var atTree = Failed is null ? Run("rev-parse", at + "^{tree}") : no;
            var whole = atTree is { Ok: true } ? Run("merge-tree", "--write-tree", at, tip) : no;
            if (until is not null && (atTree is null || whole is null))
            {
                return false;
            }

            return _addsNothing[key] = whole is { Ok: true } w && atTree is { } t
                && w.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var wholeTree, ..]
                && wholeTree == t.Stdout.Trim();
        }

        /// <summary><c>sha NUL subject</c> lines of <c>golden..tip</c>, from one <see cref="Soft"/> run; null when it fails or is cut.</summary>
        internal string? Subjects(string tip) => Soft(budget, "log", "--format=%H%x00%s", tip, "^" + GoldenSha) is { Ok: true } r ? r.Stdout : null;

        /// <summary>A git run cut at <paramref name="limit"/> (or the budget left, if less) that never marks the pass failed; null when cut or out of time.</summary>
        private (bool Ok, string Stdout)? Soft(TimeSpan limit, params string[] argv)
        {
            var left = budget - _clock.Elapsed;
            limit = limit < left ? limit : left;
            if (limit <= TimeSpan.Zero)
            {
                return null;
            }

            var r = RawGit(runner, Root, null, null, limit, argv);
            return r.Exit is null || r.Cut ? null : (r.Ok, r.Stdout);
        }

        /// <summary>
        /// wrangl #132 F3 (adr-126): some first-parent golden commit since <c>merge-base(golden, tip)</c> that touches a path the branch changed
        /// already holds the tip's whole content (<see cref="AddsNothing"/>), so a squash merge reads shipped and stays so as golden moves on.
        /// False on no hit, a git failure, or once half the budget is spent, so the per-commit tiers still have time to run.
        /// </summary>
        internal bool Landed(string tip)
        {
            // every run of the walk is a Soft run cut at half the budget: a run-out falls through to the per-commit tiers, never fails the branch
            var end = budget / 2;
            if (Soft(end - _clock.Elapsed, "merge-base", GoldenSha, tip) is not { Ok: true } mb
                || Soft(end - _clock.Elapsed, "diff", "--name-only", "--no-renames", mb.Stdout.Trim(), tip) is not { Ok: true } changed
                || Soft(end - _clock.Elapsed, "log", "--first-parent", "--diff-merges=first-parent", "--no-renames", "--name-only", "--format=%x01%H", mb.Stdout.Trim() + ".." + GoldenSha) is not { Ok: true } log)
            {
                return false;
            }

            var paths = changed.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            foreach (var entry in log.Stdout.Split('\x01', StringSplitOptions.RemoveEmptyEntries))
            {
                if (_clock.Elapsed >= end)
                {
                    return false;
                }

                var lines = entry.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Skip(1).Any(paths.Contains) && AddsNothing(lines[0].Trim(), tip, end))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// T4: a non-merge golden commit on <c>merge-base(golden, tip)..golden</c> with the same subject and author email whose changed paths
        /// hold every path the commit changed. Its sha, or null.
        /// </summary>
        private string? Twin(string sha, string tip, string email, string subject)
        {
            if (Git(null, null, "merge-base", GoldenSha, tip) is not { Ok: true } mb)
            {
                return null;
            }

            var key = mb.Stdout.Trim();
            if (!_goldenLogs.TryGetValue(key, out var log))
            {
                if (Git(null, null, "log", "--no-merges", "--format=%x01%H%x00%ae%x00%s", "--name-only", key + ".." + GoldenSha) is not { Ok: true } listing)
                {
                    return null;
                }

                log = [];
                foreach (var (head, files) in LogEntries(listing.Stdout))
                {
                    var f = head.Split('\0');
                    if (f.Length == 3)
                    {
                        log.Add((f[0], f[1], f[2], files.ToHashSet(StringComparer.Ordinal)));
                    }
                }

                _goldenLogs[key] = log;
            }

            if (Git(null, null, "log", "-1", "--format=", "--name-only", sha) is not { Ok: true } changed)
            {
                return null;
            }

            var paths = changed.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return log.FirstOrDefault(g => g.Subject == subject && g.Email == email && paths.All(g.Files.Contains)).Sha;
        }

        public void Dispose()
        {
            if (_indexDir is not null)
            {
                try
                {
                    Directory.Delete(_indexDir, recursive: true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
