using Ah.Abstractions;
using Ah.Core.Text;

namespace Ah.Commands;

/// <summary>
/// The member-name suffixes a team has ever handed out for a role. A dismissed member leaves no row in the team file, so the
/// record's <c>past_names</c>, the team's stored messages, its mailbox box directories and the team-history entries stand
/// in for it. A name is <c>&lt;base&gt;</c> (suffix 1) or <c>&lt;base&gt;-&lt;n&gt;</c>.
/// </summary>
internal static class UsedSuffix
{
    /// <summary>The suffix <paramref name="name"/> carries as a <paramref name="role"/> member under <paramref name="prefix"/>, or 0 when it is not one of its names.</summary>
    internal static int Of(string name, string prefix, string role) => MemberNames.Ordinal(name, prefix, role);

    /// <summary>
    /// The suffixes of the team's current members and the names they were renamed from (the old session may still answer to
    /// one), the names of members that left the team record (<c>past_names</c>), the names its messages were sent to or from
    /// (ah2-1183: a record written before <c>past_names</c> lists no earlier leaver), its box directories and its history entries.
    /// A history entry keeps roles without names, so its <paramref name="role"/> members count as the suffixes 1 to their number.
    /// </summary>
    internal static HashSet<int> Numbers(RosterContext c, string dir, string role, string prefix)
    {
        var used = new HashSet<int>();
        void Add(string? name)
        {
            if (Of(name ?? string.Empty, prefix, role) is > 0 and var n)
            {
                _ = used.Add(n);
            }
        }

        var services = c.Services;
        var team = services.Roster.ReadTeamRecord(dir, c.TeamFile);
        if (team.Member("members") is { IsArray: true } members)
        {
            foreach (var m in members.AsArray())
            {
                Add(MemberPlanning.Text(m.Member("name")));
                Add(MemberPlanning.Text(m.Member("renamed_from")));
            }
        }

        if (team.Member("past_names") is { IsArray: true } past)
        {
            foreach (var p in past.AsArray())
            {
                Add(MemberPlanning.Text(p));
            }
        }

        foreach (var name in services.Hierarchy.Messages.MemberNamesUsed(dir, c.TeamFile))
        {
            Add(name);
        }

        if (services.MemberBoxRoot(services.Roster.TeamPath(dir, c.TeamFile)) is { } root && services.Files.Exists(root))
        {
            foreach (var entry in services.Files.List(root))
            {
                if (services.Files.Stat(Path.Combine(root, entry)) is { Kind: FileKind.Directory })
                {
                    Add(entry);
                }
            }
        }

        if (services.Roster.ReadHistory(dir).Get("teams") is { IsArray: true } teams)
        {
            foreach (var entry in teams.AsArray())
            {
                if (MemberPlanning.Text(entry.Member("alias")) != c.TeamFile || entry.Member("members") is not { IsArray: true } snapshot)
                {
                    continue;
                }

                used.UnionWith(Enumerable.Range(1, snapshot.AsArray().Count(m => MemberPlanning.Text(m.Member("role")) == role)));
            }
        }

        return used;
    }

    /// <summary>The name one above the highest of <paramref name="used"/> and the <c>--names-in-use</c> values.</summary>
    internal static string Next(RosterContext c, HashSet<int> used, string role, string prefix) =>
        MemberNames.Fit(prefix, role, used.Concat(c.RepeatedFlag("names-in-use").Select(n => Of(n, prefix, role))).DefaultIfEmpty().Max() + 1);

    /// <summary><paramref name="name"/> when its suffix is not in <paramref name="used"/>, else <see cref="Next"/>.</summary>
    internal static string Fresh(RosterContext c, HashSet<int> used, string role, string prefix, string name) =>
        used.Contains(Of(name, prefix, role)) ? Next(c, used, role, prefix) : name;
}
