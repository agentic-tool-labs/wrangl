using System.Globalization;
using System.Text;
using Ah.Abstractions;

namespace Ah.Platform;

/// <summary>One stretch of a boot: from <paramref name="FromTick"/> (clock ticks since boot) on, the boot instant was <paramref name="Instant"/> (seconds since the epoch).</summary>
internal readonly record struct BootSegment(long FromTick, long Instant);

/// <summary>
/// The per-boot record that turns a Linux process's start tick into a wall-clock start that never changes. The kernel's boot
/// instant moves when the clock is stepped, so each value it has had this boot is kept with the tick from which it applied, and
/// a process's start uses the one in force when it started. The list is only ever appended to. A file that is not this user's
/// own regular file, or does not parse, is neither used nor overwritten: there is then no anchor, and no start.
/// </summary>
internal static class BootAnchor
{
    private const string Header = "ah-boot-anchor 1";
    private const int MaxBytes = 1 << 20;
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(2);

    private enum Found
    {
        Missing,
        Usable,
        Unsafe,
    }

    /// <summary>
    /// The segments of the boot <paramref name="bootId"/>, read from <paramref name="path"/> and brought up to date: created with
    /// one segment when the file is missing or from another boot, and given one more when the last instant is not
    /// <paramref name="liveInstant"/>. Null, with <paramref name="problem"/>, when there is no usable anchor.
    /// </summary>
    internal static IReadOnlyList<BootSegment>? Resolve(
        string path, string bootId, long liveInstant, long currentTick, uint ownUid, IFileReader files, IRawFileWriter writer, ILockProvider locks, out string? problem)
    {
        if (!ValidBootId(bootId) || liveInstant <= 0 || currentTick < 0)
        {
            problem = "the boot id, the boot instant or the time since boot could not be read";
            return null;
        }

        try
        {
            var found = TryRead(path, ownUid, files, out var fileBoot, out var segments, out problem);
            if (found == Found.Unsafe)
            {
                return null;
            }

            if (found == Found.Usable && fileBoot == bootId && segments[^1].Instant == liveInstant)
            {
                return segments;
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                writer.Mkdir(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            using var held = locks.Acquire(path + ".lock", LockWait);
            if (held is null)
            {
                problem = $"the lock of {path} could not be taken";
                return null;
            }

            // Another process may have written while this one waited: what is on disk now decides.
            found = TryRead(path, ownUid, files, out fileBoot, out segments, out problem);
            if (found == Found.Unsafe)
            {
                return null;
            }

            List<BootSegment> next;
            if (found == Found.Usable && fileBoot == bootId)
            {
                var last = segments[^1];
                if (last.Instant == liveInstant)
                {
                    return segments;
                }

                next = [.. segments, new BootSegment(Math.Max(currentTick, last.FromTick + 1), liveInstant)];
            }
            else
            {
                next = [new BootSegment(0, liveInstant)];
            }

            writer.WriteAtomic(
                path,
                string.Create(CultureInfo.InvariantCulture, $"{path}.tmp.{Environment.ProcessId}"),
                Encode(bootId, next),
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return next;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"{path} could not be read or written: {e.Message}";
            return null;
        }
    }

    /// <summary>The start, in seconds since the epoch, of a process whose start tick is <paramref name="tick"/>: the instant in force at that tick, plus the tick in whole seconds.</summary>
    internal static long StartSeconds(IReadOnlyList<BootSegment> segments, long tick, long ticksPerSecond)
    {
        var instant = segments[0].Instant;
        foreach (var segment in segments)
        {
            if (segment.FromTick > tick)
            {
                break;
            }

            instant = segment.Instant;
        }

        return instant + (tick / ticksPerSecond);
    }

    internal static byte[] Encode(string bootId, IReadOnlyList<BootSegment> segments)
    {
        var text = new StringBuilder().Append(Header).Append('\n').Append("boot ").Append(bootId).Append('\n');
        foreach (var segment in segments)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"{segment.FromTick} {segment.Instant}\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>The strict reading of the file's text: the header, the boot id, then one or more segments, the first from tick 0, ticks rising. Anything else is refused.</summary>
    internal static bool TryParse(string text, out string bootId, out IReadOnlyList<BootSegment> segments)
    {
        bootId = string.Empty;
        segments = [];
        if (!text.EndsWith('\n'))
        {
            return false;
        }

        var lines = text[..^1].Split('\n');
        if (lines.Length < 3 || lines[0] != Header || !lines[1].StartsWith("boot ", StringComparison.Ordinal) || !ValidBootId(lines[1][5..]))
        {
            return false;
        }

        var list = new List<BootSegment>();
        foreach (var line in lines.AsSpan(2))
        {
            var words = line.Split(' ');
            if (words.Length != 2
                || !long.TryParse(words[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from)
                || !long.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var instant)
                || instant <= 0
                || (list.Count == 0 ? from != 0 : from <= list[^1].FromTick))
            {
                return false;
            }

            list.Add(new BootSegment(from, instant));
        }

        bootId = lines[1][5..];
        segments = list;
        return true;
    }

    private static bool ValidBootId(string id) =>
        id.Length is > 0 and <= 64 && id.All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or '-');

    /// <summary>The trust read: a no-follow stat first (this user's regular file, no group or world write bit), then the content through a no-follow open.</summary>
    private static Found TryRead(string path, uint ownUid, IFileReader files, out string bootId, out IReadOnlyList<BootSegment> segments, out string? problem)
    {
        bootId = string.Empty;
        segments = [];
        problem = null;
        if (files.Stat(path, followSymlinks: false) is not { } stat)
        {
            return Found.Missing;
        }

        if (stat.Kind != FileKind.File || stat.Uid != ownUid || (stat.Mode & 0b000_010_010) != 0)
        {
            problem = $"{path} is not a regular file of this user that only this user can write; it was not used and not replaced";
            return Found.Unsafe;
        }

        NoFollowRead read;
        try
        {
            read = files.ReadNoFollow(path, MaxBytes);
        }
        catch (FileNotFoundException)
        {
            return Found.Missing;
        }

        if (read.Kind != FileKind.File || read.Size > MaxBytes || !TryParse(Encoding.UTF8.GetString(read.Bytes), out bootId, out segments))
        {
            problem = $"{path} is not a boot anchor this version can read; it was not used and not replaced";
            return Found.Unsafe;
        }

        return Found.Usable;
    }
}
