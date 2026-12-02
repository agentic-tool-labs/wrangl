namespace Ah.Cli.Tests;

/// <summary>A process table for the stop and quit tests.</summary>
public sealed partial class RosterTeamVerbTests
{
    /// <summary>A table that knows no process: nothing is an ancestor, nothing has a start, so the stop finds no job to signal.</summary>
    private sealed class NoAncestry : Ah.Abstractions.IProcessTable
    {
        public IReadOnlyList<int>? Ancestors(int pid) => null;

        public bool? HasAncestor(int pid, int candidate) => null;

        public string? StartTime(long pid) => null;

        public IReadOnlyList<Ah.Abstractions.ProcessNode>? Descendants(int pid) => [];
    }

    // ah2-963: a stop that could not list what is below a job it stopped is not a clean stop: exit 4, the row and `next` say so.
    // With the tree read ("nothing below it") the same stop exits 0 and says nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmergencyStopExitsFourAndSaysSoOnlyWhenAStoppedJobsDescendantsCouldNotBeListed(bool listed)
    {
        // no live member: the stop has no session to signal, so its exit code rests on the job alone
        ArrangeQuit(live: false);
        _ = PutJobRow("j-mine", Impl, background: true, JobPid);
        var alive = new HashSet<int> { JobPid };
        var signals = new List<(int Pid, int Signal)>();
        _callers = new RecordingCallers
        {
            ProcessTable = new JobTable(alive, listed),
            Signal = (pid, signal) =>
            {
                signals.Add((pid, signal));
                _ = alive.Remove(pid);
                return true;
            },
        };

        var (code, stdout, stderr) = Roster(["stop", "--now", "--confirm", "--grace", "0", "--team", "proj"]);

        Assert.True(code == (listed ? 0 : 4), $"exit {code}: {stdout}{stderr}");
        var result = Ah.Core.Json.JsonText.Parse(stdout);
        var stopped = Assert.Single(result.Member("jobs_stopped")!.Value.AsArray());
        Assert.Equal([(JobPid, 15)], signals);
        Assert.Empty(result.Member("job_survivors")!.Value.AsArray());
        var next = result.Member("next")!.Value.AsString();
        if (listed)
        {
            Assert.Null(stopped.Member("descendants_listed"));
            Assert.StartsWith("Tell the user.", next, StringComparison.Ordinal);
        }
        else
        {
            Assert.False(stopped.Member("descendants_listed")!.Value.AsBool());
            Assert.StartsWith($"The processes below job pid {JobPid} could not be listed and may still be running. Tell the user.", next, StringComparison.Ordinal);
        }
    }
}
