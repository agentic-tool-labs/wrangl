using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.Core.Time;
using Ah.Hierarchy;

namespace Ah.Cli.Verbs;

/// <summary>
/// The one park function of the unshipped feature (spec unshipped-tracking Amendment 3 G8), modelled on the spend cap's park: read the store,
/// take <c>NextId</c>, append, refresh the status, retry 3 times on an id race, and dedupe by key. A system notice: no caller-class check.
/// Callers: <c>ah work drop --abandon</c> (G6 (3)) and the watch's host (A3.2).
/// </summary>
internal static class UnshippedPark
{
    /// <summary>The <c>source</c> stamp of every question parked here.</summary>
    internal const string Source = "ah:unshipped";

    /// <summary>One question: its dedupe key, header, text, option labels, default label, class (<c>blocker</c>, <c>soon</c> or <c>eventually</c>) and optional detail text.</summary>
    internal sealed record Notice(string Key, string Header, string Question, IReadOnlyList<string> Options, string Default, string Class, string? Detail = null);

    /// <summary>The key of a branch episode: a tip move is a new episode (Q4).</summary>
    internal static string EpisodeKey(string repo, string branch, string tip) => Ah.Watch.UnshippedQuestion.EpisodeKey(repo, branch, tip);

    /// <summary>The key of the notice an agent's abandonment of a <c>decider: user</c> item raises (G6 (3)).</summary>
    internal static string AbandonKey(string item, string tip) => Ah.Watch.UnshippedQuestion.AbandonKey(item, tip);

    /// <summary>
    /// Parks <paramref name="notice"/> in the store of <paramref name="team"/>'s home (else <paramref name="dir"/>), unless a question with its key is
    /// already there, answered or not, whose id it returns with <c>New</c> false. Null id and the reason when the store could not be read or written.
    /// </summary>
    internal static (string? Id, bool New, string? Error) Park(ServiceGraph g, string dir, string? team, Notice notice)
    {
        try
        {
            var home = Home(g, dir, team);
            var path = ParkedQuestions.PathIn(home);
            _ = ParkedQuestions.MatchRecorded(g.Io.Files, g.Hierarchy.StateCalls, home, mayMark: true);
            // ponytail: three tries, as the spend cap's park; a home where every try loses a race reports the park as failed
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (!g.Io.Files.ReadAskLog(path).TryLines(out var stored))
                {
                    return (null, false, "the asks store could not be read");
                }

                if (ParkedFor(stored, notice.Key) is { } asked)
                {
                    return (asked, attempt > 0, null);
                }

                var id = ParkedQuestions.NextId(ParkedQuestions.Fold(string.Join('\n', stored)));
                g.Hierarchy.StateCalls.AppendParkedQuestion(home, Line(g, team, notice, id), new StateCallOptions(OperationId: $"park:{id}"));
                g.Hierarchy.Status.RefreshStatus(home);
                if (g.Io.Files.ReadAskLog(path).TryLines(out var after) && ParkedFor(after, notice.Key) is { } held)
                {
                    return (held, true, null);
                }
            }

            return (null, false, "another question took each id this park tried");
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return (null, false, e.Message);
        }
    }

    /// <summary>The keys of the questions parked here (in <paramref name="team"/>'s store): all of them, and those answered; empty when the store cannot be read.</summary>
    internal static (IReadOnlySet<string> Parked, IReadOnlySet<string> Answered) Keys(ServiceGraph g, string dir, string? team)
    {
        if (!g.Io.Files.ReadAskLog(ParkedQuestions.PathIn(Home(g, dir, team))).TryLines(out var lines))
        {
            return (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        }

        var keyOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(line), out var row) && row.Member("kind") is { IsText: true } kind && kind.AsString() == "parked"
                && row.Member("unshipped_key") is { IsText: true } k && row.Member("id") is { IsText: true } id)
            {
                keyOf.TryAdd(id.AsString(), k.AsString());
            }
        }

        return (keyOf.Values.ToHashSet(StringComparer.Ordinal), ParkedQuestions.Fold(string.Join('\n', lines)).Where(q => !q.Open && keyOf.ContainsKey(q.Id)).Select(q => keyOf[q.Id]).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// Where an abandonment question goes (A17.3): the main checkout's hierarchy dir and its first team not on hold, by the daemon's own team
    /// enumeration, which is the store and asker the unshipped pass uses, so each side's dedupe key sees the other's question.
    /// </summary>
    internal static (string Dir, string? Team) AbandonStore(ServiceGraph g, string dir)
    {
        try
        {
            var main = Path.GetDirectoryName(Path.GetDirectoryName(dir)) is { Length: > 0 } root ? g.Config.MainHierarchyDir(root) ?? dir : dir;
            var team = new StallHost(g, g.Environment.AhHome, () => true, () => null).TeamsIncludingHeld()
                .FirstOrDefault(t => t.HierarchyDir == main && g.Roster.HoldOf(main, t.Name) is null);
            return (main, team?.Name);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return (dir, null);
        }
    }

    /// <summary>The store a team parks in: its team's home, else the hierarchy dir.</summary>
    private static string Home(ServiceGraph g, string dir, string? team)
    {
        try
        {
            return team is not null && g.Hierarchy.Messages.TeamHome(dir, null, team) is { Length: > 0 } home ? home : dir;
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return dir;
        }
    }

    /// <summary>The id of the question already parked under <paramref name="key"/>, answered or not, or null.</summary>
    private static string? ParkedFor(IEnumerable<string> lines, string key)
    {
        foreach (var line in lines)
        {
            if (JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(line), out var row) && row.Member("kind") is { IsText: true } kind && kind.AsString() == "parked"
                && row.Member("unshipped_key") is { IsText: true } k && k.AsString() == key && row.Member("id") is { IsText: true } id)
            {
                return id.AsString();
            }
        }

        return null;
    }

    private static JsonObject Line(ServiceGraph g, string? team, Notice notice, string id)
    {
        var options = new JsonArray();
        foreach (var label in notice.Options)
        {
            options.Add(new JsonObject { ["label"] = label });
        }

        var question = new JsonObject { ["question"] = notice.Question, ["header"] = notice.Header, ["multiSelect"] = false, ["options"] = options };
        if (notice.Detail is { } detail)
        {
            question["detail"] = detail;
        }

        var line = ParkedQuestions.ParkedLine(id, Timestamps.ToIsoString(g.Io.Clock.UtcNow), team ?? string.Empty, null, null, 0, question, Source, notice.Default);
        if (team is not null)
        {
            line["asked_for"] = $"orchestrator@{team}";
        }

        line["class"] = notice.Class;
        line["unshipped_key"] = notice.Key;
        return line;
    }
}
