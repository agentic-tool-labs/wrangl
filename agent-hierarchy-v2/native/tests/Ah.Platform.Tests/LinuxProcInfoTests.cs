using System.Diagnostics;
using Ah.Core.Time;

namespace Ah.Platform.Tests;

/// <summary>The Linux kernel reader: the stat-line parse as a pure function, and the real reader where the machine is Linux.</summary>
public sealed class LinuxProcInfoTests
{
    // Fields 3 to 22 after the name: state, parent 642, then the start tick 54842 as the twentieth.
    private const string Tail = "S 642 1 1 0 -1 4194304 485 0 0 0 1 0 0 0 20 0 1 0 54842 295899136 1055";

    [Theory]
    [InlineData("643 (sleep) " + Tail)]
    [InlineData("643 (tmux: server) " + Tail)]
    [InlineData("643 (a) (b) R 1) " + Tail)]
    [InlineData("643 (x) R 1 1 1 0 -1 4194304 0 0 0 0 0 0 0 0 20 0 1 0 7 7 7) " + Tail)]
    [InlineData("643 (sleep) " + Tail + "\n")]
    public void TheParentAndStartTickAreCountedAfterTheLastParenthesis(string line)
    {
        Assert.True(LinuxProcInfo.TryParseStat(line, out var parent, out var tick));
        Assert.Equal(642, parent);
        Assert.Equal(54842, tick);
    }

    [Theory]
    [InlineData("")]
    [InlineData("643 sleep S 642 1 1")]
    [InlineData("643 (sleep) S 642 1 1 0 -1 4194304 485 0 0 0 1 0 0 0 20 0 1 0")]
    [InlineData("643 (sleep) S x42 1 1 0 -1 4194304 485 0 0 0 1 0 0 0 20 0 1 0 54842 1 1")]
    [InlineData("643 (sleep) S 642 1 1 0 -1 4194304 485 0 0 0 1 0 0 0 20 0 1 0 -54842 1 1")]
    [InlineData("643 (sleep) S 642 1 1 0 -1 4194304 485 0 0 0 1 0 0 0 20 0 1 0 5484x 1 1")]
    public void ALineThatIsShortOrNotNumbersIsRefused(string line)
    {
        Assert.False(LinuxProcInfo.TryParseStat(line, out _, out _));
    }

    [Theory]
    [InlineData("1282.99 5000.12\n", 128299)]
    [InlineData("7 1\n", 700)]
    [InlineData("0.5 1\n", 50)]
    public void UptimeIsReadInTicks(string uptime, long ticks)
    {
        Assert.Equal(ticks, LinuxProcInfo.ParseUptimeTicks(uptime, 100));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x.1")]
    [InlineData("1.x")]
    [InlineData("-1.0")]
    [InlineData("1.2.3")]
    public void UptimeThatIsNotANumberIsRefused(string uptime)
    {
        Assert.Null(LinuxProcInfo.ParseUptimeTicks(uptime, 100));
    }

    [Fact]
    public void ARowsParentAndStartComeFromTheKernelAndAGoneProcessIsDropped()
    {
        var rows = new Dictionary<int, ProcessTable.Row>(ProcessTable.RowsOf(
            "  100     1 ttys001  Sat Oct  7 12:12:54 2026 keep me\n  200   100 ttys002  Sat Oct  7 12:12:55 2026 gone\n"));

        static bool Answer(int pid, out int parent, out string start)
        {
            parent = 7;
            start = "Mon Nov  2 01:02:03 2026";
            return pid == 100;
        }

        // With no usable anchor there is no reading at all: "cannot say", not an empty list of processes.
        Assert.Null(ProcessTable.WithKernelStarts(rows, anchorUsable: false, Answer));

        var kept = ProcessTable.WithKernelStarts(rows, anchorUsable: true, Answer);
        Assert.NotNull(kept);
        var row = Assert.Single(kept).Value;
        Assert.Equal(7, row.Parent);
        Assert.Equal("Mon Nov  2 01:02:03 2026", row.Start);
        Assert.Equal("ttys001", row.Tty);
        Assert.Equal("keep me", row.Command);
    }

    private static ProcessTable TableWhoseRowsBecome(Func<Dictionary<int, ProcessTable.Row>, Dictionary<int, ProcessTable.Row>?> kernelRows)
    {
        var runner = new Ah.TestKit.FakeProcessRunner
        {
            Result = _ => Ah.TestKit.FakeProcessRunner.Exited(0, "  100     1   100 Sat Oct  7 12:12:54 2026 parent\n  200   100   100 Sat Oct  7 12:12:55 2026 child\n"),
        };
        return new ProcessTable(runner, kernelRows: kernelRows);
    }

    [Fact]
    public void WithNoStartToTellEveryProcessIsCannotSayNotAbsent()
    {
        var table = TableWhoseRowsBecome(static _ => null);
        Assert.Null(table.All());
    }

    [Fact]
    public void WithNoStartToTellDescendantsAreCannotSayNotNone()
    {
        var table = TableWhoseRowsBecome(static _ => null);
        Assert.Null(table.Descendants(100));
    }

    [Fact]
    public void WithNoStartToTellAGroupIsCannotSayNotEmpty()
    {
        var table = TableWhoseRowsBecome(static _ => null);
        Assert.Null(table.InGroup(100));
    }

    [Fact]
    public void WithStartsToldTheSameReadingListsItsProcesses()
    {
        var table = TableWhoseRowsBecome(static rows => rows);
        Assert.Equal(2, table.All()!.Count);
        Assert.Equal(200, Assert.Single(table.Descendants(100)!).Pid);
        Assert.Equal(2, table.InGroup(100)!.Count);
    }

    [Fact]
    public void OnLinuxThisProcessHasItsRealParentAndAStartBetweenBootAndNow()
    {
        if (!LinuxProcInfo.Supported)
        {
            return;
        }

        var me = Environment.ProcessId;
        var anchor = LinuxProcInfo.ReadAnchor(out var problem);
        Assert.True(anchor is not null, problem);
        Assert.True(LinuxProcInfo.TryLookup(me, anchor, out var parent, out var start));
        Assert.False(LinuxProcInfo.TryLookup(me, null, out _, out _));
        Assert.Equal(int.Parse(File.ReadAllText("/proc/self/status").Split('\n').First(static l => l.StartsWith("PPid:", StringComparison.Ordinal))[5..].Trim(), System.Globalization.CultureInfo.InvariantCulture), parent);

        Assert.True(ProcessStart.TryParseUtc(start, out var started));
        var boot = BootTime.Read(PlatformModule.CreateProcessRunner());
        Assert.NotNull(boot);
        Assert.InRange(started, boot.Value, DateTimeOffset.UtcNow.AddSeconds(1));

        Assert.True(LinuxProcInfo.TryLookup(me, LinuxProcInfo.ReadAnchor(out _), out _, out var again));
        Assert.Equal(start, again);
        Assert.Equal(start, PlatformModule.CreateProcessTable(PlatformModule.CreateProcessRunner()).StartTime(me));
    }

    [Fact]
    public void OnLinuxAProcessThatWasReapedIsNotAnswered()
    {
        if (!LinuxProcInfo.Supported)
        {
            return;
        }

        using var child = Process.Start(new ProcessStartInfo("sleep", "30") { UseShellExecute = false })!;
        var pid = child.Id;
        var anchor = LinuxProcInfo.ReadAnchor(out _);
        Assert.True(LinuxProcInfo.TryLookup(pid, anchor, out var parent, out _));
        Assert.Equal(Environment.ProcessId, parent);

        child.Kill();
        child.WaitForExit();

        Assert.False(LinuxProcInfo.TryLookup(pid, anchor, out _, out _));
        Assert.Null(PlatformModule.CreateProcessTable(PlatformModule.CreateProcessRunner()).StartTime(pid));
    }

    [Fact]
    public void OnLinuxTheAncestorsEndAtInitAndNoParentIsYoungerThanItsChild()
    {
        if (!LinuxProcInfo.Supported)
        {
            return;
        }

        var table = PlatformModule.CreateProcessTable(PlatformModule.CreateProcessRunner());
        var chain = table.Ancestors(Environment.ProcessId);
        Assert.NotNull(chain);
        Assert.Equal(1, chain[^1]);

        Assert.True(LinuxProcInfo.TryLookupTick(Environment.ProcessId, out _, out var childTick));
        foreach (var ancestor in chain)
        {
            Assert.True(LinuxProcInfo.TryLookupTick(ancestor, out _, out var tick));
            Assert.True(tick <= childTick, $"pid {ancestor} started at tick {tick}, after its child at {childTick}");
            childTick = tick;
        }
    }

    [Fact]
    public void OnLinuxEverySnapshotRowHasTheStartTheReaderGives()
    {
        if (!LinuxProcInfo.Supported)
        {
            return;
        }

        var table = PlatformModule.CreateProcessTable(PlatformModule.CreateProcessRunner());
        var all = table.All();
        Assert.NotNull(all);
        Assert.Contains(all, static node => node.Pid == Environment.ProcessId);
        foreach (var node in all)
        {
            if (table.StartTime(node.Pid) is { } start && node.Pid > 1)
            {
                Assert.True(ProcessStart.TryParseUtc(start, out var started));
                Assert.Equal(started, node.Started);
            }
        }
    }
}
