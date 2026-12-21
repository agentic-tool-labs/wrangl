namespace Ah.Watch.Tests;

/// <summary>Whether a team with no members reads running, which is what the Herdr panel lists and counts (b724).</summary>
public sealed partial class TreeLanesTests
{
    /// <summary>A team whose record names the session "so" (pid 50, alive) and holds no member; a stranger's pid 77 is seen, so an absent pid proves death.</summary>
    private static TreeReader ChiefAlone()
    {
        var reader = Truth();
        reader.Teams[TeamPath] = Doc("so").Replace("\"pid\":1,\"pid_start\":\"o1\"", "\"pid\":50,\"pid_start\":\"ps-50\"", StringComparison.Ordinal);
        reader.Registrations.Clear();
        reader.Registrations["so"] = (Reg("so", "orchestrator@default", 50, "2026-06-01T10:00:30Z"), [TeamPath]);
        reader.Registrations["s-ref"] = (Reg("s-ref", "stranger", 77, "2026-06-01T10:08:00Z"), []);
        reader.LivePids.AddRange([50, 77]);
        return reader;
    }

    private static bool RunningOf(TreeReader reader)
    {
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;
        return Summary(model).Member("running")!.Value.AsBool();
    }

    [Fact]
    public void ALiveOrchestratorWithNoMembersIsRunning() => Assert.True(RunningOf(ChiefAlone()));

    [Fact]
    public void ADeadSessionsNewerOrchestratorRegistrationDoesNotHideTheTeamOfALiveOne()
    {
        var reader = ChiefAlone();
        reader.Registrations["s-old"] = (Reg("s-old", "orchestrator@default", 60, "2026-06-01T10:30:00Z"), [TeamPath]);

        Assert.True(RunningOf(reader));
    }

    [Fact]
    public void NegativeADeadOrchestratorWithNoMembersIsNotRunning()
    {
        var reader = ChiefAlone();
        _ = reader.LivePids.Remove(50);

        Assert.False(RunningOf(reader));
    }

    /// <summary>b837: the recorded Orchestrator holds no registration and a dead session's is left: its recorded process decides. Negative: that process is dead too.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeadSessionsRegistrationAloneLeavesTheRecordedProcessToDecide(bool alive)
    {
        var reader = ChiefAlone();
        _ = reader.Registrations.Remove("so");
        reader.Registrations["s-old"] = (Reg("s-old", "orchestrator@default", 60, "2026-06-01T10:30:00Z"), [TeamPath]);
        // the recorded pid stays listed when its process is gone, as a session's pid row does
        reader.PeerRows.Add("{\"member\":\"x\",\"status\":\"up\",\"pid\":50,\"at\":\"2026-06-01T10:00:30Z\"}");
        if (!alive)
        {
            _ = reader.LivePids.Remove(50);
        }

        Assert.Equal(alive, RunningOf(reader));
    }

    /// <summary>After a <c>/clear</c> the record can still name the old session: the same process's newer registration stands, and another process's does not.</summary>
    [Theory]
    [InlineData(50, "s-new")]
    [InlineData(60, "so")]
    public void ANewerRegistrationStandsForTheOrchestratorOnlyWhenItIsOfTheRecordedProcess(int pid, string expected)
    {
        var reader = ChiefAlone();
        reader.Registrations["s-new"] = (Reg("s-new", "orchestrator@default", pid, "2026-06-01T10:30:00Z"), [TeamPath]);
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;

        var registration = Ah.Watch.Model.TreeData.RegistrationOf(model.Records, Ah.Watch.Model.TreeData.Teams(model.Records).Single(), Ah.Watch.Model.TreeIds.Orchestrator);
        Assert.Equal(expected, Text(registration!.Value, "session_id"));
    }
}
