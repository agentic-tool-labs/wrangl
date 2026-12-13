using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Hierarchy;

namespace Ah.Cli.Verbs;

/// <summary>
/// needs-you-cards §3.3: what the card rules read, over the service graph, for every caller that closes settled cards: the watch's host,
/// <c>ah adr</c>, <c>ah work done|drop</c> and <c>ah msg decision sweep</c>. The rules themselves are <see cref="HierarchyModule.CardSettled"/>.
/// </summary>
internal static class NeedsYouCards
{
    /// <summary>
    /// The facts of work dir <paramref name="dir"/> (its items, ADRs and gate asks), with git rules run in <paramref name="root"/> for common dir
    /// <paramref name="repo"/> by <paramref name="git"/> (null: no git rule can tell). A read that fails reads as "cannot tell".
    /// </summary>
    internal static CardFacts Facts(ServiceGraph g, string dir, string? repo, string? root, IProcessRunner? git)
    {
        var key = HierarchyModule.WorkDirKey(dir);
        T Read<T>(Func<Func<string, object?[], IReadOnlyList<object?[]>>, T> body, T fallback)
        {
            try
            {
                if (g.OpenReader(g.Environment.AhHome).Reader is not { } reader)
                {
                    return fallback;
                }

                using (reader)
                {
                    return body(reader.Query);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                return fallback;
            }
        }

        string? StateOf(Func<string, object?[], IReadOnlyList<object?[]>> q, string id) =>
            HierarchyModule.WorkResolve(q, dir, id, null).Row is { } row ? HierarchyModule.WorkItemOf(q, g.Hierarchy.Progress, dir, row).Plan?.State : null;

        return new CardFacts(
            repo,
            root,
            git,
            id => Read(q => StateOf(q, id), null),
            n => Read(
                q => q("SELECT status, decided_by, updated_ms FROM adrs WHERE hier_dir = ?1 AND n = ?2", [key, n]) is [var r]
                    ? new CardAdr(
                        (string)r[0]!, r[1] as string, r[2] as long? ?? 0,
                        q("SELECT adr_n FROM adr_links WHERE hier_dir = ?1 AND kind = 'supersedes' AND target = ?2 ORDER BY adr_n", [key, AdrVerb.Id(n)]) is [var l, ..] ? l[0] as long? : null)
                    : null,
                null),
            question => Read<(string, string)?>(
                q =>
                {
                    // the item's newest ask names the question, from the store of the team that parked it (as WorkVerb.ParkedAsk reads it)
                    var asks = HierarchyModule.WorkAttachments(q, dir, null).Where(static a => a.Kind == HierarchyModule.WorkAskKind).GroupBy(static a => a.N).Select(static a => a.Last());
                    if (asks.FirstOrDefault(a => a.Ref == HierarchyModule.WorkAskRefPrefix + question.Id && (a.Title is not { Length: > 0 } team || team == question.Team)) is not { } ask)
                    {
                        return null;
                    }

                    var id = HierarchyModule.WorkId(HierarchyModule.WorkPrefix(q, dir) ?? "w", ask.N);
                    return StateOf(q, id) is { } state ? (id, state) : null;
                },
                null))
        {
            Stream = (team, stream) =>
            {
                try
                {
                    return g.Roster.ReadTeamRecord(dir, team).Member("streams")?.Member(stream);
                }
                catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
                {
                    return null;
                }
            },
        };
    }

    /// <summary>
    /// A source verb's close (§3.3): every open card <paramref name="only"/> admits, in the stores of work dir <paramref name="dir"/> and of
    /// <paramref name="cwd"/>'s hierarchy dir and the extra <paramref name="stores"/>, closed by <paramref name="by"/> when settled. Git rules run only
    /// with <paramref name="git"/>. Returns <c>q&lt;k&gt; (reason)</c> per card closed; a failure closes nothing and is never thrown.
    /// </summary>
    internal static IReadOnlyList<string> Close(ServiceGraph g, string dir, string cwd, string by, Func<ParkedQuestion, bool> only, bool git, params string?[] stores)
    {
        try
        {
            var (repo, root) = git ? RepoOf(g, cwd) : (null, null);
            var facts = Facts(g, dir, repo, root, git ? g.Runner : null);
            var at = Ah.Core.Time.Timestamps.ToIsoString(g.Io.Clock.UtcNow);
            return [.. stores.Prepend(g.Config.HierarchyDir(cwd)).Prepend(dir).OfType<string>().Where(static s => s.Length > 0).Distinct(StringComparer.Ordinal)
                .SelectMany(s => HierarchyModule.CardSweep(g.Io.Files, g.Hierarchy, s, facts, by, at, only))
                .Where(static r => r.Closed).Select(static r => $"{r.Question.Id} ({r.Outcome.Reason})")];
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>The teams of <paramref name="pool"/> with checklist rows; empty when the store cannot be read.</summary>
    internal static IReadOnlyList<string> Teams(ServiceGraph g, string pool)
    {
        try
        {
            if (g.OpenReader(g.Environment.AhHome).Reader is not { } reader)
            {
                return [];
            }

            using (reader)
            {
                return HierarchyModule.ChecklistTeams(reader.Query, pool);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>The git common dir (absolute) and main checkout root of <paramref name="cwd"/>, as the unshipped watch keys its questions; nulls outside a checkout.</summary>
    internal static (string? Repo, string? Root) RepoOf(ServiceGraph g, string cwd)
    {
        var root = g.Config.CheckoutRoot(cwd);
        var repo = root is null ? null
            : HierarchyModule.TreeGit(g.Runner, root, "rev-parse", "--path-format=absolute", "--git-common-dir") is { Ok: true } r && r.Stdout.Trim() is { Length: > 0 } common ? common.TrimEnd('/') : null;
        return (repo, root);
    }
}
