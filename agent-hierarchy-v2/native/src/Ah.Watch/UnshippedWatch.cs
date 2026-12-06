using System.Text.RegularExpressions;
using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Core.Time;
using Ah.Hierarchy;

namespace Ah.Watch;

/// <summary>
/// The unshipped check (spec unshipped-tracking §6, Amendments 3 A3.2, 10 A10.2, 11, 12 A12.3, 14 A14.5): every 30 minutes and after each
/// branch-sweep plan, once per repository (git common dir), it enumerates the local branches and work-tree HEADs, classifies them, and turns
/// each orphan into an item plus one Needs-you question per branch episode; it re-reads done items not yet verified and every unshipped item,
/// clearing what reached golden by T1–T3 (never T4) and unshipping what did not; and it asks about every team abandonment of user-decided work.
/// It decides; its host applies (A3.2). It never merges, archives, drops or moves a ref.
/// </summary>
internal sealed class UnshippedCheck(IBareHost host, IAlarmEpisodes episodes, Func<DateTimeOffset> now)
{
    /// <summary>The mail event each new park sends the Orchestrator (A11.6); a Needs-you event (<c>MessageClass</c>).</summary>
    public const string AlarmKind = "unshipped-branch";

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);

    /// <summary>What one branch's classification may take; a branch that runs out is skipped this pass and read again next.</summary>
    internal static readonly TimeSpan BranchBudget = TimeSpan.FromSeconds(30);

    private const string UnshippedState = "unshipped";

    /// <summary>How many passes an item may read <c>unverified</c> before the repo's one question is parked (§4.7).</summary>
    internal const int UnverifiedPasses = 2;

    /// <summary>One pass at a time across the bare-watch sweep and the housekeeping plan, so two passes never add the same orphan's item twice.</summary>
    private static readonly Lock PassGate = new();

    /// <summary>adr-22: a branch is classified again only when its tip or golden moved. ponytail: unbounded; keys of old golden shas stay until restart.</summary>
    private readonly Dictionary<string, ShipBranch> _cache = new(StringComparer.Ordinal);

    private DateTimeOffset? _last;

    /// <summary>Whether a pass is due now; a due answer starts the next interval.</summary>
    public bool Due()
    {
        var at = now();
        if (_last is { } last && at - last < Every)
        {
            return false;
        }

        _last = at;
        return true;
    }

    /// <summary>A hierarchy dir of a repository: its git top and the first of its teams not on hold, who is asked.</summary>
    private sealed record RepoDir(string Dir, string Top, StallTeam Asker, string? Store);

    /// <summary>A work item and the hierarchy dir (and work-id prefix) it lives in; item numbers are per dir.</summary>
    private sealed record DirItem(string Dir, string Prefix, string Asker, WorkItemView View)
    {
        public PlanItem Plan => View.Plan!;

        public string Id => HierarchyModule.WorkId(Prefix, View.Row.N);
    }

    /// <summary>
    /// One pass per repository (A12.3 (3)) over the hierarchy dirs of <paramref name="teams"/>, limited to the repository holding the tree
    /// <paramref name="repo"/> when given. A dir whose teams are all held is left out. A failed pass is journalled (<c>unshipped-error</c>), never thrown,
    /// so neither the bare-watch sweep nor the housekeeping plan that runs it is stopped by it.
    /// </summary>
    public void Pass(IReadOnlyList<StallTeam> teams, string? repo = null)
    {
        try
        {
            PassAll(teams, repo);
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            host.Journal(new JsonObject
            {
                ["at"] = Timestamps.ToIsoString(now()),
                ["kind"] = "unshipped-error",
                ["error_type"] = e.GetType().FullName ?? e.GetType().Name,
                ["error"] = e.Message,
            });
        }
    }

    private void PassAll(IReadOnlyList<StallTeam> teams, string? repo)
    {
        if (host.UnshippedGit is not { } runner)
        {
            return;
        }

        lock (PassGate)
        {
            var only = repo is null ? null : CommonDir(runner, repo);
            var repos = new Dictionary<string, List<RepoDir>>(StringComparer.Ordinal);
            foreach (var dir in teams.GroupBy(static t => t.HierarchyDir, StringComparer.Ordinal))
            {
                if (dir.FirstOrDefault(t => !host.TeamHeld(t)) is not { } asker
                    || HierarchyModule.TreeGit(runner, asker.Cwd, "rev-parse", "--show-toplevel") is not { Ok: true } top
                    || CommonDir(runner, asker.Cwd) is not { } common
                    || (only is not null && common != only))
                {
                    continue;
                }

                if (!repos.TryGetValue(common, out var dirs))
                {
                    repos[common] = dirs = [];
                }

                dirs.Add(new RepoDir(dir.Key, top.Stdout.Trim(), asker, asker.Name));
            }

            foreach (var (common, dirs) in repos)
            {
                PassRepo(runner, common, dirs);
            }
        }
    }

    private static string? CommonDir(IProcessRunner runner, string tree) =>
        HierarchyModule.TreeGit(runner, tree, "rev-parse", "--path-format=absolute", "--git-common-dir") is { Ok: true } r && r.Stdout.Trim().Length > 0
            ? r.Stdout.Trim().TrimEnd('/')
            : null;

    /// <summary>A branch or HEAD the pass will ask about once its item writes are applied.</summary>
    private sealed record Ask(string Branch, string Tip, IReadOnlyList<ShipCommit> Unshipped, IReadOnlyList<DirItem> Holders, int? AddedAt, string Why, string Left);

    /// <summary>
    /// One repository's pass. <paramref name="repo"/> (the common dir's path) keys every stamp and question; git runs in the main checkout; facts come
    /// from every hierarchy dir of the repository's work trees, with a team or without, and orphan items and questions go to the main checkout's
    /// dir only (A12.3 (3)), else the first; a dir with no team is read and asked in for no team (A18).
    /// </summary>
    private void PassRepo(IProcessRunner runner, string repo, List<RepoDir> dirs)
    {
        // paths are compared by their real form: a symlinked or slash-ended spelling of the same dir is the same dir
        var known = dirs.Select(d => host.UnshippedRealPath(d.Dir)).ToHashSet(StringComparer.Ordinal);
        string? mainReal = null;
        var trees = HierarchyModule.TreeGit(runner, dirs[0].Top, "worktree", "list", "--porcelain") is { Ok: true } list
            ? list.Stdout.Split('\n').Where(static l => l.StartsWith("worktree ", StringComparison.Ordinal)).Select(static l => l["worktree ".Length..].Trim()).ToList()
            : [];
        foreach (var tree in trees)
        {
            if (host.UnshippedHierarchyDir(tree) is not { Length: > 0 } hd || !Directory.Exists(hd))
            {
                continue;
            }

            var real = host.UnshippedRealPath(hd);
            // git lists the main work tree first
            mainReal ??= tree == trees[0] ? real : null;
            if (known.Add(real))
            {
                // the first team's Orchestrator is still the one mailed
                dirs.Add(new RepoDir(hd, tree, dirs[0].Asker, null));
            }
        }

        var main = dirs.FirstOrDefault(d => host.UnshippedRealPath(d.Dir) == mainReal) ?? dirs[0];
        var (root, home) = (main.Top, main.Dir);
        episodes.Put("unshipped-pass|" + repo, new JsonObject { ["at"] = Timestamps.ToIsoString(now()) });
        var golden = HierarchyModule.ReleaseRef(runner, root);
        if (golden.State != GoldenRefState.Valid || HierarchyModule.GitHeadOf(runner, root, golden.Ref!) is not { } goldenSha)
        {
            // §10: golden unresolved → no item writes for orphans; one question per repo (A11.7)
            Park(main, [], new UnshippedQuestion(
                $"unshipped:{repo}:golden-unresolved",
                "Unshipped check: integration branch unresolved",
                $"The unshipped check cannot tell what is shipped in {root}: its integration branch is {(golden.State == GoldenRefState.Invalid ? "set by " + HierarchyModule.ReleaseRefKey + " but does not resolve" : "unresolved (no " + HierarchyModule.ReleaseRefKey + ", no origin/HEAD, main or master)")}. Set it with git config {HierarchyModule.ReleaseRefKey} <ref>.",
                ["Set ah.releaseRef", "Leave it"],
                "Leave it",
                "soon"));
            return;
        }

        // a dir that cannot be read could hide a holder: the whole repository waits for the next pass rather than make a duplicate
        var read = new List<(RepoDir Dir, UnshippedFacts Facts)>();
        foreach (var d in dirs)
        {
            if (host.UnshippedFacts(d.Dir, d.Store) is not { } f)
            {
                return;
            }

            read.Add((d, f));
        }

        var goldenRef = golden.Ref!;
        var goldenLocal = HierarchyModule.ReleaseBranchPart(runner, root, goldenRef);
        if (HierarchyModule.ShipHeads(runner, root, goldenLocal) is not { } heads)
        {
            return;
        }

        var items = read.SelectMany(static r => r.Facts.Items.Where(static v => v.Plan is not null).Select(v => new DirItem(r.Dir.Dir, r.Facts.Prefix, r.Dir.Asker.Name, v))).ToList();
        var answered = read.SelectMany(static r => r.Facts.AnsweredKeys).ToHashSet(StringComparer.Ordinal);
        var parked = read.SelectMany(static r => r.Facts.ParkedKeys).ToHashSet(StringComparer.Ordinal);
        var writes = new List<UnshippedWrite>();
        var asks = new List<Ask>();
        var touched = new HashSet<DirItem>();
        var unclassified = new List<(string Branch, string Failure)>();
        foreach (var head in heads)
        {
            var b = Classify(runner, root, goldenRef, goldenSha, head.Tip);
            var episodeKey = $"unshipped|{repo}|{head.Branch}";
            var failedKey = $"unshipped-unclassified|{repo}|{head.Branch}";
            if (b.Failure is not null)
            {
                // read again next pass; a branch git keeps failing on is named in the repository's question, never left invisible
                var count = (episodes.Entry(failedKey)?.Get("count") is { IsNumber: true } n ? (int)n.AsNumber() : 0) + 1;
                episodes.Put(failedKey, new JsonObject { ["count"] = count });
                if (count > UnverifiedPasses)
                {
                    unclassified.Add((head.Branch, b.Failure));
                }

                continue;
            }

            episodes.Clear(failedKey);

            // orphan detection counts T1–T4 as not unshipped (§3)
            var unshipped = b.Commits.Where(static c => !HierarchyModule.ShipCovered(c.Tier)).ToList();
            if (unshipped.Count == 0 || read.Any(r => r.Facts.Abandoned.Any(a => a.Branch == head.Branch && a.Tip == head.Tip)))
            {
                episodes.Clear(episodeKey);
                continue;
            }

            var holders = Holding(items, head.Branch);
            if (holders.Count > 0)
            {
                // held (INV-1 a), in any dir of the repository: asked about only when the user decides it (§6.3)
                if (holders.FirstOrDefault(static v => v.Plan.Unshipped?.Decider == "user") is { } decided)
                {
                    asks.Add(new Ask(head.Branch, b.Tip, unshipped, holders, null, decided.Plan.Unshipped!.Why, decided.Plan.Unshipped.Left));
                }

                continue;
            }

            var attributed = Attribute(runner, root, goldenRef, head.Tip, unshipped, read, items);
            if (attributed.Any(static v => Open(v.Plan.State)))
            {
                // A11.3: an open item holds the branch for this pass, with no write
                continue;
            }

            var held = b.Commits.Where(static c => !HierarchyModule.ShipClears(c.Tier)).Select(static c => c.Sha).ToList();
            var done = attributed.Where(static v => v.Plan.State == "done").ToList();
            if (done.Count > 0)
            {
                // E13, Q2: commits after an item closed reopen it as unshipped
                const string left = "commits found on the branch after the item closed";
                foreach (var v in done)
                {
                    writes.Add(Placed(UnshippedWriteKind.Unship, v) with { Record = Record(head.Branch, b.Tip, held, "steps-after-close", left, v.Plan.Unshipped?.Decider == "user" ? "user" : "team", null, null) });
                    _ = touched.Add(v);
                }

                asks.Add(new Ask(head.Branch, b.Tip, unshipped, done, null, "steps-after-close", left));
                continue;
            }

            const string found = "nobody recorded what is left: found by the unshipped check";
            writes.Add(new UnshippedWrite(
                UnshippedWriteKind.AddItem,
                home,
                Stream: HierarchyModule.BacklogStream,
                Title: $"Unshipped branch {head.Branch}: {unshipped.Count} commits, no item",
                Record: Record(head.Branch, b.Tip, held, "found-by-check", found, "user", null, null)));
            asks.Add(new Ask(head.Branch, b.Tip, unshipped, [], writes.Count - 1, "found-by-check", found));
        }

        var unverified = Verify(runner, goldenSha, items, touched, writes);
        var applied = writes.Count == 0 ? [] : host.ApplyUnshipped(writes);
        foreach (var ask in asks)
        {
            AskOnce(main, repo, root, goldenRef, runner, items, answered, ask, ask.AddedAt is { } i && i < applied.Count ? applied[i].Id : null);
        }

        AskAbandoned(main, read, items, parked);
        if (unverified.Count + unclassified.Count > 0)
        {
            // A17.1: the key carries a digest of the sorted names, so a new name reopens the question as a tip move reopens a branch episode (Q4)
            var names = unverified.Concat(unclassified.Select(static u => "branch " + u.Branch)).Order(StringComparer.Ordinal).ToList();
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', names))))[..12];
            Park(main, [], new UnshippedQuestion(
                $"unshipped:{repo}:unverified:{digest}",
                "Unshipped check: git cannot classify",
                $"For more than {UnverifiedPasses} passes git could not classify these items and branches in {root}, so they read unshipped (unverified): {string.Join(", ", unverified.Concat(unclassified.Select(static u => $"branch {u.Branch} ({u.Failure})")))}.",
                ["Look into it", "Leave it"],
                "Leave it",
                "soon"));
        }
    }

    /// <summary>
    /// A14.5: one question (Keep / Restore) for every abandonment a team member made of an item whose unshipped record named the user as decider,
    /// unless a question for that item and tip is already parked, answered or not, in any dir of the repository.
    /// </summary>
    private void AskAbandoned(RepoDir home, List<(RepoDir Dir, UnshippedFacts Facts)> read, List<DirItem> items, HashSet<string> parked)
    {
        foreach (var (d, facts) in read)
        {
            foreach (var a in facts.Abandoned.Where(static a => a.DecidedBy.StartsWith("team:", StringComparison.Ordinal)))
            {
                if (items.FirstOrDefault(v => v.Dir == d.Dir && v.View.Row.N == a.Item) is not { } v || v.Plan.Unshipped?.Decider != "user"
                    || UnshippedQuestion.AbandonKey(v.Id, a.Tip) is var key && parked.Contains(key))
                {
                    continue;
                }

                Park(home, [v.Id], UnshippedQuestion.Abandoned(v.Id, a.DecidedBy, a.Why, a.Branch, a.Tip));
            }
        }
    }

    /// <summary>
    /// §6.2 step 4 and A10.2: every done item not yet stamped verified-shipped, and every unshipped item, classified again by the write path's own
    /// check. Done and on golden by T1–T3 → stamped (never read again); unshipped and on golden → <c>clear</c> (a done the pre-op check proves again);
    /// not on golden → <c>unship</c> (a done item, or an unverified record). Returns the items unverified for more than <see cref="UnverifiedPasses"/> passes.
    /// </summary>
    private List<string> Verify(IProcessRunner runner, string goldenSha, List<DirItem> items, HashSet<DirItem> touched, List<UnshippedWrite> writes)
    {
        var stuck = new List<string>();
        foreach (var v in items)
        {
            var plan = v.Plan;
            if (touched.Contains(v) || HierarchyModule.WorkIsContainerKind(plan.Kind) || plan.Kind == "gate"
                || !(plan.State == UnshippedState || (plan.State == "done" && episodes.Entry(VerifiedKey(v)) is null)))
            {
                continue;
            }

            // the record's branch and commits are not the fold's: an unshipped item is probed with them too, or it would read clear with nothing classified.
            // A12.2 (A17.2): the one candidate list, from the hints the write path builds; never ah/<item id>
            var recordShas = plan.Unshipped?.Unshipped.Where(s => !plan.Commits.Contains(s)).ToList() ?? [];
            var recordBranch = plan.Unshipped?.Branch is { Length: > 0 } rb && !rb.StartsWith("detached:", StringComparison.Ordinal) ? rb : null;
            var check = HierarchyModule.ShipCheck(runner, v.Dir, plan with { Branch = plan.Branch ?? recordBranch }, recordShas, host.UnshippedHints(v.Dir, v.View.Row, plan), HierarchyModule.ShipBudget);
            var unverifiedKey = $"unshipped-unverified|{v.Dir}|{v.View.Row.N}";
            if (check.Get("off") is { IsTruthy: true })
            {
                continue;
            }

            if (check.Get("unverified") is { IsText: true })
            {
                var count = (episodes.Entry(unverifiedKey)?.Get("count") is { IsNumber: true } n ? (int)n.AsNumber() : 0) + 1;
                episodes.Put(unverifiedKey, new JsonObject { ["count"] = count });
                if (count > UnverifiedPasses)
                {
                    stuck.Add(v.Id);
                }

                continue;
            }

            episodes.Clear(unverifiedKey);
            var tiers = Tiers(check, "branch_commits").Concat(Tiers(check, "recorded_tiers")).ToList();
            var held = tiers.Where(static c => !HierarchyModule.ShipClears(c.Tier)).Select(static c => c.Sha).Distinct(StringComparer.Ordinal).ToList();
            if (held.Count == 0)
            {
                var resolved = check.Get("branch") is { IsText: true } rbr && rbr.AsString().Length > 0;
                if (plan.State != "done" && tiers.Count == 0 && !resolved)
                {
                    // no branch resolved and no commit classified (a gone or detached branch, no shas): an unshipped item is never cleared on nothing
                    continue;
                }

                if (plan.State == "done")
                {
                    episodes.Put(VerifiedKey(v), new JsonObject { ["golden"] = goldenSha });
                }
                else
                {
                    // the record's shas ride on the done, so the write path's own check classifies them again
                    writes.Add(Placed(UnshippedWriteKind.Clear, v) with { Commits = recordShas });
                }

                continue;
            }

            if (plan.State == UnshippedState && plan.Unshipped?.Why.StartsWith("unverified", StringComparison.Ordinal) != true)
            {
                // already held with a classified record: it stays as it is until golden has it
                continue;
            }

            var branch = check.Get("branch") is { IsText: true } br ? br.AsString() : string.Empty;
            var tip = check.Get("tip") is { IsText: true } t && t.AsString().Length > 0 ? t.AsString() : held[^1];
            var twins = tiers.Where(static c => c.Tier == ShipTier.Twin && c.Twin is not null).Select(static c => c.Twin!).Select(static t => t[..Math.Min(7, t.Length)]).Distinct(StringComparer.Ordinal).ToList();
            var golden = check.Get("golden_ref") is { IsText: true } gr && gr.AsString().Length > 0 ? gr.AsString() : "the integration branch";
            var left = twins.Count > 0 && held.Count == tiers.Count(static c => c.Tier == ShipTier.Twin)
                ? $"twin of {string.Join(", ", twins)} on {golden}"
                : $"the merge: {held.Count} commit(s) not on {golden}";
            var mismatches = check.Get("mismatches") is { IsArray: true } m ? m.AsArray().Where(static x => x.IsText).Select(static x => x.AsString()).ToList() : [];
            if (plan.Commits.Count == 0)
            {
                mismatches.Add("none-recorded");
            }

            var heldBy = branch.Length == 0 ? null : Holding(items, branch).FirstOrDefault(h => h != v)?.Id;
            writes.Add(Placed(UnshippedWriteKind.Unship, v) with
            {
                Record = Record(branch, tip, held, "awaiting-merge", left, plan.Unshipped?.Decider == "user" ? "user" : "team", heldBy ?? plan.Unshipped?.HeldBy, mismatches),
            });
        }

        return stuck;
    }

    /// <summary>
    /// Parks the branch's question unless its episode already asked (§6.3, Q4): an episode opens when the branch first reads orphan or
    /// held by the user's word, and again only when its tip moved after the last question was answered.
    /// </summary>
    private void AskOnce(RepoDir home, string repo, string root, string goldenRef, IProcessRunner runner, List<DirItem> items, HashSet<string> answered, Ask ask, string? addedItem)
    {
        var episodeKey = $"unshipped|{repo}|{ask.Branch}";
        if (episodes.Entry(episodeKey) is { } open && open.Get("key") is { IsText: true } asked
            && (!answered.Contains(asked.AsString()) || (open.Get("tip") is { IsText: true } tip && tip.AsString() == ask.Tip)))
        {
            episodes.Put(episodeKey, open);
            return;
        }

        var ids = ask.Holders.Select(static v => v.Id).ToList();
        if (addedItem is not null)
        {
            ids.Add(addedItem);
        }

        var children = items.Where(v => v.Plan.Unshipped?.HeldBy is { } by && ids.Contains(by)).ToList();
        var holding = ask.Holders.Concat(children).ToList();
        var cls = holding.Any(static v => v.Plan.Area == "security") ? "blocker" : ask.Why.StartsWith("awaiting-user", StringComparison.Ordinal) ? "eventually" : "soon";
        var drift = HierarchyModule.ShipDriftOf(runner, root, goldenRef, ask.Tip);
        var mismatches = holding.SelectMany(static v => v.Plan.Unshipped?.Mismatches ?? []).Distinct(StringComparer.Ordinal).ToList();
        var lines = new List<string>();
        lines.AddRange(ask.Unshipped.Take(10).Select(static c => $"{c.Sha[..Math.Min(7, c.Sha.Length)]} {c.Subject}"));
        if (ask.Unshipped.Count > 10)
        {
            lines.Add($"… and {ask.Unshipped.Count - 10} more");
        }

        lines.Add($"why: {ask.Why}");
        lines.Add($"left: {ask.Left}");
        lines.Add(drift.Failure is null
            ? $"drift: behind {drift.Behind}, conflict {(drift.Conflict is { } c ? (c ? "yes" : "no") : "?")}{(drift.Files.Count > 0 ? ", files " + string.Join(", ", drift.Files.Take(10)) : string.Empty)}"
            : $"drift: unreadable ({drift.Failure})");
        if (mismatches.Count > 0)
        {
            lines.Add($"mismatches: {string.Join(", ", mismatches)}");
        }

        var conflict = drift.Failure is null && drift.Conflict is { } x ? (x ? "conflicts" : "no conflicts") : "conflicts unknown";
        var key = UnshippedQuestion.EpisodeKey(repo, ask.Branch, ask.Tip);
        var question = new UnshippedQuestion(
            key,
            ids.Count > 0 ? ids[0] : "unshipped",
            $"Merge, keep held, or abandon {ask.Branch}? {ask.Unshipped.Count} commit(s) not on {goldenRef}; behind {(drift.Failure is null ? drift.Behind.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown")}, {conflict}; {(ids.Count > 0 ? "held by " + string.Join(", ", ids) : "held by no item")}.",
            ["Merge it", "Keep it held (say why)", "Abandon it (archive)", $"Attach to item {(ids.Count > 0 ? ids[0] : "<id>")}"],
            "Keep it held (say why)",
            cls,
            string.Join("\n", lines));
        if (Park(home, ids, question))
        {
            episodes.Put(episodeKey, new JsonObject { ["key"] = key, ["tip"] = ask.Tip });
        }
    }

    /// <summary>Parks one question and, when this park wrote it, mails the asker's Orchestrator <see cref="AlarmKind"/> (A11.6). False when the park failed.</summary>
    private bool Park(RepoDir at, IReadOnlyList<string> items, UnshippedQuestion question)
    {
        var asker = at.Asker;
        var applied = host.ApplyUnshipped([new UnshippedWrite(UnshippedWriteKind.Park, at.Dir, Team: at.Store ?? string.Empty, Question: question)]);
        if (applied is not [{ Id: { } id } park])
        {
            return false;
        }

        if (park.Created && asker.OrchestratorAddress is { } to)
        {
            var list = new JsonArray();
            foreach (var item in items)
            {
                list.Add(item);
            }

            try
            {
                host.Mail(new WatchMail(to, asker.HierarchyDir, asker.Cwd, AlarmKind, $"{question.Header}: asked the user as {id} (class {question.Class}).", new JsonObject { ["key"] = question.Key, ["question"] = id, ["class"] = question.Class, ["items"] = list }, asker.OrchestratorSession));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or StoreUnavailableException)
            {
                // the question is parked and is what reaches the user; a refused mail is journalled and the pass goes on
                host.Journal(new JsonObject { ["at"] = Timestamps.ToIsoString(now()), ["kind"] = "unshipped-mail-error", ["to"] = to, ["question"] = id, ["error"] = e.Message });
            }
        }

        return true;
    }

    private ShipBranch Classify(IProcessRunner runner, string root, string goldenRef, string goldenSha, string tip)
    {
        var key = root + "|" + goldenSha + "|" + tip;
        if (_cache.TryGetValue(key, out var known))
        {
            return known;
        }

        var b = HierarchyModule.ClassifyBranch(runner, root, goldenRef, tip, BranchBudget);
        if (b.Failure is null)
        {
            _cache[key] = b;
        }

        return b;
    }

    /// <summary>
    /// §6.2 step 3: the items an orphan's commits name, in every dir of the repository, by the ids in their messages (<c>&lt;prefix&gt;-N</c>, each dir
    /// its own prefix) and by each dir's commit log. The stream record of the branch is not read (ASSUMPTION: A11.1's facts carry no stream records).
    /// </summary>
    private static List<DirItem> Attribute(IProcessRunner runner, string root, string goldenRef, string tip, IReadOnlyList<ShipCommit> unshipped, List<(RepoDir Dir, UnshippedFacts Facts)> read, List<DirItem> items)
    {
        var named = new HashSet<(string Dir, long N)>();
        var shas = unshipped.Select(static c => c.Sha).ToHashSet(StringComparer.Ordinal);
        var messages = HierarchyModule.TreeGit(runner, root, "log", "--no-merges", "--format=%x01%H%x00%B", goldenRef + ".." + tip) is { Ok: true } log
            ? log.Stdout.Split('\x01', StringSplitOptions.RemoveEmptyEntries).Select(static e => e.Split('\0', 2)).Where(p => p.Length == 2 && shas.Contains(p[0].Trim())).Select(static p => p[1]).ToList()
            : [];
        foreach (var (d, facts) in read)
        {
            foreach (var sha in shas)
            {
                if (facts.CommitItems.TryGetValue(sha, out var n))
                {
                    _ = named.Add((d.Dir, n));
                }
            }

            var id = new Regex(@"(?<![\w-])" + Regex.Escape(facts.Prefix) + @"-([0-9]+)\b", RegexOptions.CultureInvariant);
            foreach (var message in messages)
            {
                foreach (Match m in id.Matches(message))
                {
                    if (long.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var n))
                    {
                        _ = named.Add((d.Dir, n));
                    }
                }
            }
        }

        return [.. items.Where(v => named.Contains((v.Dir, v.View.Row.N)))];
    }

    /// <summary>The open items naming <paramref name="branch"/>, as their branch or their unshipped record's.</summary>
    private static List<DirItem> Holding(List<DirItem> items, string branch) =>
        [.. items.Where(v => Open(v.Plan.State) && (v.Plan.Branch == branch || v.Plan.Unshipped?.Branch == branch))];

    private static bool Open(string state) => state is not ("done" or "dropped");

    private static string VerifiedKey(DirItem v) => $"unshipped-verified|{v.Dir}|{v.View.Row.N}";

    private static UnshippedWrite Placed(UnshippedWriteKind kind, DirItem v) => new(kind, v.Dir, v.View.Row.Team, v.View.Row.Stream, v.View.Row.Item);

    private static UnshipRecord Record(string branch, string tip, List<string> held, string why, string left, string decider, string? heldBy, IReadOnlyList<string>? mismatches) =>
        new(branch, tip, [.. held.Take(50)], held.Count, why, left, decider, heldBy, mismatches is { Count: > 0 } ? [.. mismatches.Take(9)] : null);

    private static IEnumerable<ShipCommit> Tiers(JsonObject check, string key) =>
        check.Get(key) is { IsArray: true } list
            ? list.AsArray().Where(static c => c.IsMap).Select(static c => new ShipCommit(
                c.Member("sha") is { IsText: true } s ? s.AsString() : string.Empty,
                string.Empty,
                c.Member("tier") is { IsText: true } t && Enum.TryParse<ShipTier>(t.AsString(), true, out var tier) ? tier : ShipTier.Unknown,
                c.Member("twin") is { IsText: true } tw ? tw.AsString() : null))
            : [];
}

/// <summary>What one write of an unshipped pass does (spec unshipped-tracking Amendment 3 A3.2).</summary>
public enum UnshippedWriteKind
{
    /// <summary>A new backlog task titled <see cref="UnshippedWrite.Title"/>, then an <c>unship</c> write of <see cref="UnshippedWrite.Record"/> on it.</summary>
    AddItem,

    /// <summary>An <c>unship</c> row of <see cref="UnshippedWrite.Record"/> on the item.</summary>
    Unship,

    /// <summary>A <c>done</c> with <see cref="UnshippedWrite.Commits"/>, through the same paths, so the pre-op classification proves it again.</summary>
    Clear,

    /// <summary>One Needs-you question, <see cref="UnshippedWrite.Question"/>, deduped by its key.</summary>
    Park,
}

/// <summary>A Needs-you question of the unshipped check: dedupe key, header, text, option labels, default label, class, and the optional detail text drawn under the question (qa-full-text §3.2).</summary>
public sealed record UnshippedQuestion(string Key, string Header, string Text, IReadOnlyList<string> Options, string Default, string Class, string? Detail = null)
{
    /// <summary>The key of a branch episode (Amendment 3 G8): <paramref name="repo"/> is the git common dir (A12.3); a tip move is a new episode (Q4).</summary>
    public static string EpisodeKey(string repo, string branch, string tip) => $"unshipped:{repo}:{branch}:{Tip7(tip)}";

    /// <summary>The key of the notice an agent's abandonment of a <c>decider: user</c> item raises (G6 (3), A14.5).</summary>
    public static string AbandonKey(string item, string tip) => $"abandon:{item}:{Tip7(tip)}";

    /// <summary>The Keep / Restore question an agent's abandonment of a <c>decider: user</c> item raises, from <c>ah work drop --abandon</c> or the pass (G6 (3), A14.5).</summary>
    public static UnshippedQuestion Abandoned(string item, string decidedBy, string why, string branch, string tip) => new(
        AbandonKey(item, tip),
        $"Abandoned: {item}",
        $"{item} is decided by the user and was abandoned by {decidedBy}: {why}. Branch {branch} at {Tip7(tip)}. Restore reopens it as unshipped (ah work hold {item} --branch {branch}).",
        ["Keep abandoned", "Restore"],
        "Keep abandoned",
        "soon");

    private static string Tip7(string tip) => tip.Length > 7 ? tip[..7] : tip;
}

/// <summary>
/// One write the watch decided and its host applies (A3.2): the hierarchy dir, and for an item its placement (<see cref="Team"/> empty and
/// <see cref="Stream"/> <c>backlog</c> for a backlog row, as <see cref="WorkRow"/> places it); the park's team names the store it goes to.
/// </summary>
public sealed record UnshippedWrite(
    UnshippedWriteKind Kind,
    string Dir,
    string Team = "",
    string Stream = "",
    string? Item = null,
    UnshipRecord? Record = null,
    IReadOnlyList<string>? Commits = null,
    string? Title = null,
    UnshippedQuestion? Question = null)
{
    /// <summary>Whether the write's item is a backlog row.</summary>
    public bool IsBacklog => Team.Length == 0 && Stream == HierarchyModule.BacklogStream;
}

/// <summary>
/// What applying one write gave: the item id it wrote (the new item's for <see cref="UnshippedWriteKind.AddItem"/>) or the park's question id, else the
/// error; for a park, <see cref="Created"/> is false when a question with its key was already there.
/// </summary>
public sealed record UnshippedApplied(UnshippedWrite Write, string? Id, string? Error, bool Created = true);

/// <summary>
/// An abandonment record read from a drop row (Amendment 3 G6): the dropped item's number in its dir, who decided (<c>user</c> or
/// <c>team:&lt;member&gt;</c>), why, and the branch and its tip at drop time.
/// </summary>
public sealed record UnshippedAbandon(long Item, string DecidedBy, string Why, string Branch, string Tip);

/// <summary>
/// What the unshipped pass reads of one hierarchy dir (Amendment 11 A11.1): the work-id prefix, the work board's items, the commit log
/// (full sha → work item number), the abandonment records, and the dedupe keys of the parked questions: all of them, and those answered.
/// </summary>
public sealed record UnshippedFacts(
    string Prefix,
    IReadOnlyList<WorkItemView> Items,
    IReadOnlyDictionary<string, long> CommitItems,
    IReadOnlyList<UnshippedAbandon> Abandoned,
    IReadOnlySet<string> AnsweredKeys,
    IReadOnlySet<string> ParkedKeys);
