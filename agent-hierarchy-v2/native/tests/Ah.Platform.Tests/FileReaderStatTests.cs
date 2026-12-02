using System.Diagnostics;
using System.Globalization;
using Ah.Abstractions;

namespace Ah.Platform.Tests;

/// <summary>
/// The real <see cref="FileReader"/> against the system's own <c>stat</c> tool: this is the check of the hand-declared
/// layouts. On a supported platform a missing tool fails the test; on any other the refusal is what is asserted.
/// </summary>
public sealed class FileReaderStatTests : IDisposable
{
    private static readonly byte[] Content = "hello stat"u8.ToArray();

    private readonly DateTime _start = DateTime.UtcNow;
    private readonly string _root = Directory.CreateTempSubdirectory("filestat-").FullName;
    private readonly FileReader _reader = new();
    private readonly string _file;
    private readonly string _directory;
    private readonly string _link;

    public FileReaderStatTests()
    {
        _file = Path.Join(_root, "file");
        _directory = Path.Join(_root, "dir");
        _link = Path.Join(_root, "link");
        File.WriteAllBytes(_file, Content);
        File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        _ = Directory.CreateDirectory(_directory);
        _ = File.CreateSymbolicLink(_link, _file);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void StatAgreesWithTheSystem()
    {
        if (!FileReader.StatSupportedHere)
        {
            _ = Assert.Throws<PlatformNotSupportedException>(() => _reader.Stat(_file));
            return;
        }

        var uid = PlatformModule.CurrentUid();
        var file = _reader.Stat(_file)!.Value;
        var (fileInode, fileMtime) = SystemStat(_file, follow: false);
        Assert.Equal(FileKind.File, file.Kind);
        Assert.Equal(Content.Length, file.Size);
        Assert.Equal(0b110_100_000u, file.Mode & 0x1FF);
        Assert.Equal(uid, file.Uid);
        Assert.Equal(fileInode, file.Inode);
        Assert.Equal(fileMtime, file.MtimeNs / 1_000_000_000L);
        Assert.InRange(file.MtimeNs / 100, (File.GetLastWriteTimeUtc(_file) - DateTime.UnixEpoch).Ticks - 1, (File.GetLastWriteTimeUtc(_file) - DateTime.UnixEpoch).Ticks + 1);

        // One second of allowance below the start, for a file-system clock coarser than this process's.
        var startNs = ((_start - DateTime.UnixEpoch).Ticks * 100) - 1_000_000_000L;
        var endNs = (DateTime.UtcNow - DateTime.UnixEpoch).Ticks * 100;
        Assert.InRange(file.CtimeNs, startNs, endNs);

        var directory = _reader.Stat(_directory)!.Value;
        Assert.Equal(FileKind.Directory, directory.Kind);
        Assert.Equal(SystemStat(_directory, follow: false).Inode, directory.Inode);
        Assert.Equal(uid, directory.Uid);
        Assert.Equal(file.Device, directory.Device);

        var link = _reader.Stat(_link, followSymlinks: false)!.Value;
        Assert.Equal(FileKind.Symlink, link.Kind);
        Assert.Equal(SystemStat(_link, follow: false).Inode, link.Inode);
        Assert.NotEqual(file.Inode, link.Inode);
        Assert.Equal(file, _reader.Stat(_link));
        Assert.Equal(SystemStat(_link, follow: true).Inode, file.Inode);

        Assert.Null(_reader.Stat(Path.Join(_root, "missing")));
        Assert.Null(_reader.Stat(Path.Join(_file, "below-a-file")));
    }

    [Fact]
    public void ReadNoFollowRefusesALinkInTheLastPartOnly()
    {
        if (!FileReader.StatSupportedHere)
        {
            _ = Assert.Throws<PlatformNotSupportedException>(() => _reader.ReadNoFollow(_file, 64));
            return;
        }

        var link = _reader.ReadNoFollow(_link, 64);
        Assert.Equal(FileKind.Symlink, link.Kind);
        Assert.Empty(link.Bytes);

        var file = _reader.ReadNoFollow(_file, 64);
        Assert.Equal(FileKind.File, file.Kind);
        Assert.Equal(Content.Length, file.Size);
        Assert.Equal(Content, file.Bytes);

        Assert.Equal(FileKind.Directory, _reader.ReadNoFollow(_directory, 64).Kind);

        // A link in a parent part of the path is followed, as before.
        File.WriteAllBytes(Path.Join(_directory, "inner"), Content);
        var linkedDirectory = Path.Join(_root, "dirlink");
        _ = Directory.CreateSymbolicLink(linkedDirectory, _directory);
        Assert.Equal(Content, _reader.ReadNoFollow(Path.Join(linkedDirectory, "inner"), 64).Bytes);

        _ = Assert.Throws<FileNotFoundException>(() => _reader.ReadNoFollow(Path.Join(_root, "missing"), 64));
    }

    [Theory]
    [InlineData(0x1u)]
    [InlineData(0x2u)]
    [InlineData(0x8u)]
    [InlineData(0x40u)]
    [InlineData(0x80u)]
    [InlineData(0x100u)]
    [InlineData(0x200u)]
    public void AStatxReplyWithoutARequiredFieldIsRefused(uint field)
    {
        var e = Assert.Throws<IOException>(() => FileReader.RequireStatxFields(0x7ffu & ~field, "/some/path"));
        Assert.Contains("/some/path", e.Message, StringComparison.Ordinal);
        Assert.Contains($"0x{field:x}", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AStatxReplyWithEveryRequiredFieldPasses()
    {
        FileReader.RequireStatxFields(0x3CB, "/some/path");
        FileReader.RequireStatxFields(0x17ff, "/some/path");
    }

    [Fact]
    public void AReaderToldItIsNotSupportedRefuses()
    {
        var reader = new FileReader(statSupported: false);
        _ = Assert.Throws<PlatformNotSupportedException>(() => reader.Stat(_file));
        _ = Assert.Throws<PlatformNotSupportedException>(() => reader.ReadNoFollow(_file, 64));
    }

    /// <summary>Inode and modification time in seconds, as the system's <c>stat</c> tool prints them.</summary>
    private static (ulong Inode, long MtimeSeconds) SystemStat(string path, bool follow)
    {
        var arguments = OperatingSystem.IsMacOS() ? new List<string> { "-f", "%i %m" } : ["-c", "%i %Y"];
        if (follow)
        {
            arguments.Add("-L");
        }

        arguments.Add(path);
        var words = Run(OperatingSystem.IsMacOS() ? "/usr/bin/stat" : "stat", [.. arguments]).Split(' ');
        return (ulong.Parse(words[0], CultureInfo.InvariantCulture), long.Parse(words[1], CultureInfo.InvariantCulture));
    }

    private static string Run(string tool, params string[] arguments)
    {
        var info = new ProcessStartInfo(tool) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var text = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return text;
    }
}
