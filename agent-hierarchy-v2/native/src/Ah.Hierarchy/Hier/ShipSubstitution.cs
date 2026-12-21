using Ah.Core.Json;

namespace Ah.Hierarchy;

/// <summary>
/// ah2-1194: the one substitution step (spec unshipped-tracking §4.5, Amendment 2 G4 step 4), called by both plan write functions just
/// before <c>RefusePlanRow</c>. Pure: it reads the row, the item's current fold and the <c>ship_check</c> the op's issuer attached, and
/// returns the row unchanged or an <c>unship</c> row with the §4.2 record. No git, no I/O. The caller never runs it on an import.
/// </summary>
internal static class ShipSubstitution
{
    /// <summary>The row to write and, when it was substituted, the warning for stderr.</summary>
    internal static (JsonObject Row, string? Warning) Apply(JsonObject row, PlanItem? current, JsonValue? shipCheck)
    {
        var ev = ProgressFormat.PlanText(row, "event");
        if (ev is not ("done" or "drop" or "next") || (ev == "drop" && row.Get("abandon") is { IsNull: false }))
        {
            return (row, null);
        }

        // 10qo F2: a next only moves an existing item back (§5 E2); queueing a new or already queued item is never classified
        if (ev == "next" && current is null or { State: PlanStates.NotStarted or PlanStates.Next })
        {
            return (row, null);
        }

        if (shipCheck is { IsMap: true } off && off.Member("off") is { IsTruthy: true })
        {
            return (row, null);
        }

        var item = ProgressFormat.PlanText(row, "item") ?? current?.Item ?? "the item";
        var rowCommits = row.Get("commits") is { IsArray: true } rc ? rc.AsArray().Where(static c => c.IsText).Select(static c => c.AsString()).ToList() : [];
        if (shipCheck is not { IsMap: true } check || !Covers(check, current, rowCommits))
        {
            return Unship(row, current, ev, Text(shipCheck, "branch"), string.Empty, [], ProgressFormat.UnshipUnverified + ": not-classified", null,
                $"{item}: {ev} written as unshipped (unverified: not-classified): the write was not classified; the periodic check settles it");
        }

        var branch = Text(check, "branch");
        if (Text(check, "unverified") is { Length: > 0 } reason)
        {
            return Unship(row, current, ev, branch, string.Empty, [], ProgressFormat.UnshipUnverified + ": " + reason, null,
                $"{item}: {ev} written as unshipped (unverified: {reason}): git could not classify it; the periodic check settles it");
        }

        var onBranch = Commits(check, "branch_commits");
        var recorded = Commits(check, "recorded_tiers");
        var held = onBranch.Concat(recorded).Where(static c => !HierarchyModule.ShipClears(c.Tier)).Select(static c => c.Sha).Distinct(StringComparer.Ordinal).ToList();
        var mismatches = check.Member("mismatches") is { IsArray: true } m ? m.AsArray().Where(static x => x.IsText).Select(static x => x.AsString()).ToList() : [];
        if (held.Count > 0 && current?.Commits.Count is null or 0 && rowCommits.Count == 0)
        {
            mismatches.Add("none-recorded");
        }

        var golden = Text(check, "golden_ref") is { Length: > 0 } g ? g : "the integration branch";
        if (held.Count == 0)
        {
            // A10.3: a done that clears an unshipped item says how: the weakest tier its commits cleared by; a branch with nothing left off golden is ancestor
            var tiers = onBranch.Concat(recorded).Select(static c => c.Tier).ToList();
            var shipped = ev == "done" && current?.State == PlanStates.Unshipped && (tiers.Count > 0 || branch.Length > 0)
                ? "shipped: " + (tiers.Contains(ShipTier.Present) ? "content" : tiers.Contains(ShipTier.Cherry) ? "patch" : "ancestor")
                : null;
            if (mismatches.Count == 0 && shipped is null)
            {
                return (row, null);
            }

            // §4.4: recorded and surfaced, never refused
            var noted = row.Clone();
            var said = ProgressFormat.PlanText(row, "note") is { Length: > 0 } n ? [n] : new List<string>();
            said.AddRange(new[] { shipped, mismatches.Count > 0 ? $"mismatches: {string.Join(", ", mismatches)}" : null }.OfType<string>());
            // b839: what this step adds is cut to the row's own note limit; a caller's note over it stays whole, so the row check still names it
            noted["note"] = Clip(string.Join("; ", said), Math.Max(ProgressFormat.MaxNote, ProgressFormat.PlanText(row, "note")?.Length ?? 0));
            return (noted, mismatches.Count > 0 ? $"{item}: recorded commits do not match git: {string.Join(", ", mismatches)}" : null);
        }

        // A16.2: held commits but no branch: there is no tip to record, so the hold is loud and unverified, never a refused write
        if (branch.Length == 0)
        {
            // 1brb F1: the record keeps the held ids (full shas only, as the record requires), or a later done would have nothing to classify
            return Unship(row, current, ev, branch, string.Empty, [.. held.Where(ProgressFormat.IsFullSha)], ProgressFormat.UnshipUnverified + ": no-branch", mismatches,
                $"{item}: {ev} written as unshipped (unverified: no-branch): {held.Count} commit(s) not on {golden} and no branch holds them; the periodic check settles it");
        }

        var recordedShas = recorded.Select(static c => c.Sha).ToHashSet(StringComparer.Ordinal);
        var lastRecorded = onBranch.FindLastIndex(c => recordedShas.Contains(c.Sha));
        var why = ev switch
        {
            "drop" => "drop-without-abandon",
            "next" => "moved-back",
            _ => lastRecorded >= 0 && onBranch.Skip(lastRecorded + 1).Any(static c => !HierarchyModule.ShipClears(c.Tier)) ? "steps-after-close" : "awaiting-merge",
        };
        var twins = onBranch.Concat(recorded).Where(static c => c.Tier == ShipTier.Twin && c.Twin is not null).Select(static c => c.Twin!.Length > 7 ? c.Twin[..7] : c.Twin).Distinct(StringComparer.Ordinal).ToList();
        var warning = $"{item}: {ev} written as unshipped ({why}): {held.Count} commit(s){(branch.Length > 0 ? " on " + branch : string.Empty)} not on {golden}; done when it reaches {golden}"
            + (twins.Count > 0 ? $"; twin of {string.Join(", ", twins)} on {golden}" : string.Empty)
            + (ev == "drop" ? "; to give the work up, ah work drop <id> --note <text> --abandon <why> --decided-by user|team" : string.Empty)
            + (mismatches.Count > 0 ? $"; mismatches: {string.Join(", ", mismatches)}" : string.Empty);
        // A6.4: a twin is named in the record, so the question raised to the user can name it
        return Unship(row, current, ev, branch, Text(check, "tip"), held, why, mismatches, warning, twins.Count > 0 ? $"; twin of {string.Join(", ", twins)} on {golden}" : null);
    }

    /// <summary>Whether the check classified the fold's recorded branch and every commit the fold and the row record (a concurrent write may have changed them).</summary>
    private static bool Covers(JsonValue check, PlanItem? current, IReadOnlyList<string> rowCommits)
    {
        var input = check.Member("branch_input") is { IsText: true } b ? b.AsString() : null;
        if (input != current?.JudgedBranch)
        {
            return false;
        }

        var classified = check.Member("recorded") is { IsArray: true } r ? r.AsArray().Where(static x => x.IsText).Select(static x => x.AsString()).ToHashSet(StringComparer.Ordinal) : [];
        return (current?.Commits ?? []).Concat(current?.Unshipped?.Unshipped ?? []).Concat(rowCommits).All(classified.Contains);
    }

    private static (JsonObject Row, string? Warning) Unship(JsonObject row, PlanItem? current, string ev, string branch, string tip, List<string> held, string why, IReadOnlyList<string>? mismatches, string warning, string? leftMore = null)
    {
        var note = ProgressFormat.PlanText(row, "note");
        // ah2-1331: a user's hold keeps the why and left the user gave it; AM1.1: not on an unverified path (no tip), whose why must say unverified
        var userHold = tip.Length > 0 && current?.Unshipped is { Decider: "user" } hold ? hold : null;
        var record = new UnshipRecord(
            branch,
            tip,
            [.. held.Take(ProgressFormat.MaxUnshipped)],
            held.Count,
            userHold?.Why ?? Clip(why, ProgressFormat.MaxWhyText),
            userHold?.Left ?? Clip($"{ev} requested{(note is { Length: > 0 } ? ": " + note : string.Empty)}{leftMore}", ProgressFormat.MaxLeft),
            current?.Unshipped?.Decider == "user" ? "user" : "team",
            current?.Unshipped?.HeldBy,
            mismatches is { Count: > 0 } ? [.. mismatches.Take(ProgressFormat.MaxMismatches)] : null,
            // spec hold-stops-unshipped §3.2: the user's held tip carries over; the current tip never becomes it
            current?.Unshipped?.Decider == "user" ? current.Unshipped.HeldTip : null);
        var unship = row.Clone();
        unship["event"] = "unship";
        unship["unshipped"] = ProgressFormat.UnshipJson(record);
        _ = unship.Remove("abandon");
        if (held.Count > ProgressFormat.MaxUnshipped)
        {
            warning += $"; {held.Count - ProgressFormat.MaxUnshipped} more commit(s) held but not listed (the record lists {ProgressFormat.MaxUnshipped})";
        }
        if (row.Get("cause") is null or { IsNull: true })
        {
            unship["cause"] = new JsonObject { ["event"] = "ship-check", ["ref"] = ev, ["at"] = ProgressFormat.PlanText(row, "ts") ?? "unknown" };
        }

        return (unship, warning);
    }

    private static List<ShipCommit> Commits(JsonValue check, string key) =>
        check.Member(key) is { IsArray: true } list
            ? [.. list.AsArray().Where(static c => c.IsMap).Select(static c => new ShipCommit(Text(c, "sha"), string.Empty, Enum.TryParse<ShipTier>(Text(c, "tier"), true, out var t) ? t : ShipTier.Unknown, c.Member("twin") is { IsText: true } tw ? tw.AsString() : null))]
            : [];

    private static string Text(JsonValue? value, string key) => value is { IsMap: true } v && v.Member(key) is { IsText: true } t ? t.AsString() : string.Empty;

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>
    /// The warnings of one write as its result carries them: a write's result is at most 256 bytes, so several substitutions' warnings are
    /// clipped to fit (each row's record keeps the whole of what it says).
    /// </summary>
    internal static string ResultWarning(IReadOnlyList<string> warnings)
    {
        var text = string.Join("\n", warnings);
        return System.Text.Encoding.UTF8.GetByteCount(text) <= MaxResultWarning ? text : ClipBytes(text, MaxResultWarning - 3) + "...";

        static string ClipBytes(string s, int bytes)
        {
            var n = Math.Min(s.Length, bytes);
            while (System.Text.Encoding.UTF8.GetByteCount(s.AsSpan(0, n)) > bytes)
            {
                n--;
            }

            return s[..n];
        }
    }

    // the rest of a write's result (item, counts, substituted) fits in what remains of its 256 bytes
    private const int MaxResultWarning = 160;
}
