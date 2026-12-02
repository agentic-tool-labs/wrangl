using System.Text;
using Ah.Abstractions;
using Ah.Core.Time;

namespace Ah.Platform.Tests;

/// <summary>
/// The boot anchor with every input supplied: the boot id, the live boot instant, the current tick and the file's path. Nothing
/// here reads the machine's clock or writes outside its own temporary directory.
/// </summary>
public sealed class BootAnchorTests : IDisposable
{
    private const string Boot = "66b95de3-22a0-4322-b186-f4be32567fdd";
    private const string OtherBoot = "11111111-22a0-4322-b186-f4be32567fdd";
    private const long X = 1_796_000_000;
    private const long Tps = 100;

    private readonly string _root = Directory.CreateTempSubdirectory("anchor-").FullName;
    private readonly string _path;
    private readonly FileReader _files = new();
    private readonly RawFileWriter _writer = new();
    private readonly ILockProvider _locks = PlatformModule.CreateIo(null).Locks;
    private readonly uint _me = PlatformModule.CurrentUid();

    public BootAnchorTests() => _path = Path.Join(_root, "run", "boot-anchor");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private IReadOnlyList<BootSegment>? Resolve(long live, long tick, string boot = Boot, uint? uid = null) =>
        BootAnchor.Resolve(_path, boot, live, tick, uid ?? _me, _files, _writer, _locks, out _);

    private static string Text(IReadOnlyList<BootSegment> segments, long tick) =>
        NativeProcInfo.StartText(DateTimeOffset.FromUnixTimeSeconds(BootAnchor.StartSeconds(segments, tick, Tps)).UtcDateTime);

    [Fact]
    public void WithNoFileTheAnchorIsOneSegmentAndStaysThat()
    {
        var first = Resolve(X, 1000);
        Assert.Equal([new BootSegment(0, X)], first);
        Assert.Equal(first, Resolve(X, 2000));
        Assert.Equal($"ah-boot-anchor 1\nboot {Boot}\n0 {X}\n", File.ReadAllText(_path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_path));
    }

    [Fact]
    public void AClockStepAddsASegmentAndNoEarlierStartMoves()
    {
        var before = Resolve(X, 1000)!;
        var oldStart = Text(before, 400_000);

        var stepped = Resolve(X + 7200, 500_000)!;
        Assert.Equal([new BootSegment(0, X), new BootSegment(500_000, X + 7200)], stepped);
        Assert.Equal(oldStart, Text(stepped, 400_000));
        Assert.Equal(X + 4000, BootAnchor.StartSeconds(stepped, 400_000, Tps));
        Assert.Equal(X + 7200 + 6000, BootAnchor.StartSeconds(stepped, 600_000, Tps));
        Assert.Equal(X + 7200 + 5000, BootAnchor.StartSeconds(stepped, 500_000, Tps));
        Assert.Equal(X + 4999, BootAnchor.StartSeconds(stepped, 499_999, Tps));

        // A second step, backwards this time: a third segment, and the earlier answers stay.
        var again = Resolve(X + 7000, 700_000)!;
        Assert.Equal(3, again.Count);
        Assert.Equal(new BootSegment(700_000, X + 7000), again[2]);
        Assert.Equal(oldStart, Text(again, 400_000));
        Assert.Equal(X + 7200 + 6000, BootAnchor.StartSeconds(again, 600_000, Tps));
        Assert.Equal(X + 7000 + 8000, BootAnchor.StartSeconds(again, 800_000, Tps));

        // The boot instant is the first segment's, so nothing computed from the anchor was recorded before boot.
        var bootTime = DateTimeOffset.FromUnixTimeSeconds(again[0].Instant);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(X), bootTime);
        Assert.False(LivenessRules.RecordedBeforeBoot(Text(again, 400_000), null, bootTime));
        Assert.False(LivenessRules.RecordedBeforeBoot(Text(again, 600_000), null, bootTime));

        // A send stamped by the clock just before the tick-600000 process started is not after that process's start.
        var sent = X + 7200 + 6000 - 1;
        Assert.True(BootAnchor.StartSeconds(again, 600_000, Tps) >= sent);
    }

    [Fact]
    public void AFileFromAnotherBootIsReplaced()
    {
        _ = Resolve(X, 1000, OtherBoot);
        _ = Resolve(X + 50, 2000, OtherBoot);

        Assert.Equal([new BootSegment(0, X + 900)], Resolve(X + 900, 300));
        Assert.Equal($"ah-boot-anchor 1\nboot {Boot}\n0 {X + 900}\n", File.ReadAllText(_path));
    }

    [Fact]
    public void AFileOfAnotherUserIsNotUsedAndNotReplaced()
    {
        _ = Resolve(X, 1000);
        var bytes = File.ReadAllBytes(_path);

        Assert.Null(BootAnchor.Resolve(_path, Boot, X, 1000, _me + 1, _files, _writer, _locks, out var problem));
        Assert.NotNull(problem);
        Assert.Null(Resolve(X + 7200, 5000, uid: _me + 1));
        Assert.Equal(bytes, File.ReadAllBytes(_path));
    }

    [Theory]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherWrite)]
    public void AFileOthersCanWriteIsNotUsedAndNotReplaced(UnixFileMode extra)
    {
        _ = Resolve(X, 1000);
        var bytes = File.ReadAllBytes(_path);
        File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite | extra);

        Assert.Null(Resolve(X, 1000));
        Assert.Null(Resolve(X + 7200, 5000));
        Assert.Null(Resolve(X, 1000, OtherBoot));
        Assert.Equal(bytes, File.ReadAllBytes(_path));
    }

    [Fact]
    public void ASymbolicLinkIsNotFollowedAndNotReplaced()
    {
        _ = Resolve(X, 1000);
        var real = Path.Join(_root, "real");
        File.Move(_path, real);
        var bytes = File.ReadAllBytes(real);
        _ = File.CreateSymbolicLink(_path, real);

        Assert.Null(Resolve(X, 1000));
        Assert.Null(Resolve(X + 7200, 5000));
        Assert.NotNull(new FileInfo(_path).LinkTarget);
        Assert.Equal(bytes, File.ReadAllBytes(real));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ah-boot-anchor 2\nboot 66b95de3\n0 5\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n0 5")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n1 5\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n0 5\n0 6\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n0 5\n9 6\n4 7\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n0 -5\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n0 5 6\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n0  5\n")]
    [InlineData("ah-boot-anchor 1\nboot ../x\n0 5\n")]
    [InlineData("ah-boot-anchor 1\nboot 66b95de3\n0 5\n\n")]
    public void AMalformedFileIsNotUsedAndNotReplaced(string content)
    {
        Assert.False(BootAnchor.TryParse(content, out _, out _));

        _ = Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, content);
        File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        Assert.Null(Resolve(X, 1000));
        Assert.Equal(content, File.ReadAllText(_path));
    }

    [Fact]
    public void AWellFormedFileParsesToWhatWasWritten()
    {
        IReadOnlyList<BootSegment> written = [new(0, X), new(500_000, X + 7200)];
        Assert.True(BootAnchor.TryParse(Encoding.UTF8.GetString(BootAnchor.Encode(Boot, written)), out var boot, out var read));
        Assert.Equal(Boot, boot);
        Assert.Equal(written, read);
    }

    [Fact]
    public void TwoAppendersAtOnceAddOneSegment()
    {
        _ = Resolve(X, 1000);
        using var start = new ManualResetEventSlim();
        var results = new IReadOnlyList<BootSegment>?[8];
        var threads = Enumerable.Range(0, results.Length).Select(i => new Thread(() =>
        {
            start.Wait();
            results[i] = Resolve(X + 7200, 500_000 + i);
        })).ToList();
        threads.ForEach(static t => t.Start());
        start.Set();
        threads.ForEach(static t => t.Join());

        Assert.All(results, Assert.NotNull);
        Assert.True(BootAnchor.TryParse(File.ReadAllText(_path), out _, out var onDisk));
        Assert.Equal(2, onDisk.Count);
        Assert.All(results, r => Assert.Equal(onDisk, r));
    }

    [Fact]
    public void WithoutABootIdOrAnInstantThereIsNoAnchor()
    {
        Assert.Null(Resolve(X, 1000, boot: ""));
        Assert.Null(Resolve(X, 1000, boot: "not a boot id"));
        Assert.Null(Resolve(0, 1000));
        Assert.Null(Resolve(X, -1));
        Assert.False(File.Exists(_path));
    }
}
