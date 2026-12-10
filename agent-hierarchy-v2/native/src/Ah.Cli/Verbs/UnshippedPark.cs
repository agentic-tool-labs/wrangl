using Ah.Cli.Composition;

namespace Ah.Cli.Verbs;

/// <summary>
/// The unshipped park over the service graph: the one park function is <c>Ah.Commands</c>' (adr-120 S3: <c>disband</c> and <c>stream-done</c>
/// reach it there); this adds the abandonment store and the key helpers. Callers: <c>ah work drop --abandon</c> (G6 (3)) and the watch's host (A3.2).
/// </summary>
internal static class UnshippedPark
{
    /// <summary>The <c>source</c> stamp of every question parked here.</summary>
    internal const string Source = Ah.Commands.CommandsModule.UnshippedSource;

    /// <summary>The key of a branch episode: a tip move is a new episode (Q4).</summary>
    internal static string EpisodeKey(string repo, string branch, string tip) => Ah.Watch.UnshippedQuestion.EpisodeKey(repo, branch, tip);

    /// <summary>The key of the notice an agent's abandonment of a <c>decider: user</c> item raises (G6 (3)).</summary>
    internal static string AbandonKey(string item, string tip) => Ah.Watch.UnshippedQuestion.AbandonKey(item, tip);

    /// <summary>
    /// Parks <paramref name="notice"/> in the store of <paramref name="team"/>'s home (else <paramref name="dir"/>), unless a question with its key is
    /// already there, answered or not, whose id it returns with <c>New</c> false. Null id and the reason when the store could not be read or written.
    /// </summary>
    internal static (string? Id, bool New, string? Error) Park(ServiceGraph g, string dir, string? team, Ah.Commands.UnshippedNotice notice) =>
        Ah.Commands.CommandsModule.ParkUnshipped(g.Io.Files, g.Hierarchy, g.Io.Clock, dir, team, notice);

    /// <summary>The keys of the questions parked here (in <paramref name="team"/>'s store): all of them, and those answered; empty when the store cannot be read.</summary>
    internal static (IReadOnlySet<string> Parked, IReadOnlySet<string> Answered) Keys(ServiceGraph g, string dir, string? team) =>
        Ah.Commands.CommandsModule.UnshippedKeys(g.Io.Files, g.Hierarchy, dir, team);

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

}
