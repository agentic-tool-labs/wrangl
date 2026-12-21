using Ah.Core.Json;
using Ah.Hierarchy;

namespace Ah.Commands;

/// <summary>
/// adr-120 (D7): the close-time ask of <c>disband</c> and <c>stream-done</c>, one implementation. It lists the closing scope's tracked branches
/// (its streams' branches and the branches of the items placed on them) that exist and have work not on golden, classified as the watch
/// classifies them, and on a closing run parks one question for the user. It never refuses, waits or changes an exit code.
/// </summary>
internal static class UnshippedCloseAsk
{
    /// <summary>What one branch's classification may take, as the watch's <c>UnshippedCheck.BranchBudget</c>.</summary>
    private static readonly TimeSpan BranchBudget = TimeSpan.FromSeconds(30);

    /// <summary>A branch with work not on golden: its tip, the count of such commits, the items naming it, and whether git could not classify it.</summary>
    internal sealed record Branch(string Name, string Tip, int Count, IReadOnlyList<string> Items, bool Unverified);

    /// <summary>
    /// The step: <paramref name="streams"/> are the closing scope's streams of team <paramref name="team"/>; <paramref name="skip"/> is a branch the
    /// caller already decided (stream-done's <c>--covered</c>, <c>--merged-into</c>, <c>--abandon</c>). Read-only (<paramref name="plan"/>): sets
    /// <c>tracked_unshipped</c> on <paramref name="output"/>. Else, when the list is not empty and <c>ask_at_dismiss</c> is on, parks the question,
    /// returns its id and says so on stderr; a park failure is one stderr warning. Null when nothing was parked.
    /// </summary>
    internal static string? Run(RosterContext c, string verb, string team, string? stream, IReadOnlyList<(string Name, JsonValue Record)> streams, string? skip, bool plan, JsonObject? output)
    {
        List<Branch> list;
        string target;
        string golden;
        try
        {
            var laneBase = stream is null ? null : c.Opts.Text("merged-into") ?? MemberPlanning.Text(streams[0].Record.Member("base"));
            (list, target, golden) = Gather(c, team, streams, skip, laneBase);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            c.Stderr.WriteLine($"{verb}: the unshipped branches were not read: {e.Message}");
            if (plan && output is not null)
            {
                output["tracked_unshipped"] = new JsonArray();
            }

            return null;
        }

        if (plan)
        {
            if (output is not null)
            {
                var rows = new JsonArray();
                foreach (var b in list)
                {
                    var items = new JsonArray();
                    items.AddRange(b.Items.Select(static i => (JsonValue)i));
                    rows.Add(new JsonObject { ["branch"] = b.Name, ["tip"] = b.Tip, ["count"] = b.Count, ["items"] = items, ["unverified"] = b.Unverified });
                }

                output["tracked_unshipped"] = rows;
            }

            return null;
        }

        if (list.Count == 0 || !HierarchyModule.UnshippedSettingsOf(c.Services.Files, c.Dir, c.Services.Environment.HomeDirectory).AskAtDismiss)
        {
            return null;
        }

        var repo = c.Services.Config.CheckoutRoot(c.Cwd) ?? c.Dir;
        // ah2-1531: a branch this team's open close-time question already lists is not asked about again
        var prefix = $"unshipped-close:{repo}:{team}:";
        var asked = UnshippedPark.OpenBranches(c.Services.Files, c.Services.Hierarchy, c.Dir, prefix);
        if (list.All(b => asked.ContainsKey(b.Name)))
        {
            var ids = list.Select(b => asked[b.Name]).Distinct(StringComparer.Ordinal).ToList();
            c.Stderr.WriteLine($"{verb}: already asked as {string.Join(", ", ids)}; closing anyway");
            return ids[0];
        }

        var covered = list.Where(b => asked.ContainsKey(b.Name)).ToList();
        var also = covered.Count == 0 ? string.Empty : $"; {covered.Count} already asked as {string.Join(", ", covered.Select(b => asked[b.Name]).Distinct(StringComparer.Ordinal))}";
        list = [.. list.Where(b => !asked.ContainsKey(b.Name))];
        var names = list.Select(static b => b.Name).Order(StringComparer.Ordinal).ToList();
        // Amendment 2: name and tip, so a branch with new commits after an answer gets a new key and is asked again
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            string.Join('\n', list.Select(static b => $"{b.Name}@{b.Tip}").Order(StringComparer.Ordinal)))))[..12];
        // Amendment 1: every line above "Commands:" is for the user
        static string Unmerged(Branch b) => b.Unverified ? "could not be checked" : b.Count == 1 ? "1 commit" : $"{b.Count} commits";
        var lines = list.Take(50).Select(static b => $"{b.Name}: {(b.Unverified ? "git could not check this branch" : Unmerged(b) + " not merged yet")} (last commit {Tip7(b.Tip)}{(b.Items.Count > 0 ? "; work items: " + string.Join(", ", b.Items) : string.Empty)})").ToList();
        if (list.Count > 50)
        {
            lines.Add($"… and {list.Count - 50} more branches");
        }

        // lane-run4 K2 (S5): the commands that apply an answer, as the watch writes them; text only, nothing applies them
        var first = list[0];
        var item = first.Items.Count > 0 ? first.Items[0] : "<id>";
        lines.Add("Commands:");
        lines.Add($"Keep the branches: ah work hold {item} --branch {first.Name} --why \"awaiting-user: <reason>\" --left \"<text>\" --decider user");
        lines.Add($"Abandon them: ah work drop {item} --note \"<text>\" --abandon \"<why>\" --decided-by user --answer <this question's id>");
        if (list.Count > 50)
        {
            lines.Add("See every branch: ah work unshipped");
        }

        var listed = string.Join("; ", list.Take(10).Select(static b => $"{b.Name}, {Unmerged(b)}"));
        var notice = new UnshippedNotice(
            prefix + digest,
            $"Work left unmerged by team {team}",
            // plain-questions: the card rules read the branches and the target from their fields (Branches, Target), never from this text
            $"{(stream is null ? $"Team {team} has closed" : $"Team {team} has closed its work stream \"{stream}\"")}, but it left work on {(list.Count == 1 ? "1 branch" : $"{list.Count} branches")} that is not merged into the shared branch ({golden}) yet. "
                + $"Should the team keep the branches for later, merge them, or abandon them? (Branches: {listed}{(list.Count > 10 ? $"; +{list.Count - 10} more" : string.Empty)})",
            ["Keep the branches", "Merge them", "Abandon them (archive)"],
            "Keep the branches",
            "eventually",
            string.Join("\n", lines),
            names,
            Notes: ["Nothing is merged or deleted. The branches stay as they are for later.", $"The team merges the work on each branch into the shared branch ({golden}).", "The team gives up this work. Each branch is saved in an archive first, and its work items are closed as abandoned."],
            Target: target);
        var (id, isNew, error) = UnshippedPark.Park(c.Services.Files, c.Services.Hierarchy, c.Services.Clock, c.Dir, null, notice);
        if (id is null)
        {
            c.Stderr.WriteLine($"{verb}: warning: the question about {list.Count} unshipped branch(es) was not parked: {error}");
            return null;
        }

        c.Stderr.WriteLine(isNew
            ? $"{verb}: asked the user about {list.Count} unshipped branch(es) as {id}{also}; closing anyway"
            : $"{verb}: already asked as {id}; closing anyway");
        return id;
    }

    /// <summary>
    /// The scope's tracked branches with work not on the ref they are judged against, that ref, and its name in text: golden, or <paramref name="laneBase"/>
    /// (stream-done's stream base); empty when the tree is no checkout or golden does not resolve.
    /// </summary>
    private static (List<Branch> List, string Target, string Golden) Gather(RosterContext c, string team, IReadOnlyList<(string Name, JsonValue Record)> streams, string? skip, string? laneBase)
    {
        if (c.Services.Launch is null || c.Services.Config.CheckoutRoot(c.Cwd) is not { Length: > 0 } root)
        {
            return ([], string.Empty, string.Empty);
        }

        var runner = c.Services.Launch.Processes;
        var golden = HierarchyModule.ReleaseRef(runner, root);
        // golden may be a remote-tracking ref (origin/main), so it is resolved as a ref, not as a local head
        if (golden.State != GoldenRefState.Valid
            || HierarchyModule.GitRefOf(runner, root, golden.Ref!) is not { } goldenSha)
        {
            return ([], string.Empty, string.Empty);
        }

        // ah2-1545 (close-q-2 Amendment 1): stream-done judges against the stream's base (its --merged-into target first) and names it; a base that
        // is golden's branch, a bare commit id or does not resolve keeps golden, as does disband
        var (target, shown) = (golden.Ref!, golden.Name!);
        Func<string?> fallbackRef = () => null;
        if (HierarchyModule.LaneJudgeRef(runner, root, golden.Ref!, laneBase) is { } lb)
        {
            target = shown = lb;
        }
        else
        {
            var fallback = HierarchyModule.ShipDefaultRef(runner, root, goldenSha);
            fallbackRef = () => fallback?.Ref;
        }

        // branch → the items naming it, in first-seen order
        var named = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Name(string? branch, string? item)
        {
            if (branch is not { Length: > 0 } || branch == skip || branch.StartsWith("detached:", StringComparison.Ordinal))
            {
                return;
            }

            if (!named.TryGetValue(branch, out var items))
            {
                named[branch] = items = [];
            }

            if (item is not null && !items.Contains(item))
            {
                items.Add(item);
            }
        }

        foreach (var (name, record) in streams)
        {
            Name(MemberPlanning.Text(record.Member("branch")), null);
            foreach (var p in c.Services.Hierarchy.Progress.ReadPlan(c.ProgressPool, c.ProgressTeam, name)?.Items ?? [])
            {
                var id = $"{team}/{name}/{p.Item}";
                Name(p.Branch, id);
                Name(p.Unshipped?.Branch, id);
            }
        }

        var list = new List<Branch>();
        foreach (var (branch, items) in named)
        {
            if (HierarchyModule.GitHeadOf(runner, root, branch) is not { } tip)
            {
                continue;
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var first = HierarchyModule.ClassifyBranch(runner, root, target, tip, BranchBudget);
            var (b, _) = HierarchyModule.CoverOnDefault(runner, root, first, fallbackRef, BranchBudget - clock.Elapsed is var left && left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1));
            if (b.Failure is not null)
            {
                list.Add(new Branch(branch, tip, 0, items, true));
                continue;
            }

            var unshipped = b.Commits.Count(static x => !HierarchyModule.ShipCovered(x.Tier));
            if (unshipped > 0)
            {
                list.Add(new Branch(branch, tip, unshipped, items, false));
            }
        }

        return (list, target, shown);
    }

    private static string Tip7(string tip) => tip.Length > 7 ? tip[..7] : tip;
}
