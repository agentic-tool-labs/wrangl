using System.Globalization;
using System.Text.RegularExpressions;
using Ah.Abstractions;
using Ah.Core.Json;

namespace Ah.Hierarchy;

/// <summary>An ADR as a card's rule reads it: its status, who decided it, when it last changed, and the ADR that superseded it, if one did.</summary>
public sealed record CardAdr(string Status, string? DecidedBy, long UpdatedMs, long? SupersededBy);

/// <summary>
/// What the card rules (needs-you-cards §3.2) may read. <see cref="Repo"/> is the git common dir being checked, <see cref="Root"/> its work tree,
/// <see cref="Git"/> the runner (null: no git rule can tell). <see cref="ItemState"/> maps a work id to its state, null when it is not found or cannot be
/// read; <see cref="Adr"/> reads an ADR, null when it cannot; <see cref="GateItem"/> names the item (id and state) whose gate ask a question is, else null.
/// </summary>
public sealed record CardFacts(
    string? Repo,
    string? Root,
    IProcessRunner? Git,
    Func<string, string?> ItemState,
    Func<long, CardAdr?> Adr,
    Func<ParkedQuestion, (string Item, string State)?> GateItem)
{
    /// <summary>What one git classification may take.</summary>
    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The record of stream (second argument) in team (first)'s team file; null when there is none or it cannot be read (#128 Amendment 1).</summary>
    public Func<string, string, JsonValue?> Stream { get; init; } = static (_, _) => null;
}

/// <summary>
/// One card's outcome: <see cref="Settled"/> with the reason it may close, or open with why (<see cref="Unknown"/> when the rule could not tell).
/// </summary>
public sealed record CardSettlement(bool Settled, bool Unknown, string Reason);

/// <summary>One open card a sweep checked: its outcome, and whether this sweep closed it.</summary>
public sealed record CardSweepRow(ParkedQuestion Question, CardSettlement Outcome, bool Closed);

public static partial class HierarchyModule
{
    /// <summary>The <c>source</c> stamp of every question the unshipped feature parks.</summary>
    public const string UnshippedSource = CardSettle.UnshippedSource;

    /// <summary>needs-you-cards §3.2: whether open card <paramref name="q"/>'s subject is settled; null when no rule covers it.</summary>
    public static CardSettlement? CardSettled(ParkedQuestion q, CardFacts facts) => CardSettle.Of(q, facts);

    /// <summary>needs-you-cards §3.3/§3.4: the rules over every open card of a store; with <paramref name="by"/> the settled ones are closed.</summary>
    public static IReadOnlyList<CardSweepRow> CardSweep(IFileReader files, HierarchyServices hierarchy, string dir, CardFacts facts, string? by, string at, Func<ParkedQuestion, bool>? only = null) =>
        CardSettle.Sweep(files, hierarchy, dir, facts, by, at, only);

    /// <summary>The branches a close-time question's text names (legacy lines with no <c>unshipped_branches</c>).</summary>
    public static IEnumerable<string> CloseBranchesInText(string text) => CardSettle.BranchesInText(text);
}

/// <summary>
/// needs-you-cards §3.2: the one rule set that decides whether an open parked question's subject is settled. Matched by the question's own
/// fields (source, <c>unshipped_key</c>, <c>adr</c>, a gate attachment), never its text, except the close-time card's legacy branch list.
/// The watch pass, <c>ah adr</c>, <c>ah work done|drop</c> and <c>ah msg decision sweep</c> all call it.
/// </summary>
internal static class CardSettle
{
    internal const string UnshippedSource = "ah:unshipped";

    private static CardSettlement Done(string reason) => new(true, false, reason);

    private static CardSettlement Open(string why) => new(false, false, why);

    private static CardSettlement CannotTell(string why) => new(false, true, "could not tell: " + why);

    /// <summary>
    /// Runs the rules on every open card of <paramref name="dir"/>'s store that <paramref name="only"/> admits (all when null). With
    /// <paramref name="by"/> each settled card is closed (<see cref="ParkedQuestions.Close"/>); without, nothing is written. A card no rule covers is
    /// left out. Empty when the store cannot be read.
    /// </summary>
    internal static IReadOnlyList<CardSweepRow> Sweep(IFileReader files, HierarchyServices hierarchy, string dir, CardFacts f, string? by, string at, Func<ParkedQuestion, bool>? only = null)
    {
        if (!files.ReadAskLog(ParkedQuestions.PathIn(dir)).TryLines(out var lines))
        {
            return [];
        }

        var rows = new List<CardSweepRow>();
        foreach (var q in ParkedQuestions.Fold(string.Join('\n', lines)).Where(q => q.Open && (only is null || only(q))))
        {
            if (Of(q, f) is not { } outcome)
            {
                continue;
            }

            var closed = outcome.Settled && by is not null && ParkedQuestions.Close(files, hierarchy, dir, q.Id, at, by, outcome.Reason);
            rows.Add(new CardSweepRow(q, outcome, closed));
        }

        return rows;
    }

    /// <summary>The outcome for <paramref name="q"/>; null when no rule covers it (it is never closed), or it is not open.</summary>
    internal static CardSettlement? Of(ParkedQuestion q, CardFacts f)
    {
        if (!q.Open || ParkedQuestions.IsTerminalOnly(q))
        {
            return null;
        }

        if (q.Source == ParkedQuestions.AdrAskSource && q.Adrs.Count > 0)
        {
            // b646: settled only when every listed ADR is; one still proposed keeps the card open, else one that cannot be read cannot be told
            var each = q.Adrs.Select(n => AdrCard(n, f)).ToList();
            return each.Find(static a => !a.Settled && !a.Unknown) ?? each.Find(static a => a.Unknown) ?? Done(string.Join("; ", each.Select(static a => a.Reason)));
        }

        if (q.Source == UnshippedSource && q.UnshippedKey is { } key)
        {
            return UnshippedCard(q, key, f);
        }

        return f.GateItem(q) is { } gate
            ? gate.State is "done" or "dropped" ? Done($"{gate.Item} is {gate.State}") : Open($"{gate.Item} is {gate.State}")
            : null;
    }

    private static CardSettlement AdrCard(long n, CardFacts f)
    {
        var id = "adr-" + n.ToString(CultureInfo.InvariantCulture);
        if (f.Adr(n) is not { } adr)
        {
            return CannotTell($"{id} cannot be read");
        }

        var date = DateTimeOffset.FromUnixTimeMilliseconds(adr.UpdatedMs).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return adr.Status switch
        {
            "proposed" => Open($"{id} is still proposed"),
            "superseded" => Done(adr.SupersededBy is { } by ? $"{id} was superseded by adr-{by.ToString(CultureInfo.InvariantCulture)} on {date}" : $"{id} was superseded on {date}"),
            "deprecated" => Done($"{id} was deprecated on {date}"),
            "accepted" or "rejected" => Done($"{id} was {adr.Status} by {adr.DecidedBy ?? "-"} on {date}"),
            _ => CannotTell($"{id} has status {adr.Status}"),
        };
    }

    private static CardSettlement? UnshippedCard(ParkedQuestion q, string key, CardFacts f)
    {
        if (key.StartsWith("abandon:", StringComparison.Ordinal))
        {
            var item = key["abandon:".Length..] is var rest && rest.LastIndexOf(':') is > 0 and var at ? rest[..at] : null;
            return item is null ? null
                : f.ItemState(item) switch
                {
                    null => CannotTell($"{item} not found"),
                    "done" => Done($"{item} is done"),
                    "dropped" => Open($"{item} is still dropped"),
                    _ => Done($"{item} was reopened"),
                };
        }

        if (key.StartsWith("unshipped-close:", StringComparison.Ordinal))
        {
            // UnshippedCloseAsk keys these by the main checkout root, not the common dir
            return f.Root is null || !key.StartsWith($"unshipped-close:{f.Root}:", StringComparison.Ordinal) ? CannotTell("other repository") : CloseCard(q, f);
        }

        if (!key.StartsWith("unshipped:", StringComparison.Ordinal))
        {
            return null;
        }

        // rule (b) needs no git, so it runs before the repository guard: a git-less caller (ah work done|drop) still closes on it
        var lastCut = key.LastIndexOf(':');
        var branchShaped = key[(lastCut + 1)..] is { Length: >= 4 and <= 7 } last && last.All(char.IsAsciiHexDigit)
            && !key.Contains(":unverified:", StringComparison.Ordinal) && !key.Contains(":integration-ref:", StringComparison.Ordinal);
        if (branchShaped && ItemsDone(q, f) is { } byItems)
        {
            return byItems;
        }

        if (f.Repo is null || !key.StartsWith($"unshipped:{f.Repo}:", StringComparison.Ordinal))
        {
            return CannotTell("other repository");
        }

        var remainder = key[$"unshipped:{f.Repo}:".Length..];
        if (remainder == "golden-unresolved")
        {
            return GoldenCard(f);
        }

        // the unverified and integration-ref questions share the prefix; no rule closes them
        var cut = remainder.LastIndexOf(':');
        if (remainder.StartsWith("unverified:", StringComparison.Ordinal) || remainder.StartsWith("integration-ref:", StringComparison.Ordinal)
            || cut <= 0 || remainder[(cut + 1)..] is not { Length: >= 4 and <= 7 } tip || !tip.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        return BranchCard(q, remainder[..cut], tip, f);
    }

    /// <summary>Rule (b): settled when every item the watch card names (else its header, when that is an item) is done or dropped; null otherwise.</summary>
    private static CardSettlement? ItemsDone(ParkedQuestion q, CardFacts f)
    {
        var items = q.UnshippedItems ?? (q.Header != "unshipped" && f.ItemState(q.Header) is not null ? [q.Header] : []);
        if (items.Count > 0 && items.Select(f.ItemState).ToList() is var states && states.All(static s => s is "done" or "dropped"))
        {
            var word = states.Distinct().Count() == 1 ? states[0] : "done/dropped";
            return Done($"{string.Join(", ", items)} {word}");
        }

        return null;
    }

    /// <summary>A watch card whose items are not all finished (rule b ran first): (a) the tip asked about is on golden.</summary>
    private static CardSettlement BranchCard(ParkedQuestion q, string branch, string tip, CardFacts f)
    {
        if (Golden(f) is not { } golden)
        {
            return CannotTell(f.Git is null ? "no git here" : "the integration branch does not resolve");
        }

        var b = HierarchyModule.ClassifyBranch(f.Git!, f.Root!, golden, tip, f.Budget);
        if (b.Failure is { } failure)
        {
            return CannotTell($"{branch} at {tip}: {failure}");
        }

        var left = b.Commits.Count(static c => !HierarchyModule.ShipClears(c.Tier));
        return left > 0
            ? Open($"{branch} at {tip}: {left} commit(s) not on {HierarchyModule.ShortRef(golden)}")
            : Done($"{branch} at {tip} is on {HierarchyModule.ShortRef(golden)} (shipped: {Shipped(b)})");
    }

    private static CardSettlement CloseCard(ParkedQuestion q, CardFacts f)
    {
        var branches = q.UnshippedBranches ?? [.. BranchesInText(q.Text)];
        if (branches.Count == 0)
        {
            return CannotTell("no branch list");
        }

        // #128: judged against the ref the card was asked against: its recorded target, else the ref its text names, else golden
        // Amendments 1, 3: a recorded target is frozen; a pre-2.0.119 card whose text names golden (by branch part) takes the base stream-done would choose
        var asked = q.UnshippedTarget ?? RefInText(q.Text);
        if (q.UnshippedTarget is null && asked is not null && f.Git is { } git && f.Root is { } root
            && HierarchyModule.ReleaseRef(git, root) is { State: GoldenRefState.Valid, Ref: { } releaseRef }
            && HierarchyModule.ReleaseBranchPart(git, root, asked) == HierarchyModule.ReleaseBranchPart(git, root, releaseRef)
            && HierarchyModule.LaneJudgeRef(git, root, releaseRef, LaneBase(q, f)) is { } lane)
        {
            asked = lane;
        }

        string target;
        if (asked is not null)
        {
            if (f.Git is null || f.Root is null)
            {
                return CannotTell("no git here");
            }

            if (HierarchyModule.GitRefOf(f.Git, f.Root, asked) is null)
            {
                return CannotTell($"{HierarchyModule.ShortRef(asked)} does not resolve");
            }

            target = asked;
        }
        else if (Golden(f) is { } golden)
        {
            target = golden;
        }
        else
        {
            return CannotTell(f.Git is null ? "no git here" : "the integration branch does not resolve");
        }

        var shown = HierarchyModule.ShortRef(target);
        foreach (var branch in branches)
        {
            var b = HierarchyModule.ClassifyBranch(f.Git!, f.Root!, target, branch, f.Budget);
            if (b.Failure is { } failure)
            {
                return CannotTell($"{branch} vs {shown}: {failure}");
            }

            if (b.Commits.Any(static c => !HierarchyModule.ShipClears(c.Tier)))
            {
                return Open($"{branch} has commits not on {shown}");
            }
        }

        return Done($"all {branches.Count.ToString(CultureInfo.InvariantCulture)} branches are on {shown}");
    }

    /// <summary>
    /// The stream a pre-2.0.119 close card names: its key's (2.0.116–117, <c>unshipped-close:&lt;root&gt;:&lt;team&gt;/&lt;stream&gt;:&lt;digest&gt;</c>), else
    /// its text's "&lt;team&gt;/&lt;stream&gt; is closing with …" scope (2.0.118, Amendment 2). Its <c>--merged-into</c> target (stamped as verdict
    /// <c>merged-into:&lt;branch&gt;</c>), else its base; null when neither names a stream or the record has neither.
    /// </summary>
    private static string? LaneBase(ParkedQuestion q, CardFacts f)
    {
        var scope = q.UnshippedKey is { } key && f.Root is { } root && key.StartsWith($"unshipped-close:{root}:", StringComparison.Ordinal)
            && key[$"unshipped-close:{root}:".Length..] is var rest && rest.LastIndexOf(':') is > 0 and var cut ? rest[..cut] : null;
        if (scope?.Contains('/') != true)
        {
            scope = Regex.Match(q.Text, @"^(?<scope>\S+) is closing with ") is { Success: true } m ? m.Groups["scope"].Value : null;
        }

        if (scope?.IndexOf('/') is not (> 0 and var slash) || f.Stream(scope[..slash], scope[(slash + 1)..]) is not { IsMap: true } record)
        {
            return null;
        }

        return record.Member("verdict") is { IsText: true } v && v.AsString().StartsWith("merged-into:", StringComparison.Ordinal) && v.AsString()["merged-into:".Length..] is { Length: > 0 } merged
            ? merged
            : record.Member("base") is { IsText: true } b && b.AsString() is { Length: > 0 } bs ? bs : null;
    }

    private static CardSettlement GoldenCard(CardFacts f) =>
        f.Git is null || f.Root is null ? CannotTell("no git here")
        : Golden(f) is { } golden ? Done($"integration branch resolves again: {HierarchyModule.ShortRef(golden)}")
        : Open("the integration branch still does not resolve");

    /// <summary>Golden's ref when it is valid and resolves to a commit; null otherwise or with no git.</summary>
    private static string? Golden(CardFacts f) =>
        f.Git is { } git && f.Root is { } root && HierarchyModule.ReleaseRef(git, root) is { State: GoldenRefState.Valid, Ref: { } r } && HierarchyModule.GitRefOf(git, root, r) is not null ? r : null;

    private static string Shipped(ShipBranch b) =>
        b.Commits.Count == 0 ? "ancestor"
        : string.Join("+", b.Commits.Select(static c => c.Tier switch { ShipTier.Cherry => "patch", ShipTier.Present => "content", _ => "ancestor" }).Distinct());

    /// <summary>
    /// The branches a close-time question's text names, for a line written before <c>unshipped_branches</c>: "… not on &lt;ref&gt;: a (3 commits),
    /// b (not classified). Keep, merge, or abandon?" or the plain form's "… is not on &lt;ref&gt;: a (3 commits). Keep them, merge them, or abandon
    /// them?"; a "+N more" entry is skipped. Empty when the text is of neither form.
    /// </summary>
    internal static IEnumerable<string> BranchesInText(string text)
    {
        var match = CloseText(text);
        return match.Success
            ? match.Groups["list"].Value.Split(", ").Select(static e => e.Split(' ')[0]).Where(static b => b.Length > 0 && !b.StartsWith('+'))
            : [];
    }

    /// <summary>The ref a close-time question's text says its branches are not on (#128, a line written before <c>unshipped_target</c>); null when the text is of neither form.</summary>
    internal static string? RefInText(string text) => CloseText(text) is { Success: true } match ? match.Groups["ref"].Value : null;

    private static Match CloseText(string text) =>
        Regex.Match(text, @" not on (?<ref>[^:\s]+): (?<list>.+)\. Keep(, merge, or abandon| them, merge them, or abandon them)\?$");
}
