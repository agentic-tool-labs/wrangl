using Ah.Abstractions;
using Ah.Core.Text;

namespace Ah.Platform;

/// <summary>
/// Whether this is WSL, and the Windows profile paths behind it (adr-80). <see cref="IsWsl"/> reads one variable and one small file and
/// never runs a process; off Linux it reads nothing. <see cref="Profile"/> runs <c>cmd.exe</c> only when <see cref="IsWsl"/> holds.
/// Each answer is worked out once per instance.
/// </summary>
public interface IWslHost
{
    /// <summary>Linux, and <c>WSL_DISTRO_NAME</c> non-empty or <c>/proc/sys/kernel/osrelease</c> containing <c>microsoft</c> (any case).</summary>
    bool IsWsl { get; }

    /// <summary><c>%USERPROFILE%</c> and <c>%LOCALAPPDATA%</c> as Linux paths; null off WSL or on any failure.</summary>
    WindowsProfile? Profile { get; }

    /// <summary><c>&lt;LOCALAPPDATA&gt;/Programs/herdr-app/herdr-app.exe</c> when the file exists; null off WSL, with no profile, or no file.</summary>
    string? HerdrAppExe { get; }
}

/// <summary>The Windows profile folders, as Linux paths (<c>wslpath -u</c>).</summary>
public sealed record WindowsProfile(string UserProfile, string LocalAppData);

public static partial class PlatformModule
{
    /// <summary>The WSL facts of this machine: <paramref name="environment"/>'s variables, the real file system, and <paramref name="runner"/> for cmd.exe and wslpath.</summary>
    public static IWslHost CreateWslHost(IAhEnvironment environment, IProcessRunner runner)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return new WslHost(environment.GetVariable, ReadOrNull, File.Exists, runner, OperatingSystem.IsLinux());
    }

    /// <summary>The WSL facts over the given seams: variables, a text read (null when unreadable), a file test, a runner, and whether this is Linux.</summary>
    public static IWslHost CreateWslHost(Func<string, string?> getVariable, Func<string, string?> readText, Func<string, bool> fileExists, IProcessRunner runner, bool isLinux) =>
        new WslHost(getVariable, readText, fileExists, runner, isLinux);

    private static string? ReadOrNull(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

internal sealed class WslHost : IWslHost
{
    internal const string OsRelease = "/proc/sys/kernel/osrelease";
    internal const string SystemCmd = "/mnt/c/Windows/System32/cmd.exe";
    internal const string ExeRel = "Programs/herdr-app/herdr-app.exe";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly Func<string, string?> getVariable;
    private readonly Func<string, bool> fileExists;
    private readonly IProcessRunner runner;
    private readonly Lazy<bool> wsl;
    private readonly Lazy<WindowsProfile?> profile;
    private readonly Lazy<string?> exe;

    internal WslHost(Func<string, string?> getVariable, Func<string, string?> readText, Func<string, bool> fileExists, IProcessRunner runner, bool isLinux)
    {
        this.getVariable = getVariable;
        this.fileExists = fileExists;
        this.runner = runner;
        wsl = new(() => isLinux
            && (getVariable("WSL_DISTRO_NAME") is { Length: > 0 }
                || (readText(OsRelease)?.Contains("microsoft", StringComparison.OrdinalIgnoreCase) ?? false)));
        profile = new(ReadProfile);
        exe = new(() => Profile is { } p && NodePath.Join(p.LocalAppData, ExeRel) is var path && fileExists(path) ? path : null);
    }

    public bool IsWsl => wsl.Value;

    public WindowsProfile? Profile => profile.Value;

    public string? HerdrAppExe => exe.Value;

    private WindowsProfile? ReadProfile()
    {
        if (!IsWsl)
        {
            return null;
        }

        // cmd prints a UNC-path warning on stderr when the cwd is in the Linux file system; only stdout is read.
        var lines = Stdout([OnPath("cmd.exe") ?? SystemCmd, "/d", "/c", "echo %USERPROFILE%& echo %LOCALAPPDATA%"])?
            .Split('\n')
            .Select(static l => l.TrimEnd('\r').Trim())
            .Where(static l => l.Length > 0)
            .ToList();
        if (lines is not [var user, var local] || user.Contains('%', StringComparison.Ordinal) || local.Contains('%', StringComparison.Ordinal))
        {
            return null;
        }

        return Linux(user) is { } u && Linux(local) is { } l ? new WindowsProfile(u, l) : null;
    }

    private string? Linux(string windowsPath) =>
        Stdout(["wslpath", "-u", windowsPath])?.TrimEnd('\n', '\r') is { Length: > 0 } p && p.StartsWith('/') && !p.Contains('\n', StringComparison.Ordinal) ? p : null;

    private string? Stdout(IReadOnlyList<string> argv)
    {
        try
        {
            var r = runner.Run(new ProcessRequest(argv, Timeout: Timeout, OutputCapBytes: 64 * 1024));
            return r is { ExitCode: 0, TimedOut: false, Truncated: false } ? Utf8Text.Decode(r.Stdout.Span) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    private string? OnPath(string name)
    {
        foreach (var dir in (getVariable("PATH") ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (dir.StartsWith('/') && NodePath.Join(dir, name) is var candidate && fileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
