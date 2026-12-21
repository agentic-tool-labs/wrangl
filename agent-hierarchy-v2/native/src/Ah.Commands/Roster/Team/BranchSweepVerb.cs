using System.Text;
using Ah.Abstractions;

namespace Ah.Commands;

/// <summary>
/// <c>branch-sweep</c>: runs <c>scripts/branch-sweep.sh</c> of the running ah's own plugin root with the arguments given, in the
/// <c>--cwd</c> directory, and passes its output and exit code through. <c>--cwd</c> is the roster layer's and is not passed on;
/// every other argument is, unchanged. The script's plan form stays the default and <c>--commit</c> is still what removes.
/// </summary>
internal static class BranchSweepVerb
{
    internal static int Run(RosterContext c)
    {
        if (c.Services.Launch is null)
        {
            c.Stderr.WriteLine("ah: roster branch-sweep is not implemented natively: the launch layer is not composed");
            return 70;
        }

        // hk-sweep-verb-2 (a): the installed root (what ~/.local/bin/ah links to and install.json names), never a requested one;
        // with none (a development run from a work tree) the running root
        var root = c.PluginRoot;
        if (c.Services.Config.StableAhPluginDir() is { } installed)
        {
            if (c.Services.Files.RealPath(root) != installed)
            {
                c.Stderr.WriteLine($"ah: roster branch-sweep: running the installed plugin's script from {installed}, not {root}");
            }

            root = installed;
        }

        var script = Path.Combine(root, "scripts", "branch-sweep.sh");
        if (!File.Exists(script))
        {
            throw new RosterFailure($"branch-sweep: {script} not found; the plugin install is incomplete");
        }

        // stderr is inherited so the script's progress lines show while it runs
        var result = c.Services.Launch.Processes.Run(new ProcessRequest([script, .. ScriptArgs(c.Argv, c.Command)], c.Cwd, OutputCapBytes: 64 << 20) { InheritStderr = true });
        c.Stdout.Write(Encoding.UTF8.GetString(result.Stdout.Span));
        c.Stderr.Write(Encoding.UTF8.GetString(result.Stderr.Span));
        return result.ExitCode ?? 128 + (result.Signal ?? 0);
    }

    /// <summary>The roster arguments without the verb word and without <c>--cwd &lt;path&gt;</c> / <c>--cwd=&lt;path&gt;</c>.</summary>
    internal static List<string> ScriptArgs(IReadOnlyList<string> argv, string verb)
    {
        var args = new List<string>();
        var verbSeen = false;
        for (var i = 0; i < argv.Count; i++)
        {
            if (argv[i] == "--cwd")
            {
                i++;
            }
            else if (argv[i].StartsWith("--cwd=", StringComparison.Ordinal))
            {
            }
            else if (!verbSeen && argv[i] == verb)
            {
                verbSeen = true;
            }
            else
            {
                args.Add(argv[i]);
            }
        }

        return args;
    }
}
