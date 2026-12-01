using Ah.Abstractions;
using Ah.Core.Json;

namespace Ah.Commands;

/// <summary>
/// <c>roster approve &lt;member&gt; &lt;rule&gt;</c>: the Orchestrator lets one held call of a live member through a soft gate. It appends one
/// <c>soft-gate</c> <c>approve</c> row; the gate consumes it on the member's next call that rule would bounce.
/// </summary>
internal static class ApproveVerb
{
    [Verb("roster:approve")]
    internal static int Approve(string[] rest, TextWriter stdout, TextWriter stderr) =>
        RosterCli.Execute(rest, stdout, stderr, Run);

    private static int Run(RosterContext c)
    {
        if (c.Opts.Positionals is not [var member, var rule])
        {
            throw new RosterFailure("approve: usage: approve <member> <rule> [--cwd <path>]");
        }

        // ah2-310 A2': an approval no gate consults would print "approved" and change nothing.
        if (!Ah.Config.ConfigModule.ApprovableRules.Contains(rule))
        {
            throw new RosterFailure($"approve: no gate consults approvals for \"{rule}\"; rules that can be approved: {string.Join(", ", Ah.Config.ConfigModule.ApprovableRules)}", exitCode: 1);
        }

        var team = c.Services.Roster.ResolveMemberTeam(c.Dir, member);
        if (!team.Found)
        {
            throw new RosterFailure($"approve: no member \"{member}\" in a team of this hierarchy");
        }

        // Amendment 1 A3a: the member may have moved from its recorded tree to the --cwd one, and its gate reads the tree it is in,
        // so a --cwd dir that differs gets the row too. The gate uses whichever it reads.
        var dir = GateDirOf(c, member, team.Team);
        var dirs = new JsonArray();
        foreach (var into in new[] { dir, c.Dir }.Distinct(StringComparer.Ordinal))
        {
            c.Services.Hierarchy.Roster.AppendGateRouted(into, new JsonObject { ["type"] = "soft-gate", ["rule"] = rule, ["outcome"] = "approve", ["member"] = member });
            dirs.Add(into);
        }

        c.Out(new JsonObject { ["status"] = "approved", ["member"] = member, ["rule"] = rule, ["dir"] = dir, ["dirs"] = dirs, ["covers"] = Ah.Config.ConfigModule.ApprovalCovers });
        return 0;
    }

    /// <summary>
    /// ah2-881 A3: where the member's gate reads its rows: the hierarchy dir of its recorded work root (else its row's
    /// <c>expected_root</c>) when that tree exists, else the <c>--cwd</c> one.
    /// </summary>
    private static string GateDirOf(RosterContext c, string member, string? team)
    {
        var root = WorkTreeAssignment.RecordedRootOf(c, member) is { Length: > 0 } recorded ? recorded
            : c.Services.Roster.TeamMemberByName(c.Dir, member, team).Member("expected_root") is { IsText: true } expected && expected.AsString().Length > 0 ? expected.AsString()
            : null;
        return root is not null && c.Services.Files.Stat(root) is not null ? c.Services.Config.HierarchyDir(root) : c.Dir;
    }
}
