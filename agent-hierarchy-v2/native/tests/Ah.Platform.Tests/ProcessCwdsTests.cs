using System.Text;
using Ah.Abstractions;

namespace Ah.Platform.Tests;

/// <summary>Every process's working directory, read from one <c>lsof -d cwd -Fn</c>; null only when it cannot tell.</summary>
public sealed class ProcessCwdsTests
{
    private const string Lsof = "/usr/sbin/lsof";

    private sealed class Runner(int? exit, string stdout, bool timedOut = false) : IProcessRunner
    {
        public ProcessResult Run(ProcessRequest request) =>
            new(exit, timedOut ? 9 : null, timedOut, false, Encoding.UTF8.GetBytes(stdout), default);
    }

    private static IReadOnlyList<ProcessCwd>? Read(int? exit, string stdout, bool timedOut = false, string? lsof = Lsof) =>
        ProcessTable.LsofCwds(new Runner(exit, stdout, timedOut), lsof, TimeSpan.FromSeconds(5));

    [Fact]
    public void TwoRecordsParseToTwoPairs()
    {
        Assert.Equal([new ProcessCwd(12, "/a"), new ProcessCwd(34, "/b c")], Read(0, "p12\nfcwd\nn/a\np34\nfcwd\nn/b c\n"));
    }

    [Fact]
    public void AFailedRunThatListedRecordsGivesThem()
    {
        Assert.Equal([new ProcessCwd(12, "/a")], Read(1, "p12\nfcwd\nn/a\n"));
    }

    [Fact]
    public void AFailedRunWithNoRecordsATimeoutOrAMissingBinaryCannotTell()
    {
        Assert.Null(Read(1, string.Empty));
        Assert.Null(Read(null, "p12\nfcwd\nn/a\n", timedOut: true));
        Assert.Null(Read(0, "p12\nfcwd\nn/a\n", lsof: null));
    }
}
