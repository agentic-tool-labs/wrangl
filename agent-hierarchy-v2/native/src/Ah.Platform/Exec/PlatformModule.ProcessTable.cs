using Ah.Abstractions;

namespace Ah.Platform;

public static partial class PlatformModule
{
    /// <summary>The process table as the system <c>ps</c> reports it, run through <paramref name="runner"/>; each <c>ps</c> may take <paramref name="psLimit"/> (default 2 s).</summary>
    public static IProcessTable CreateProcessTable(IProcessRunner runner, TimeSpan? psLimit = null) => new ProcessTable(runner, psLimit);

    /// <summary>When the machine last booted, or null when it cannot be read.</summary>
    public static DateTimeOffset? BootTime(IProcessRunner runner) => Ah.Platform.BootTime.Read(runner);

    /// <summary>
    /// Why no process start can be told on this machine, or null when starts can be told. Only Linux can answer other than null:
    /// there a start needs the user's boot anchor, and an unsafe, malformed or unwritable one is not used.
    /// </summary>
    public static string? BootAnchorProblem() =>
        LinuxProcInfo.Supported && LinuxProcInfo.ReadAnchor(out var problem) is null ? problem ?? "the boot anchor could not be read" : null;
}
