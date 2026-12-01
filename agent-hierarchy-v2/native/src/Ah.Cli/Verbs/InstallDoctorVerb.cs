using Ah.Abstractions;
using Ah.Cli.Delegation;

namespace Ah.Cli.Verbs;

/// <summary>
/// <c>ah doctor [--fix [--restart-daemon | --detach]]</c> (ah2-850): a thin locator. It takes the newer of the newest installed
/// record's root and the caller's own root (the other when that one has no installer) and replaces itself with
/// <c>bash &lt;root&gt;/scripts/install.sh --doctor [--apply] [--restart-daemon]</c> (the first <c>bash</c> on PATH, else
/// <c>/bin/bash</c>), so the checks are always the newest
/// installer's and the exit code is the script's. <c>--fix --detach</c> instead starts the background rebuild from that root, as
/// <c>roster doctor --fix</c> does, prints one line and returns. No daemon, project or roster is needed.
/// </summary>
internal static class InstallDoctorVerb
{
    internal const string Usage = "usage: ah doctor [--fix [--restart-daemon | --detach]]";

    internal static int Run(CliContext context, string[] rest, TextWriter stdout, TextWriter stderr)
    {
        bool fix = false, restart = false, detach = false;
        foreach (var argument in rest)
        {
            switch (argument)
            {
                case "--fix": fix = true; break;
                case "--restart-daemon": restart = true; break;
                case "--detach": detach = true; break;
                default:
                    stderr.WriteLine(Usage);
                    return 2;
            }
        }

        if ((restart || detach) && !fix || restart && detach)
        {
            stderr.WriteLine(Usage);
            return 2;
        }

        // The newer of the newest record's root and the caller's own (a dev tree ahead of every record runs its own script), else
        // the other: the first of them that has an installer.
        var newest = PluginResolver.Newest(context.Env, BuildInfo.PluginName);
        var own = context.Env.Plugin?.Root is { Length: > 0 } r ? r : null;
        var ownVersion = own is null ? null : WhereVerb.ReadField(Path.Combine(own, ".claude-plugin", "plugin.json"), "version");
        var ownNewer = ownVersion is not null && (newest?.Version is null || Ah.DaemonClient.DaemonClientModule.CompareVersions(ownVersion, newest.Value.Version) > 0);
        string?[] candidates = ownNewer ? [own, newest?.Root] : [newest?.Root, own];
        var root = candidates.FirstOrDefault(r => r is not null && File.Exists(Path.Combine(r, "scripts", "install.sh")));
        var script = root is null ? null : Path.Combine(root, "scripts", "install.sh");
        if (root is null)
        {
            stderr.WriteLine("ah doctor: no installed plugin with scripts/install.sh was found; reinstall the plugin, then run /wrangl:hierarchy install");
            return 1;
        }

        if (detach)
        {
            var version = WhereVerb.ReadField(Path.Combine(root, ".claude-plugin", "plugin.json"), "version") ?? "unknown";
            var contract = WhereVerb.ReadField(Path.Combine(root, "native", "cutover.json"), "contract") ?? "0";
            var io = Ah.Platform.PlatformModule.CreateIo(null);
            var line = Ah.Hooks.HooksModule.AhdBuildFix(
                new Composition.InstallStampHost(io.Writer, Ah.Platform.PlatformModule.CreateDetachedSpawner()),
                new PinnedPlugin(context.Env, new PluginInfo(root, BuildInfo.PluginName, version, contract)),
                io.Files,
                version,
                io.Clock.UtcNow,
                "ah doctor");
            stdout.WriteLine(line ?? $"ahd-build: current with {version}, or not installed; no rebuild started");
            return 0;
        }

        context.Exec.Exec([Bash(context.Env.GetVariable("PATH")), script!, "--doctor", .. fix ? ["--apply"] : Array.Empty<string>(), .. restart ? ["--restart-daemon"] : Array.Empty<string>()]);
        return 1;
    }

    /// <summary>The first executable <c>bash</c> in an absolute directory of <paramref name="path"/>, else <c>/bin/bash</c>.</summary>
    private static string Bash(string? path) =>
        PathLookup.OnPath("bash", string.Join(':', (path ?? string.Empty).Split(':').Where(Path.IsPathRooted))) ?? "/bin/bash";

    /// <summary>The caller's environment with the plugin pinned to the newest installed root, for the rebuild start.</summary>
    private sealed class PinnedPlugin(IAhEnvironment inner, PluginInfo plugin) : IAhEnvironment
    {
        public string? GetVariable(string name) => inner.GetVariable(name);

        public bool TestMode => inner.TestMode;

        public bool TestModeHolds(string? ahTest, string? ahHome) => inner.TestModeHolds(ahTest, ahHome);

        public bool TestModeInRealHome => inner.TestModeInRealHome;

        public bool TestLimiterOff => inner.TestLimiterOff;

        public string? GetTestOnly(string name) => inner.GetTestOnly(name);

        public string HomeDirectory => inner.HomeDirectory;

        public string AhHome => inner.AhHome;

        public PluginInfo? Plugin => plugin;
    }
}
