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
        string golden;
        try
        {
            (list, golden) = Gather(c, team, streams, skip);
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

        var scope = stream is null ? team : $"{team}/{stream}";
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            string.Join('\n', list.Select(static b => $"{b.Name}@{Tip7(b.Tip)}").Order(StringComparer.Ordinal)))))[..12];
        var repo = c.Services.Config.CheckoutRoot(c.Cwd) ?? c.Dir;
        var lines = list.Take(10).Select(static b => b.Unverified
            ? $"{b.Name} {Tip7(b.Tip)}: not classified, items {(b.Items.Count > 0 ? string.Join(", ", b.Items) : "none")}"
            : $"{b.Name} {Tip7(b.Tip)}: {b.Count} commit(s), items {(b.Items.Count > 0 ? string.Join(", ", b.Items) : "none")}").ToList();
        if (list.Count > 10)
        {
            lines.Add($"… and {list.Count - 10} more");
        }

        // lane-run4 K2 (S5): the commands that apply an answer, as the watch writes them; text only, nothing applies them
        var first = list[0];
        var item = first.Items.Count > 0 ? first.Items[0] : "<id>";
        lines.Add($"keep it held: ah work hold {item} --branch {first.Name} --why \"awaiting-user: <reason>\" --left \"<text>\" --decider user");
        lines.Add($"abandon it: ah work drop {item} --note \"<text>\" --abandon \"<why>\" --decided-by user --answer <this question's id>");
        var notice = new UnshippedNotice(
            $"unshipped-close:{repo}:{scope}:{digest}",
            $"Unshipped work at close: {scope}",
            $"{scope} is closing with {list.Count} branch(es) not on {golden}: {string.Join(", ", list.Select(static b => b.Unverified ? $"{b.Name} (not classified)" : $"{b.Name} ({b.Count} commits)"))}. Keep, merge, or abandon?",
            ["Keep the branches", "Merge them", "Abandon them (archive)"],
            "Keep the branches",
            "eventually",
            string.Join("\n", lines));
        var (id, _, error) = UnshippedPark.Park(c.Services.Files, c.Services.Hierarchy, c.Services.Clock, c.Dir, null, notice);
        if (id is null)
        {
            c.Stderr.WriteLine($"{verb}: warning: the question about {list.Count} unshipped branch(es) was not parked: {error}");
            return null;
        }

        c.Stderr.WriteLine($"{verb}: asked the user about {list.Count} unshipped branch(es) as {id}; closing anyway");
        return id;
    }

    /// <summary>The scope's tracked branches with work not on golden, and golden's name; empty when the tree is no checkout or golden does not resolve.</summary>
    private static (List<Branch> List, string Golden) Gather(RosterContext c, string team, IReadOnlyList<(string Name, JsonValue Record)> streams, string? skip)
    {
        if (c.Services.Launch is null || c.Services.Config.CheckoutRoot(c.Cwd) is not { Length: > 0 } root)
        {
            return ([], string.Empty);
        }

        var runner = c.Services.Launch.Processes;
        var golden = HierarchyModule.ReleaseRef(runner, root);
        // golden may be a remote-tracking ref (origin/main), so it is resolved as a ref, not as a local head
        if (golden.State != GoldenRefState.Valid
            || HierarchyModule.GitRefOf(runner, root, golden.Ref!) is not { } goldenSha)
        {
            return ([], golden.Ref ?? string.Empty);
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

        var fallback = HierarchyModule.ShipDefaultRef(runner, root, goldenSha);
        var list = new List<Branch>();
        foreach (var (branch, items) in named)
        {
            if (HierarchyModule.GitHeadOf(runner, root, branch) is not { } tip)
            {
                continue;
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var first = HierarchyModule.ClassifyBranch(runner, root, golden.Ref!, tip, BranchBudget);
            var (b, _) = HierarchyModule.CoverOnDefault(runner, root, first, () => fallback?.Ref, BranchBudget - clock.Elapsed is var left && left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1));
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

        return (list, golden.Ref!);
    }

    private static string Tip7(string tip) => tip.Length > 7 ? tip[..7] : tip;
}
