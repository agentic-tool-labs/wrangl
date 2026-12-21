using Ah.Cli.Composition;
using Ah.Hierarchy;
using Ah.StateDb;

namespace Ah.Cli.Verbs;

/// <summary>
/// ah2-1218: the A12.2 branch hint lookups of a board row, for the periodic check (BareHost) and <c>ah work</c> (WorkVerb); the one
/// builder is <see cref="HierarchyModule.ShipHintsOf"/> (A20.3), and the checklist write (ProgressRecords) takes <see cref="RefSlug"/> and
/// <see cref="Logged"/> as its resolvers.
/// </summary>
internal static class ShipHints
{
    /// <summary>The hints for a board row; a failed lookup skips its candidate and goes to <paramref name="failed"/> (candidate, message).</summary>
    internal static ShipBranchHints Of(ServiceGraph g, string ahHome, string dir, WorkRow row, PlanItem? plan, Action<string, string>? failed = null)
    {
        var team = row.IsBacklog ? null : row.Team;
        return HierarchyModule.ShipHintsOf(
            () => team is null ? null : StreamBranch(g, dir, team, row.Stream),
            plan?.Refs,
            id => RefSlug(g, dir, team, id),
            () => Logged(g.OpenReader, ahHome, dir, team, row.Stream, row.Item),
            failed);
    }

    /// <summary>The branch the record of stream <paramref name="stream"/> of <paramref name="team"/> names, or null.</summary>
    internal static string? StreamBranch(ServiceGraph g, string dir, string team, string stream) =>
        g.Roster.ReadTeamRecord(dir, HierarchyModule.TeamFileOf(team)).Member("streams")?.Member(stream)?.Member("branch") is { IsText: true } b ? b.AsString() : null;

    /// <summary>The request slug of ref <paramref name="id"/>: a team item's from the run facts, a backlog item's (no team) from the pool's request.</summary>
    internal static string? RefSlug(ServiceGraph g, string dir, string? team, string id) =>
        team is null ? BacklogWrite.RequestSlug(g.Hierarchy, dir)(id) : g.RunFacts.SlugOf(dir, team, id);

    /// <summary>The commits work_log recorded for the item, read through <paramref name="open"/>; none when the database cannot be read.</summary>
    internal static IReadOnlyList<string> Logged(Func<string, StateDbReaderOpen> open, string ahHome, string dir, string? team, string? stream, string item)
    {
        if (open(ahHome).Reader is not { } reader)
        {
            return [];
        }

        using (reader)
        {
            return HierarchyModule.WorkLoggedCommits(reader.Query, dir, team, stream, item);
        }
    }
}
