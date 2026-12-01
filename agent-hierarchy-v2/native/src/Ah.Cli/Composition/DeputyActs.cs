using Ah.Mesh;

namespace Ah.Cli.Composition;

/// <summary>
/// deputy-parity §5.2: the one place the CLI and the daemon's routes tell the chief of a chief-level act its deputy on duty made. The
/// deputy has the chief's rights (adr-58); what it owes is the report, and ah sends it so no act depends on the deputy remembering.
/// </summary>
internal static class DeputyActs
{
    /// <summary>
    /// When <paramref name="caller"/> is a deputy on duty, sends its team's chief the <c>DEPUTY-ACT</c> note for <paramref name="verb"/>.
    /// Returns the one warning line to print when the note could not be sent; null when it was sent, and for every other caller, who
    /// owes no such note. The act has already happened and never fails for this.
    /// </summary>
    internal static string? Tell(ServiceGraph g, CutoverCaller caller, string cwd, string hierarchyDir, string verb, string target, string what)
    {
        if (caller.Kind != CutoverCallerKind.DeputyChief || DecisionProof.TeamOf(caller.Detail) is not { } team)
        {
            return null;
        }

        return MeshModule.SendDeputyAct(g.Mailbox, team, cwd, hierarchyDir, verb, target, what, g.Io.Clock.UtcNow) is { } why
            ? $"ah: warning: chief@{team} was not told of this act ({verb}): {why}"
            : null;
    }
}
