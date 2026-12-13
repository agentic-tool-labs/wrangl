using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Core.Time;
using Ah.Hierarchy;

namespace Ah.Commands;

/// <summary>
/// One unshipped question to park: its dedupe key, header, text, option labels, default label, class (<c>blocker</c>, <c>soon</c> or <c>eventually</c>), optional detail
/// text, the branches it asks about, the items it names (<c>unshipped_items</c>), each option's description, parallel to <see cref="Options"/>,
/// and the ref the branches were judged against (<c>unshipped_target</c>, #128).
/// </summary>
public sealed record UnshippedNotice(string Key, string Header, string Question, IReadOnlyList<string> Options, string Default, string Class, string? Detail = null, IReadOnlyList<string>? Branches = null, IReadOnlyList<string>? Items = null, IReadOnlyList<string>? Notes = null, string? Target = null);

/// <summary>
/// The one park function of the unshipped feature (spec unshipped-tracking Amendment 3 G8), modelled on the spend cap's park: read the store,
/// take <c>NextId</c>, append, refresh the status, retry 3 times on an id race, and dedupe by key. A system notice: no caller-class check.
/// Callers: <c>ah work drop --abandon</c> (G6 (3)), the watch's host (A3.2), and <c>disband</c> / <c>stream-done</c> at close (adr-120).
/// </summary>
internal static class UnshippedPark
{
    /// <summary>The <c>source</c> stamp of every question parked here.</summary>
    internal const string Source = HierarchyModule.UnshippedSource;

    /// <summary>
    /// Parks <paramref name="notice"/> in the store of <paramref name="team"/>'s home (else <paramref name="dir"/>), unless a question with its key is
    /// already there, answered or not, whose id it returns with <c>New</c> false. Null id and the reason when the store could not be read or written.
    /// </summary>
    internal static (string? Id, bool New, string? Error) Park(IFileReader files, HierarchyServices hierarchy, IClock clock, string dir, string? team, UnshippedNotice notice)
    {
        try
        {
            var home = Home(hierarchy, dir, team);
            var path = ParkedQuestions.PathIn(home);
            _ = ParkedQuestions.MatchRecorded(files, hierarchy.StateCalls, home, mayMark: true);
            // ponytail: three tries, as the spend cap's park; a home where every try loses a race reports the park as failed
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (!files.ReadAskLog(path).TryLines(out var stored))
                {
                    return (null, false, "the asks store could not be read");
                }

                if (ParkedFor(stored, notice.Key) is { } asked)
                {
                    return (asked, attempt > 0, null);
                }

                var id = ParkedQuestions.NextId(ParkedQuestions.Fold(string.Join('\n', stored)));
                hierarchy.StateCalls.AppendParkedQuestion(home, Line(clock, team, notice, id), new StateCallOptions(OperationId: $"park:{id}"));
                hierarchy.Status.RefreshStatus(home);
                if (files.ReadAskLog(path).TryLines(out var after) && ParkedFor(after, notice.Key) is { } held)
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
    internal static (IReadOnlySet<string> Parked, IReadOnlySet<string> Answered) Keys(IFileReader files, HierarchyServices hierarchy, string dir, string? team)
    {
        if (!files.ReadAskLog(ParkedQuestions.PathIn(Home(hierarchy, dir, team))).TryLines(out var lines))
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
    /// ah2-1531: the branches listed by the still-open questions of <paramref name="dir"/>'s store whose key starts with <paramref name="prefix"/>
    /// (<c>unshipped-close:&lt;repo&gt;:&lt;team&gt;:</c>), each with the id of the first question listing it; empty when the store cannot be read.
    /// ah2-1544: a question parked before 2.0.118 counts too: its stream-scoped key (<c>&lt;team&gt;/&lt;stream&gt;:</c>) matches, and its branches
    /// are read from its question text, as it stored no branch list.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> OpenBranches(IFileReader files, HierarchyServices hierarchy, string dir, string prefix)
    {
        var asked = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = ParkedQuestions.PathIn(dir);
        _ = ParkedQuestions.MatchRecorded(files, hierarchy.StateCalls, dir, mayMark: true);
        if (!files.ReadAskLog(path).TryLines(out var lines))
        {
            return asked;
        }

        var streamPrefix = prefix[..^1] + "/";
        var open = ParkedQuestions.Fold(string.Join('\n', lines)).Where(static q => q.Open).Select(static q => q.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(line), out var row) && row.Member("kind") is { IsText: true } kind && kind.AsString() == "parked"
                && row.Member("unshipped_key") is { IsText: true } k && (k.AsString().StartsWith(prefix, StringComparison.Ordinal) || k.AsString().StartsWith(streamPrefix, StringComparison.Ordinal))
                && row.Member("id") is { IsText: true } id && open.Contains(id.AsString()))
            {
                var branches = row.Member("unshipped_branches") is { IsArray: true } listed
                    ? listed.AsArray().Where(static b => b.IsText).Select(static b => b.AsString())
                    : BranchesInText(row.Member("question") is { IsMap: true } q && q.Member("question") is { IsText: true } t ? t.AsString() : string.Empty);
                foreach (var b in branches)
                {
                    asked.TryAdd(b, id.AsString());
                }
            }
        }

        return asked;
    }

    /// <summary>The branches a close-time question's text names; the one parser is the card rules' (needs-you-cards §3.6).</summary>
    internal static IEnumerable<string> BranchesInText(string text) => HierarchyModule.CloseBranchesInText(text);

    /// <summary>The store a team parks in: its team's home, else the hierarchy dir.</summary>
    internal static string Home(HierarchyServices hierarchy, string dir, string? team)
    {
        try
        {
            return team is not null && hierarchy.Messages.TeamHome(dir, null, team) is { Length: > 0 } home ? home : dir;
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

    private static JsonObject Line(IClock clock, string? team, UnshippedNotice notice, string id)
    {
        var options = new JsonArray();
        for (var i = 0; i < notice.Options.Count; i++)
        {
            var option = new JsonObject { ["label"] = notice.Options[i] };
            if (notice.Notes is { } notes && i < notes.Count)
            {
                option["description"] = notes[i];
            }

            options.Add(option);
        }

        var question = new JsonObject { ["question"] = notice.Question, ["header"] = notice.Header, ["multiSelect"] = false, ["options"] = options };
        if (notice.Detail is { } detail)
        {
            question["detail"] = detail;
        }

        var line = ParkedQuestions.ParkedLine(id, Timestamps.ToIsoString(clock.UtcNow), team ?? string.Empty, null, null, 0, question, Source, notice.Default);
        if (team is not null)
        {
            line["asked_for"] = $"orchestrator@{team}";
        }

        line["class"] = notice.Class;
        line["unshipped_key"] = notice.Key;
        if (notice.Branches is { } branches)
        {
            var array = new JsonArray();
            array.AddRange(branches.Select(static b => (JsonValue)b));
            line["unshipped_branches"] = array;
        }

        if (notice.Target is { } target)
        {
            line["unshipped_target"] = target;
        }

        if (notice.Items is { } items)
        {
            var array = new JsonArray();
            array.AddRange(items.Select(static i => (JsonValue)i));
            line["unshipped_items"] = array;
        }

        return line;
    }
}
