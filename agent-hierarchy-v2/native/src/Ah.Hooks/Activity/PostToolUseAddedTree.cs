using Ah.Abstractions;
using Ah.Hooks.Gates;
using Ah.Hooks.Plumbing;

namespace Ah.Hooks.Activity;

/// <summary>
/// ah2-1372 Part B (Amendment 1): PostToolUse (Bash): after a successful <c>git … worktree add &lt;path&gt; …</c> by a session that
/// <see cref="SoftRules.MemberOfSession"/> resolves to a member, appends the real path of <c>&lt;path&gt;</c> to that member row's
/// <see cref="SoftRules.AddedTreesField"/> through <c>UpdateTeam</c>, when it lies under <c>&lt;repo&gt;/.claude/worktrees/</c>. The row is
/// the one the own-tree switch pass reads. It never fails the tool, never prints and never blocks.
/// </summary>
internal static class PostToolUseAddedTree
{
    public static void Record(GateContext c)
    {
        if (c.ToolName() != "Bash" || !(c.Command() ?? string.Empty).Contains("worktree", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (!PostToolUseLedgerRecord.Succeeded(c) || Added(c) is not { Count: > 0 } trees
                || SoftRules.SessionMember(c) is not ({ } name, var source) || source() is not { } where)
            {
                return;
            }

            var session = c.SessionKey();
            foreach (var tree in trees)
            {
                var result = c.Services.Hierarchy.StateCalls.UpdateTeam(
                    where.Home, where.Team, doc => SoftRules.WithAddedTree(doc, name, session, tree), new StateCallOptions(Hook: true));
                if (!result.Result.Ok)
                {
                    c.LogError(new InvalidOperationException($"added_trees not recorded for {name}: {result.Result.Error ?? result.Result.ErrorCode ?? "refused"}"));
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            c.LogError(e);
        }
    }

    /// <summary>
    /// The real paths of the trees the call's <c>git [-C dir]… worktree add [options] &lt;path&gt;</c> commands made under
    /// <c>&lt;repo&gt;/.claude/worktrees/</c>: <c>&lt;path&gt;</c> resolved against the <c>-C</c> dirs, else the cwd. A path the shell would
    /// expand, or one that does not exist, is skipped.
    /// </summary>
    private static List<string> Added(GateContext c)
    {
        var found = new List<string>();
        foreach (var cmd in SoftRules.Shell(c) ?? [])
        {
            var argv = cmd.Argv;
            var dir = c.Cwd();
            var i = SoftRules.GitSubcommandIndex(argv, (name, value) => dir = name == "-C" ? Path.GetFullPath(value, dir) : dir);
            if (i < 0 || i + 1 >= argv.Count || argv[i] != "worktree" || argv[i + 1] != "add" || AddPath(argv, i + 2) is not { } path
                || path.AsSpan().ContainsAny(SoftRules.ExpandingChars) || Ah.Core.Text.PathGuard.RealPath(Path.GetFullPath(path, dir), strict: true) is not { } real)
            {
                continue;
            }

            var tree = real.TrimEnd('/');
            if (c.Services.Files.Exists(tree) && SoftRules.UnderRepoWorktrees(c, tree) && !found.Contains(tree))
            {
                found.Add(tree);
            }
        }

        return found;
    }

    /// <summary>The first positional of <c>worktree add</c> from <paramref name="start"/>: options are skipped, with the value of <c>-b</c>, <c>-B</c> and <c>--reason</c>.</summary>
    private static string? AddPath(IReadOnlyList<string> argv, int start)
    {
        for (var i = start; i < argv.Count; i++)
        {
            if (argv[i] == "--")
            {
                return i + 1 < argv.Count ? argv[i + 1] : null;
            }

            if (argv[i] is "-b" or "-B" or "--reason")
            {
                i++;
            }
            else if (!argv[i].StartsWith('-'))
            {
                return argv[i];
            }
        }

        return null;
    }
}
