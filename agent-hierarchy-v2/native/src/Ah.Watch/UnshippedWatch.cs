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

    /// <summary>adr-120: the mail event a finding sends under surface <c>notify</c>; in neither Needs-you nor noise (<c>MessageClass</c>), so it reads as work.</summary>
    public const string NoticeKind = "unshipped-notice";

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);

    /// <summary>What one branch's classification may take; a branch that runs out is skipped this pass and read again next.</summary>
    internal static readonly TimeSpan BranchBudget = TimeSpan.FromSeconds(30);

    private const string UnshippedState = "unshipped";

    /// <summary>How many passes an item may read <c>unverified</c> before the repo's one question is parked (§4.7).</summary>
    internal const int UnverifiedPasses = 2;

    /// <summary>ah2-1380: how many orphan asks one other branch must cover before they become one integration-ref question.</summary>
    internal const int IntegrationRefAsks = 3;

    /// <summary>One pass at a time across the bare-watch sweep and the housekeeping plan, so two passes never add the same orphan's item twice.</summary>
    private static readonly Lock PassGate = new();

    /// <summary>adr-22: a branch is classified again only when its tip or golden moved. ponytail: unbounded; keys of old golden shas stay until restart.</summary>
    private readonly Dictionary<string, (ShipBranch Branch, IReadOnlyList<string> OnDefault)> _cache = new(StringComparer.Ordinal);

    private DateTimeOffset? _last;

    /// <summary>The settings of the repository being passed, read once per repository pass (PassGate keeps passes one at a time).</summary>
    private UnshippedSettings _settings = UnshippedSettings.Default;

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
    /// <remarks>
    /// <paramref name="Orphan"/>: a <c>steps-after-close</c> or <c>found-by-check</c> ask, which the integration-ref question may cover (ah2-1380);
    /// <paramref name="Flips"/>: the indices in the pass's writes of a <c>steps-after-close</c> ask's Unship writes, held back with the ask.
    /// </remarks>
    private sealed record Ask(string Branch, string Tip, IReadOnlyList<ShipCommit> Unshipped, IReadOnlyList<DirItem> Holders, int? AddedAt, string Why, string Left, bool Orphan = false, IReadOnlyList<int>? Flips = null);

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
        _settings = host.UnshippedSettings(home);
        episodes.Put("unshipped-pass|" + repo, new JsonObject { ["at"] = Timestamps.ToIsoString(now()) });
        if (_settings.Scope == "off")
        {
            // adr-120: the watch is off for this repository; items keep their state until it is on again or 'ah work unshipped --recheck'
            return;
        }

        var golden = HierarchyModule.ReleaseRef(runner, root);
        var unresolvedKey = $"unshipped:{repo}:golden-unresolved";
        if (golden.State != GoldenRefState.Valid || HierarchyModule.GitRefOf(runner, root, golden.Ref!) is not { } goldenSha)
        {
            // §10: golden unresolved → no item writes for orphans; one question per repo (A11.7)
            Park(main, [], new UnshippedQuestion(
                unresolvedKey,
                "Main branch not known",
                $"Wrangl, the plugin that runs your agent teams, looks for finished work that was never merged. It cannot tell which branch is this project's main one, so it has stopped looking. Should the team set the main branch? (Project folder: {root})",
                ["Set the main branch", "Leave it"],
                "Leave it",
                "soon",
                (golden.State == GoldenRefState.Invalid
                    ? $"This project's settings name a main branch that does not exist (git setting {HierarchyModule.ReleaseRefKey})."
                    : $"This project's settings name no main branch, and none of the usual ones was found (git setting {HierarchyModule.ReleaseRefKey}; tried origin/HEAD, main and master).")
                    + $"\nCommands:\nSet the main branch: git config {HierarchyModule.ReleaseRefKey} <ref>")
            {
                Notes = ["The team tells Wrangl which branch is the main one. To name the branch now, choose Other and type it.", "Nothing changes. Wrangl does not look for unmerged work in this project until the main branch is set."],
            });
            return;
        }

        // adr-120: golden resolves again, so a later break notifies again
        episodes.Clear(NoticeEpisode(unresolvedKey));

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
        var commitSets = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var fallback = HierarchyModule.ShipDefaultRef(runner, root, goldenSha);
        // adr-120 (D6): scope tracked reads only the branches ah made or recorded: stream branches, item branches, ah/…
        var tracked = _settings.Scope == "all"
            ? null
            : read.SelectMany(static r => r.Facts.StreamBranches ?? [])
                .Concat(items.SelectMany(static v => new[] { v.Plan.Branch, v.Plan.Unshipped?.Branch }).OfType<string>())
                .ToHashSet(StringComparer.Ordinal);
        foreach (var head in heads)
        {
            if (tracked is not null && !tracked.Contains(head.Branch) && !head.Branch.StartsWith("ah/", StringComparison.Ordinal))
            {
                continue;
            }

            var (b, onDefault) = Classify(runner, root, goldenRef, goldenSha, fallback, head.Tip);
            var episodeKey = $"unshipped|{repo}|{head.Branch}";
            var failedKey = $"unshipped-unclassified|{repo}|{head.Branch}";
            if (b.Failure is not null)
            {
                // read again next pass; a branch git keeps failing on is named in the repository's question, never left invisible
                var count = (episodes.Entry(failedKey)?.Get("count") is { IsNumber: true } n ? (int)n.AsNumber() : 0) + 1;
                episodes.Put(failedKey, new JsonObject { ["count"] = count });
                // check-fixes (ah2-1244): a branch the user is already asked about is not named again in "cannot classify"
                if (count > UnverifiedPasses && !LiveEpisode(repo, head.Branch))
                {
                    unclassified.Add((head.Branch, b.Failure));
                }

                continue;
            }

            episodes.Clear(failedKey);
            // adr-119 (Amendment 1): less what only the default ref covers, so a branch whose work is there is never proposed as X
            commitSets[head.Branch] = b.Commits.Select(static c => c.Sha).Except(onDefault, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);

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
                // spec hold-stops-unshipped §3.3: the user's hold covers the tip it was taken at; a moved tip asks again
                if (holders.Any(v => v.Plan.State == "unshipped" && v.Plan.Unshipped is { Decider: "user", HeldTip: { Length: > 0 } heldTip } && heldTip == head.Tip))
                {
                    continue;
                }

                // held (INV-1 a), in any dir of the repository: asked about only when the user decides it (§6.3)
                if (holders.FirstOrDefault(static v => v.Plan.Unshipped?.Decider == "user") is { } decided)
                {
                    asks.Add(new Ask(head.Branch, b.Tip, unshipped, holders, null, decided.Plan.Unshipped!.Why, decided.Plan.Unshipped.Left));
                }

                continue;
            }

            var (attributed, recorded) = Attribute(runner, root, goldenRef, head.Tip, unshipped, read, items);
            if (attributed.Any(static v => Open(v.Plan.State)) || recorded.Any(static v => Open(v.Plan.State)))
            {
                // A11.3: an open item holds the branch for this pass, with no write
                continue;
            }

            var held = b.Commits.Where(static c => !HierarchyModule.ShipClears(c.Tier)).Select(static c => c.Sha).ToList();
            var done = attributed.Where(static v => v.Plan.State == "done").ToList();
            if (done.Count > 0)
            {
                // E13, Q2: commits after an item closed reopen it as unshipped
                const string left = UnshippedQuestion.LeftAfterClose;
                var flips = new List<int>();
                foreach (var v in done)
                {
                    flips.Add(writes.Count);
                    writes.Add(Placed(UnshippedWriteKind.Unship, v) with { Record = Record(head.Branch, b.Tip, held, "steps-after-close", left, v.Plan.Unshipped?.Decider == "user" ? "user" : "team", null, null) });
                    _ = touched.Add(v);
                }

                asks.Add(new Ask(head.Branch, b.Tip, unshipped, done, null, "steps-after-close", left, Orphan: true, Flips: flips));
                continue;
            }

            // ah2-1410 B1: a done item owning the branch by its recorded commit is left untouched for Verify, which unships it awaiting-merge
            if (recorded.Any(static v => v.Plan.State == "done"))
            {
                continue;
            }

            const string found = UnshippedQuestion.LeftUnknown;
            if (_settings.Notify)
            {
                // adr-120 (D4): no found-by-check item under notify; the ask is still made, so the integration-ref question still sees it
                asks.Add(new Ask(head.Branch, b.Tip, unshipped, [], null, "found-by-check", found, Orphan: true));
                continue;
            }

            writes.Add(new UnshippedWrite(
                UnshippedWriteKind.AddItem,
                home,
                Stream: HierarchyModule.BacklogStream,
                Title: $"{UnshippedQuestion.FoundTitle}{head.Branch}: {unshipped.Count} commits, no item",
                Record: Record(head.Branch, b.Tip, held, "found-by-check", found, "user", null, null)));
            asks.Add(new Ask(head.Branch, b.Tip, unshipped, [], writes.Count - 1, "found-by-check", found, Orphan: true));
        }

        // Amendment 1: before Verify, which only appends; a held ask's items stay in touched, so Verify neither flips nor stamps them
        AskIntegrationRef(main, repo, golden.Name!, goldenLocal, commitSets, answered, asks, writes);
        var unverified = Verify(runner, repo, goldenSha, items, touched, writes);
        var applied = writes.Count == 0 ? [] : host.ApplyUnshipped(writes);
        foreach (var ask in asks)
        {
            var added = ask.AddedAt is { } i && i < applied.Count ? applied[i] : null;
            AskOnce(main, repo, root, golden, runner, items, answered, ask, added?.Id, added?.Write.Title);
        }

        AskAbandoned(main, read, items, parked);
        if (unverified.Count + unclassified.Count > 0)
        {
            // A17.1: the key carries a digest of the sorted names, so a new name reopens the question as a tip move reopens a branch episode (Q4)
            var names = unverified.Concat(unclassified.Select(static u => "branch " + u.Branch)).Order(StringComparer.Ordinal).ToList();
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', names))))[..12];
            var question = new UnshippedQuestion(
                $"unshipped:{repo}:unverified:{digest}",
                "Some work could not be checked",
                $"Wrangl, the plugin that runs your agent teams, checks whether finished work has been merged. For some work, git has failed to answer more than {UnverifiedPasses} times in a row. Until it answers, that work counts as not merged. Should the team find out why? (In {root}: {string.Join(", ", unverified.Concat(unclassified.Select(static u => $"branch {u.Branch} ({u.Failure})")))})",
                ["Look into it", "Leave it"],
                "Leave it",
                "soon")
            {
                Notes = ["The team finds out why git cannot answer and tells you.", "Nothing changes. This work keeps counting as not merged until git can answer."],
            };
            if (_settings.Notify)
            {
                NoticeNewNames(main, repo, names, question);
            }
            else
            {
                ParkQuestion(main, [], question);
            }
        }

        // needs-you-cards §3.3: after the pass's writes, every open card in the stores it read closes when its subject is settled
        foreach (var (dir, store) in dirs.Select(static d => (d.Dir, d.Store)).Distinct())
        {
            _ = host.CloseSettledCards(dir, store, repo, root);
        }
    }

    /// <summary>
    /// ah2-1380 (S1a): the head X whose commit set holds the tips of the most orphan asks on other branches (ties: the larger set, then the ordinal
    /// name; golden's local branch is never X). When X covers at least <see cref="IntegrationRefAsks"/> and its question is unanswered, those asks
    /// and X's own orphan ask are not asked, none of their writes (AddItem, steps-after-close Unship) is applied, and one integration-ref question
    /// is parked. Runs before Verify, so the held items stay touched and stay done this pass. No git: the sets are the classified heads' golden..tip
    /// commits.
    /// </summary>
    private void AskIntegrationRef(RepoDir main, string repo, string goldenName, string? goldenLocal, Dictionary<string, HashSet<string>> commitSets, HashSet<string> answered, List<Ask> asks, List<UnshippedWrite> writes)
    {
        var orphans = asks.Where(static a => a.Orphan).ToList();
        var best = commitSets.Where(s => s.Key != goldenLocal)
            .Select(s => (X: s.Key, Set: s.Value, Covered: orphans.Where(a => a.Branch != s.Key && s.Value.Contains(a.Tip)).ToList()))
            .OrderByDescending(static c => c.Covered.Count).ThenByDescending(static c => c.Set.Count).ThenBy(static c => c.X, StringComparer.Ordinal)
            .FirstOrDefault();
        var key = $"unshipped:{repo}:integration-ref:{best.X}";
        if (best.Covered is not { Count: >= IntegrationRefAsks } covered || answered.Contains(key))
        {
            return;
        }

        var x = best.X;
        // Amendment 1: a held ask holds back every write of its pass, its AddItem and its Unship flips, X's own orphan ask included
        var held = covered.Concat(orphans.Where(a => a.Branch == x)).ToList();
        _ = asks.RemoveAll(held.Contains);
        var dropped = held.SelectMany(static a => (a.AddedAt is { } at ? [at] : Array.Empty<int>()).Concat(a.Flips ?? [])).ToHashSet();
        var moved = new Dictionary<int, int>();
        var kept = new List<UnshippedWrite>();
        for (var i = 0; i < writes.Count; i++)
        {
            if (!dropped.Contains(i))
            {
                moved[i] = kept.Count;
                kept.Add(writes[i]);
            }
        }

        writes.Clear();
        writes.AddRange(kept);
        for (var i = 0; i < asks.Count; i++)
        {
            if (asks[i].AddedAt is { } at)
            {
                asks[i] = asks[i] with { AddedAt = moved[at] };
            }
        }

        var names = covered.Select(static a => a.Branch).ToList();
        var lines = names.Take(10).ToList();
        if (names.Count > 10)
        {
            lines.Add($"… and {names.Count - 10} more");
        }

        lines.Insert(0, $"Branches whose work is all on the other branch ({x}):");
        lines.Add("Commands:");
        lines.Add($"Use {x} as the main branch: git config {HierarchyModule.ReleaseRefKey} {x}");
        Park(main, [], new UnshippedQuestion(
            key,
            "Main branch may be set wrong",
            $"Wrangl, the plugin that runs your agent teams, looks for finished work that was never merged into this project's main branch ({goldenName}). Work from {names.Count} branches is missing there, but all of it is on one other branch ({x}), so Wrangl may be looking at the wrong one. Should it treat that other branch as the main one? ({goldenName} is {best.Set.Count} commit(s) behind {x}.)",
            [$"Use {x} as the main branch", "Leave it"],
            "Leave it",
            "soon",
            string.Join("\n", lines))
        {
            Notes = [$"The team tells Wrangl that the other branch ({x}) is the main one. No work is moved or merged.", $"Nothing changes. Wrangl keeps comparing work with the current main branch ({goldenName})."],
        });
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

                // adr-120 (D5): guards the user's own decision, so it parks whatever the surface
                ParkQuestion(home, [v.Id], UnshippedQuestion.Abandoned(v.Id, a.DecidedBy, a.Why, a.Branch, a.Tip, v.Plan.Title));
            }
        }
    }

    /// <summary>
    /// §6.2 step 4 and A10.2: every done item not yet stamped verified-shipped, and every unshipped item, classified again by the write path's own
    /// check. Done and on golden by T1–T3 → stamped (never read again); unshipped and on golden → <c>clear</c> (a done the pre-op check proves again);
    /// not on golden → <c>unship</c> (a done item, or an unverified record). Returns the items unverified for more than <see cref="UnverifiedPasses"/> passes.
    /// </summary>
    private List<string> Verify(IProcessRunner runner, string repo, string goldenSha, List<DirItem> items, HashSet<DirItem> touched, List<UnshippedWrite> writes)
    {
        var stuck = new List<string>();
        foreach (var v in items)
        {
            var plan = v.Plan;
            if (touched.Contains(v) || !(plan.State == UnshippedState || (plan.State == "done" && episodes.Entry(VerifiedKey(v)) is null)))
            {
                continue;
            }

            // unshipped-repair (ah2-1278): the one per-item decision, shared with 'ah work unshipped --recheck'; ShipCheck reads the record itself
            if (HierarchyModule.ShipRecheckOf(runner, v.Dir, plan, host.UnshippedHints(v.Dir, v.View.Row, plan)) is not { Kind: not ShipRecheckKind.Off } r)
            {
                continue;
            }

            var check = r.Check;
            var unverifiedKey = $"unshipped-unverified|{v.Dir}|{v.View.Row.N}";
            if (r.Kind == ShipRecheckKind.Unverified)
            {
                var count = (episodes.Entry(unverifiedKey)?.Get("count") is { IsNumber: true } n ? (int)n.AsNumber() : 0) + 1;
                episodes.Put(unverifiedKey, new JsonObject { ["count"] = count });
                // check-fixes (ah2-1244): an item whose record names a branch the user is already asked about is not named again
                if (count > UnverifiedPasses && !(plan.Unshipped?.Branch is { Length: > 0 } askedBranch && LiveEpisode(repo, askedBranch)))
                {
                    stuck.Add(v.Id);
                }

                continue;
            }

            episodes.Clear(unverifiedKey);
            var tiers = r.Tiers;
            var held = r.Held.ToList();
            if (r.Kind == ShipRecheckKind.Nothing)
            {
                // no branch resolved and no commit classified (a gone or detached branch, no shas): an unshipped item is never cleared on nothing
                continue;
            }

            if (r.Kind == ShipRecheckKind.Shipped)
            {
                if (plan.State == "done")
                {
                    episodes.Put(VerifiedKey(v), new JsonObject { ["golden"] = goldenSha });
                }
                else
                {
                    // unshipped-repair: the clear carries no commits, so a record's ids never become the fold's; the write path reads the record itself
                    writes.Add(Placed(UnshippedWriteKind.Clear, v));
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
                Record = Record(branch, tip, held, "awaiting-merge", left, plan.Unshipped?.Decider == "user" ? "user" : "team", heldBy ?? plan.Unshipped?.HeldBy, mismatches, plan.Unshipped?.Decider == "user" ? plan.Unshipped.HeldTip : null),
            });
        }

        return stuck;
    }

    /// <summary>
    /// Parks the branch's question unless its episode already asked (§6.3, Q4): an episode opens when the branch first reads orphan or
    /// held by the user's word, and again only when its tip moved after the last question was answered.
    /// </summary>
    private void AskOnce(RepoDir home, string repo, string root, GoldenRef golden, IProcessRunner runner, List<DirItem> items, HashSet<string> answered, Ask ask, string? addedItem, string? addedTitle = null)
    {
        var episodeKey = $"unshipped|{repo}|{ask.Branch}";
        // adr-120: a notice has no answer to wait for, so under notify only the same tip is already told
        if (episodes.Entry(episodeKey) is { } open && open.Get("key") is { IsText: true } asked
            && ((!_settings.Notify && !answered.Contains(asked.AsString())) || (open.Get("tip") is { IsText: true } tip && tip.AsString() == ask.Tip)))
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
        var drift = HierarchyModule.ShipDriftOf(runner, root, golden.Ref!, ask.Tip);
        var mismatches = holding.SelectMany(static v => v.Plan.Unshipped?.Mismatches ?? []).Distinct(StringComparer.Ordinal).ToList();
        // Amendment 1: every line above "Commands:" is for the user; the record's codes are said in words
        var lines = new List<string> { $"Why you are asked: {UnshippedQuestion.WhyText(ask.Why)}" };
        if (UnshippedQuestion.LeftText(ask.Left) is { } left)
        {
            lines.Add($"What is left to do: {left}");
        }

        lines.Add(drift.Failure is null
            ? $"The shared branch has {(drift.Behind == 1 ? "1 newer commit" : $"{drift.Behind} newer commits")}. {(drift.Conflict is { } c ? (c ? "Merging would cause conflicts." : "Merging would cause no conflicts.") : "Git could not tell whether merging would cause conflicts.")}"
            : $"Git could not compare this work with the shared branch ({drift.Failure}).");
        if (drift.Files.Count > 0)
        {
            lines.Add($"Files changed on both sides: {string.Join(", ", drift.Files.Take(10))}{(drift.Files.Count > 10 ? $", and {drift.Files.Count - 10} more" : string.Empty)}");
        }

        if (mismatches.Count > 0)
        {
            lines.Add($"The team's record of this work does not match git: {string.Join("; ", mismatches.Select(UnshippedQuestion.MismatchText))}");
        }

        lines.Add("Work on the branch, by commit:");
        lines.AddRange(ask.Unshipped.Take(10).Select(static c => $"{c.Subject} ({c.Sha[..Math.Min(7, c.Sha.Length)]})"));
        if (ask.Unshipped.Count > 10)
        {
            lines.Add($"… and {ask.Unshipped.Count - 10} more");
        }

        // lane-run4 K2 (S5): the commands that apply an answer, filled in; text only, nothing applies them
        var item = ids.Count > 0 ? ids[0] : "<id>";
        // a detached HEAD is no branch the hold can name: the placeholder stands in
        var holdBranch = ask.Branch.StartsWith("detached:", StringComparison.Ordinal) ? "<branch>" : ask.Branch;
        lines.Add("Commands:");
        lines.Add($"Keep it for later: ah work hold {item} --branch {holdBranch} --why \"awaiting-user: <reason>\" --left \"<text>\" --decider user");
        lines.Add($"Abandon it: ah work drop {item} --note \"<text>\" --abandon \"<why>\" --decided-by user --answer <this question's id>");

        // needs-you-cards §3.6: plain sentences lead; the facts and every command go in the detail
        var key = UnshippedQuestion.EpisodeKey(repo, ask.Branch, ask.Tip);
        var title = ids.Count == 0 ? null : ask.Holders.FirstOrDefault(v => v.Id == ids[0])?.Plan.Title ?? addedTitle;
        var forItem = ids.Count == 0 ? string.Empty
            : $"; work item: {ids[0]}{(ids.Count > 1 ? $", +{(ids.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} more" : string.Empty)}";
        var happened = UnshippedQuestion.OwnTitle(title) is { } named ? $"The team did work on \"{named}\" that was never merged into the shared branch ({golden.Name})."
            : $"Wrangl, the plugin that runs your agent teams, found work that was never merged into the shared branch ({golden.Name}), and nobody recorded what it is for.";
        var question = new UnshippedQuestion(
            key,
            ids.Count > 0 ? $"Work not merged yet ({ids[0]})" : "Work not merged yet",
            $"{happened} Should the team merge it, keep it for later, or abandon it? (Branch: {ask.Branch}, {(ask.Unshipped.Count == 1 ? "1 commit" : $"{ask.Unshipped.Count} commits")}{forItem})",
            ["Merge it", "Keep it for later", "Abandon it (archive)", $"Attach to item {(ids.Count > 0 ? ids[0] : "<id>")}"],
            "Keep it for later",
            cls,
            string.Join("\n", lines))
        {
            Items = ids,
            Notes =
            [
                $"The team merges this work into the shared branch ({golden.Name}).",
                "The work waits on its branch and nothing changes. You are asked again only if more work is added to it.",
                "The team gives up this work. The branch is saved in an archive first, and its work item is closed as abandoned.",
                "The team records this branch as part of that work item, which then keeps track of it.",
            ],
        };
        if (Park(home, ids, question))
        {
            episodes.Put(episodeKey, new JsonObject { ["key"] = key, ["tip"] = ask.Tip });
        }
    }

    /// <summary>A finding, as the repository's <c>unshipped.surface</c> says (adr-120 D5): a notice, or a parked Needs-you question. False when nothing reached the user.</summary>
    private bool Park(RepoDir at, IReadOnlyList<string> items, UnshippedQuestion question) =>
        _settings.Notify ? Notice(at, items, question) : ParkQuestion(at, items, question);

    private static string NoticeEpisode(string key) => "unshipped-notice|" + key;

    /// <summary>
    /// adr-120 (D2, D3): mails the asker's Orchestrator one <see cref="NoticeKind"/> per question key, under an id digested from the key so a repeat
    /// delivery adds nothing. False when there is no Orchestrator to mail or the mail was refused (journalled; the next pass tries again).
    /// </summary>
    private bool Notice(RepoDir at, IReadOnlyList<string> items, UnshippedQuestion question)
    {
        var sent = NoticeEpisode(question.Key);
        if (episodes.Entry(sent) is { } told)
        {
            // seen again while its cause lasts, so the 7-day forget never drops it and tells it again
            episodes.Put(sent, told);
            return true;
        }

        var asker = at.Asker;
        if (asker.OrchestratorAddress is not { } to)
        {
            return false;
        }

        var list = new JsonArray();
        foreach (var item in items)
        {
            list.Add(item);
        }

        var data = new JsonObject { ["key"] = question.Key, ["header"] = question.Header, ["class"] = question.Class, ["items"] = list };
        if (question.Detail is { } detail)
        {
            data["detail"] = detail;
        }

        var id = "unshipped-notice-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(question.Key)))[..16];
        try
        {
            host.Mail(new WatchMail(to, asker.HierarchyDir, asker.Cwd, NoticeKind, $"{question.Header}: {question.Text} Nothing to do now: you are asked when its team or lane closes.", data, asker.OrchestratorSession, id));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or StoreUnavailableException)
        {
            host.Journal(new JsonObject { ["at"] = Timestamps.ToIsoString(now()), ["kind"] = "unshipped-mail-error", ["to"] = to, ["key"] = question.Key, ["error"] = e.Message });
            return false;
        }

        episodes.Put(sent, new JsonObject { ["at"] = Timestamps.ToIsoString(now()) });
        return true;
    }

    /// <summary>
    /// wrangl #132 F2: the "could not be checked" notice is mailed only when its set holds a name not yet told. One episode per told name, refreshed
    /// every pass it appears and dropped by the 7-day forget once it stops; never cleared when the set empties, or a flap would tell it again.
    /// </summary>
    private void NoticeNewNames(RepoDir at, string repo, IReadOnlyList<string> names, UnshippedQuestion question)
    {
        var keys = names.Select(n => NoticeEpisode($"unshipped:{repo}:told:{n}")).ToList();
        var fresh = false;
        foreach (var key in keys)
        {
            if (episodes.Entry(key) is { } told)
            {
                episodes.Put(key, told);
            }
            else
            {
                fresh = true;
            }
        }

        if (!fresh || !Notice(at, [], question))
        {
            return;
        }

        foreach (var key in keys)
        {
            episodes.Put(key, new JsonObject { ["at"] = Timestamps.ToIsoString(now()) });
        }
    }

    /// <summary>Parks one question and, when this park wrote it, mails the asker's Orchestrator <see cref="AlarmKind"/> (A11.6). False when the park failed.</summary>
    private bool ParkQuestion(RepoDir at, IReadOnlyList<string> items, UnshippedQuestion question)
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

    /// <summary>A head against golden, and against <paramref name="fallback"/> (adr-119) for what golden does not cover; both within <see cref="BranchBudget"/>.</summary>
    private (ShipBranch Branch, IReadOnlyList<string> OnDefault) Classify(IProcessRunner runner, string root, string goldenRef, string goldenSha, (string Ref, string Sha)? fallback, string tip)
    {
        var key = root + "|" + goldenSha + (fallback is { } f ? "+" + f.Sha : string.Empty) + "|" + tip;
        if (_cache.TryGetValue(key, out var known))
        {
            return known;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var first = HierarchyModule.ClassifyBranch(runner, root, goldenRef, tip, BranchBudget);
        var b = HierarchyModule.CoverOnDefault(runner, root, first, () => fallback?.Ref, BranchBudget - clock.Elapsed is var left && left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1));
        if (b.Branch.Failure is null)
        {
            _cache[key] = b;
        }

        return b;
    }

    /// <summary>
    /// §6.2 step 3: the items an orphan's commits name, in every dir of the repository, by the ids in their messages (<c>&lt;prefix&gt;-N</c>, each dir
    /// its own prefix) and by each dir's commit log. The stream record of the branch is not read (ASSUMPTION: A11.1's facts carry no stream records).
    /// </summary>
    private static (List<DirItem> Named, List<DirItem> Recorded) Attribute(IProcessRunner runner, string root, string goldenRef, string tip, IReadOnlyList<ShipCommit> unshipped, List<(RepoDir Dir, UnshippedFacts Facts)> read, List<DirItem> items)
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

        // ah2-1410 B1: an item whose recorded commits (Plan.Commits, prefix either way, as HierarchyModule.SameSha) hold one of the unshipped shas
        // ponytail: duplicates SameSha (private, in Hierarchy); merge into one helper once both run9 parts land
        var recorded = items.Where(v => !named.Contains((v.Dir, v.View.Row.N)) && v.Plan.Commits.Any(r => GitRunner.IsSha(r)
            && shas.Any(s => s.StartsWith(r, StringComparison.OrdinalIgnoreCase) || r.StartsWith(s, StringComparison.OrdinalIgnoreCase)))).ToList();
        return ([.. items.Where(v => named.Contains((v.Dir, v.View.Row.N)))], recorded);
    }

    /// <summary>The open items naming <paramref name="branch"/>, as their branch or their unshipped record's.</summary>
    private static List<DirItem> Holding(List<DirItem> items, string branch) =>
        [.. items.Where(v => Open(v.Plan.State) && (v.Plan.Branch == branch || v.Plan.Unshipped?.Branch == branch))];

    private static bool Open(string state) => state is not ("done" or "dropped");

    /// <summary>Whether the user is being asked about <paramref name="branch"/>: its <c>unshipped|repo|branch</c> episode holds a question key.</summary>
    private bool LiveEpisode(string repo, string branch) => episodes.Entry($"unshipped|{repo}|{branch}")?.Get("key") is { IsText: true };

    private static string VerifiedKey(DirItem v) => $"unshipped-verified|{v.Dir}|{v.View.Row.N}";

    private static UnshippedWrite Placed(UnshippedWriteKind kind, DirItem v) => new(kind, v.Dir, v.View.Row.Team, v.View.Row.Stream, v.View.Row.Item);

    private static UnshipRecord Record(string branch, string tip, List<string> held, string why, string left, string decider, string? heldBy, IReadOnlyList<string>? mismatches, string? heldTip = null) =>
        new(branch, tip, [.. held.Take(50)], held.Count, why, left, decider, heldBy, mismatches is { Count: > 0 } ? [.. mismatches.Take(9)] : null, heldTip);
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
public sealed partial record UnshippedQuestion(string Key, string Header, string Text, IReadOnlyList<string> Options, string Default, string Class, string? Detail = null)
{
    /// <summary>The items the question names (<c>unshipped_items</c>, needs-you-cards §3.2 rule b); null when it names none.</summary>
    public IReadOnlyList<string>? Items { get; init; }

    /// <summary>Each option's description, parallel to <see cref="Options"/> (needs-you-cards §3.6); null when it has none.</summary>
    public IReadOnlyList<string>? Notes { get; init; }

    /// <summary>The key of a branch episode (Amendment 3 G8): <paramref name="repo"/> is the git common dir (A12.3); a tip move is a new episode (Q4).</summary>
    public static string EpisodeKey(string repo, string branch, string tip) => $"unshipped:{repo}:{branch}:{Tip7(tip)}";

    /// <summary>The key of the notice an agent's abandonment of a <c>decider: user</c> item raises (G6 (3), A14.5).</summary>
    public static string AbandonKey(string item, string tip) => $"abandon:{item}:{Tip7(tip)}";

    /// <summary>The Keep / Restore question an agent's abandonment of a <c>decider: user</c> item raises, from <c>ah work drop --abandon</c> or the pass (G6 (3), A14.5).</summary>
    public static UnshippedQuestion Abandoned(string item, string decidedBy, string why, string branch, string tip, string? title = null) => new(
        AbandonKey(item, tip),
        $"Dropped without asking you ({item})",
        $"The team gave up {(OwnTitle(title) is { } named ? $"the work on \"{named}\"" : "a piece of unmerged work")}, but that was your decision to make. Should it stay abandoned, or be brought back? (Work item: {item}; abandoned by {decidedBy}; branch: {branch})",
        ["Keep abandoned", "Restore"],
        "Keep abandoned",
        "soon",
        $"Why the team gave it up: {why}\nWhere the work is: on its own branch ({branch}, last commit {Tip7(tip)})\nCommands:\nRestore: ah work hold {item} --branch {branch} --why \"awaiting-merge: restored by the user\" --left \"<text>\" --decider user")
    {
        Notes = ["The work stays given up. Its branch stays saved in the archive.", $"The work is open again and waits on its branch ({branch}) to be merged."],
    };

    /// <summary>How the title of an item the check adds for a branch with no item starts.</summary>
    internal const string FoundTitle = "Unshipped branch ";

    /// <summary>An item's title as a question may quote it: null when it has none, or the check wrote it, since that title says nothing about the work.</summary>
    internal static string? OwnTitle(string? title) => title is { Length: > 0 } && !title.StartsWith(FoundTitle, StringComparison.Ordinal) ? title : null;

    /// <summary>What the check records as left to do when it, and no one else, wrote the record: it says nothing a question's reason does not.</summary>
    internal const string LeftAfterClose = "commits found on the branch after the item closed", LeftUnknown = "nobody recorded what is left: found by the unshipped check";

    /// <summary>Why a branch is asked about, in words: a record's <c>why</c> code, and the text after it, if any, in parentheses.</summary>
    internal static string WhyText(string why)
    {
        var cut = why.IndexOf(':', StringComparison.Ordinal);
        var said = (cut < 0 ? why : why[..cut]) switch
        {
            "awaiting-merge" => "the work is finished and waits to be merged",
            "awaiting-user" => "the work waits for your decision",
            "paused" => "the work was paused",
            "steps-after-close" => "more work was added to the branch after the work was marked finished",
            "found-by-check" => "Wrangl's regular check found this branch",
            "drop-without-abandon" => "the team stopped tracking this work without deciding what to do with the branch",
            "moved-back" => "the work was put back in the waiting list with unmerged changes",
            "unverified" => "git could not check whether the work was merged",
            _ => null,
        };
        return said is null ? why : cut < 0 ? said : $"{said} ({why[(cut + 1)..].Trim()})";
    }

    /// <summary>What a record says is left to do; null when the check wrote it only to repeat its reason or that the work is not merged.</summary>
    internal static string? LeftText(string left)
    {
        // b808: a done, drop or next written as unshipped (ShipSubstitution.Unship) says so first; only what follows, a person's note or the twin, is left to do
        if (RequestedLeft().Match(left) is { Success: true } asked)
        {
            left = left[asked.Length..];
            if (asked.Groups["sep"].Value != "; ")
            {
                return left.Length > 0 ? left : null;
            }
        }

        return left is LeftAfterClose or LeftUnknown || MergeLeft().IsMatch(left) ? null
            : left.StartsWith("twin of ", StringComparison.Ordinal) ? $"maybe nothing, as the shared branch already has a commit that looks the same ({left["twin of ".Length..]})"
            : left;
    }

    [GeneratedRegex(@"^(?:done|drop|next) requested(?<sep>: |; (?=twin of )|\z)")]
    private static partial Regex RequestedLeft();

    // the check's own text and no other: a reason a person typed may start the same way (b808)
    [GeneratedRegex(@"^the merge: [0-9]+ commit\(s\) not on (?:\S+|the integration branch)\z")]
    private static partial Regex MergeLeft();

    /// <summary>One mismatch of a record (<c>not-found|predates-item|off-branch:&lt;sha&gt;</c> or <c>none-recorded</c>) in words.</summary>
    internal static string MismatchText(string mismatch)
    {
        var cut = mismatch.IndexOf(':', StringComparison.Ordinal);
        var sha = cut < 0 ? string.Empty : $" ({Tip7(mismatch[(cut + 1)..])})";
        return (cut < 0 ? mismatch : mismatch[..cut]) switch
        {
            "not-found" => "a recorded commit is not in git" + sha,
            "predates-item" => "a recorded commit is older than the work item" + sha,
            "off-branch" => "a recorded commit is not on this branch" + sha,
            "none-recorded" => "no commits were recorded",
            _ => mismatch,
        };
    }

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
/// (full sha → work item number), the abandonment records, and the dedupe keys of the parked questions: all of them, and those answered;
/// and the branch of every stream, open or done, of the dir's teams (adr-120 D6.1).
/// </summary>
public sealed record UnshippedFacts(
    string Prefix,
    IReadOnlyList<WorkItemView> Items,
    IReadOnlyDictionary<string, long> CommitItems,
    IReadOnlyList<UnshippedAbandon> Abandoned,
    IReadOnlySet<string> AnsweredKeys,
    IReadOnlySet<string> ParkedKeys,
    IReadOnlyList<string>? StreamBranches = null);
