using System.Globalization;
using Ah.Abstractions;
using Ah.Platform.Interop;

namespace Ah.Platform;

/// <summary>The kernel reader of this system, if it has one: macOS <see cref="NativeProcInfo"/>, Linux <see cref="LinuxProcInfo"/>.</summary>
internal static class KernelProcInfo
{
    /// <summary>True where the kernel can be asked; false means callers fall back to <c>ps</c> (<c>AH_PROC_KERNEL=off</c> forces that).</summary>
    internal static bool Supported => NativeProcInfo.Supported || LinuxProcInfo.Supported;

    /// <summary>The parent of <paramref name="pid"/> and a number that orders starts (a parent's is never above its child's): microseconds on macOS, the start tick on Linux.</summary>
    internal static (int Parent, long Order)? Hop(int pid)
    {
        if (LinuxProcInfo.Supported)
        {
            return LinuxProcInfo.TryLookupTick(pid, out var linuxParent, out var tick) ? (linuxParent, tick) : null;
        }

        return NativeProcInfo.TryLookupMicros(pid, out var parent, out long micros) ? (parent, micros) : null;
    }
}

/// <summary>
/// A process's parent and start read from <c>/proc/&lt;pid&gt;/stat</c>, with no <c>ps</c>. The start tick is the kernel's; the
/// start text is that tick on the boot instant the <see cref="BootAnchor"/> holds for it, so it does not move when the clock is
/// stepped. With no usable anchor there is no start, and the live boot instant is never used in its place.
/// </summary>
internal static class LinuxProcInfo
{
    private static readonly long TicksPerSecond = ReadTicksPerSecond();

    /// <summary>True on Linux unless <c>AH_PROC_KERNEL=off</c>, which hands every question to <c>ps</c> as on macOS.</summary>
    internal static bool Supported => OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("AH_PROC_KERNEL") != "off";

    /// <summary>
    /// The parent pid (field 4) and the start tick (field 22) of a <c>/proc/&lt;pid&gt;/stat</c> line. The process name, field 2, is in
    /// parentheses and may hold spaces and parentheses itself, so fields are counted after the last <c>)</c>.
    /// </summary>
    internal static bool TryParseStat(string stat, out int parent, out long startTick)
    {
        parent = 0;
        startTick = 0;
        var close = stat.LastIndexOf(')');
        if (close < 0)
        {
            return false;
        }

        // fields[0] is field 3 (the state): the parent is fields[1], the start tick fields[19].
        var fields = stat[(close + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 20
            && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out parent)
            && long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out startTick);
    }

    /// <summary>The first number of <c>/proc/uptime</c> (seconds since boot, with a fraction) in clock ticks, or null.</summary>
    internal static long? ParseUptimeTicks(string uptime, long ticksPerSecond)
    {
        var first = uptime.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        var parts = first.Split('.');
        if (parts.Length is < 1 or > 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var whole))
        {
            return null;
        }

        long fraction = 0;
        long scale = 1;
        if (parts.Length == 2)
        {
            if (parts[1].Length is 0 or > 9 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out fraction))
            {
                return null;
            }

            scale = (long)Math.Pow(10, parts[1].Length);
        }

        return (whole * ticksPerSecond) + (fraction * ticksPerSecond / scale);
    }

    /// <summary>The parent and the start tick of <paramref name="pid"/>; false when there is no such process or its line does not parse.</summary>
    internal static bool TryLookupTick(int pid, out int parent, out long startTick)
    {
        parent = 0;
        startTick = 0;
        if (!Supported || pid <= 0 || TicksPerSecond <= 0)
        {
            return false;
        }

        try
        {
            return TryParseStat(File.ReadAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/{pid}/stat")), out parent, out startTick);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The parent and the start text of <paramref name="pid"/>, its start placed with <paramref name="anchor"/>; false when there
    /// is no such process, or no usable anchor (null) to place its start with.
    /// </summary>
    internal static bool TryLookup(int pid, IReadOnlyList<BootSegment>? anchor, out int parent, out string start)
    {
        start = string.Empty;
        if (!TryLookupTick(pid, out parent, out var tick) || anchor is null)
        {
            return false;
        }

        start = NativeProcInfo.StartText(DateTimeOffset.FromUnixTimeSeconds(BootAnchor.StartSeconds(anchor, tick, TicksPerSecond)).UtcDateTime);
        return true;
    }

    /// <summary>The boot instant the oldest starts of this boot were computed from: the anchor's first; null with no usable anchor.</summary>
    internal static DateTimeOffset? BootInstant() => ReadAnchor(out _) is { } segments ? DateTimeOffset.FromUnixTimeSeconds(segments[0].Instant) : null;

    /// <summary>
    /// This user's boot anchor, read from its one place and checked against the live boot instant now; null, with
    /// <paramref name="problem"/>, when there is no usable one. A caller that asks often keeps the answer for up to a second.
    /// </summary>
    internal static IReadOnlyList<BootSegment>? ReadAnchor(out string? problem)
    {
        try
        {
            string home;
            try
            {
                home = new SystemEnvironment(null).HomeDirectory;
            }
            catch (InvalidOperationException e)
            {
                problem = $"there is no home directory to keep the boot anchor in: {e.Message}";
                return null;
            }

            if (!home.StartsWith('/'))
            {
                problem = "the home directory is not an absolute path, so there is no place for the boot anchor";
                return null;
            }

            var bootId = File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
            var live = BootTime.ParseProcStat(File.ReadAllText("/proc/stat"));
            var tick = ParseUptimeTicks(File.ReadAllText("/proc/uptime"), TicksPerSecond);
            if (live is null || tick is null)
            {
                problem = "the boot instant or the time since boot could not be read from /proc";
                return null;
            }

            return BootAnchor.Resolve(
                Path.Join(home, ".claude", "ah2", "run", "boot-anchor"), bootId, live.Value.ToUnixTimeSeconds(), tick.Value, Libc.GetEuid(), new FileReader(), new RawFileWriter(), new LockProvider(new SystemClock(), new SystemRandom(), ILockProvider.StaleAfter), out problem);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            problem = $"the boot anchor could not be read: {e.Message}";
            return null;
        }
    }

    private static long ReadTicksPerSecond()
    {
        if (!OperatingSystem.IsLinux())
        {
            return 0;
        }

        try
        {
            return Libc.SysConf(Libc.ScClkTckLinux);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }
}
