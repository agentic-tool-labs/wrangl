using Ah.Core.Time;

namespace Ah.Core.Tests;

/// <summary>The pane and starting rows of the one-liveness-truth table, over the one judge.</summary>
public sealed class LivenessPaneAndStartingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private static LivenessEvidence Registered(
        ProcessObservation observation,
        string? paneWhy = null,
        int? starting = null,
        string observedStart = "2026-11-04T11:00:00Z",
        TimeZoneInfo? zone = null,
        DateTimeOffset? lastLife = null,
        DateTimeOffset? observedAt = null) => new()
    {
        LastLifeAt = lastLife,
        LocalZone = zone ?? TimeZoneInfo.Local,
        Now = Now,
        MaxObservationAge = TimeSpan.FromSeconds(LivenessRules.ObservationAgeSeconds),
        HasRegistration = true,
        RegistrationPid = 100,
        RegistrationStart = "Wed Nov  4 11:00:00 2026",
        Observation = observation,
        ObservedStartUtc = observedStart,
        ObservedAt = observedAt ?? Now,
        ObserverCanSeeReference = true,
        Cmdline = HarnessCmdline.Harness,
        PaneAgentWhy = paneWhy,
        StartingAgeSeconds = starting,
    };

    [Fact]
    public void ARunningPaneAgentRaisesADeadPidToLive()
    {
        Assert.Equal(LivenessVerdict.ProvenDead, LivenessRules.Judge(Registered(ProcessObservation.Absent)).Verdict);
        Assert.Equal((LivenessVerdict.Live, "pane"), LivenessRules.Judge(Registered(ProcessObservation.Absent, "pane")));
    }

    [Fact]
    public void AFutureLastSignOfLifeCountsAsNowSoAGonePidIsProvenDeadAndNegativeAnObservationOlderThanAPastLifeIsStillUnknown()
    {
        // ah2-1282: a registration stamped 80 min ahead by a clock that went back
        Assert.Equal(LivenessVerdict.ProvenDead, LivenessRules.Judge(Registered(ProcessObservation.Absent, lastLife: Now.AddMinutes(80))).Verdict);
        // negative: a sign of life after the observation but not after now still makes that observation stale
        Assert.Equal(
            (LivenessVerdict.Unknown, "no usable observation of its process"),
            LivenessRules.Judge(Registered(ProcessObservation.Absent, lastLife: Now.AddSeconds(-5), observedAt: Now.AddSeconds(-10))));
    }

    [Fact]
    public void AFutureLastSignOfLifeHasAgeZeroForTheClaimAndNegativeAnOldOneLapses()
    {
        Assert.True(LivenessRules.HoldsClaim(LivenessVerdict.Unknown, Now.AddMinutes(80), Now));
        Assert.True(LivenessRules.HoldsClaim(LivenessVerdict.Unknown, Now.AddMinutes(-10), Now));
        Assert.False(LivenessRules.HoldsClaim(LivenessVerdict.Unknown, Now.AddSeconds(-LivenessRules.FreshSeconds), Now));
    }

    [Fact]
    public void NoPaneAgentNeverLowersALiveVerdict() =>
        Assert.Equal(LivenessVerdict.Live, LivenessRules.Judge(Registered(ProcessObservation.Present)).Verdict);

    [Fact]
    public void InsideTheStartingWindowADeadVerdictIsUnknown() =>
        Assert.Equal((LivenessVerdict.Unknown, "starting (spawned 5s ago)"), LivenessRules.Judge(Registered(ProcessObservation.Absent, starting: 5)));

    [Fact]
    public void TheStartingWindowDoesNotLowerALiveVerdict() =>
        Assert.Equal(LivenessVerdict.Live, LivenessRules.Judge(Registered(ProcessObservation.Present, starting: 5)).Verdict);

    [Fact]
    public void OutsideTheStartingWindowTheVerdictStands() =>
        Assert.Equal(LivenessVerdict.ProvenDead, LivenessRules.Judge(Registered(ProcessObservation.Absent, starting: null)).Verdict);

    [Fact]
    public void APaneAgentOutranksTheStartingWindow() =>
        Assert.Equal(LivenessVerdict.Live, LivenessRules.Judge(Registered(ProcessObservation.Absent, "pane", 5)).Verdict);

    [Theory]
    [InlineData(-5)]
    [InlineData(2)]
    [InlineData(0)]
    public void APidReusedTenMinutesLaterIsProvenDeadInEveryZone(int offsetHours)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone($"test{offsetHours}", TimeSpan.FromHours(offsetHours), "test", "test");
        var reused = Registered(ProcessObservation.Present, observedStart: "Wed Nov  4 11:10:00 2026", zone: zone);
        Assert.Equal(
            (LivenessVerdict.ProvenDead, "its pid now belongs to another process (its start time differs)"),
            LivenessRules.Judge(reused));
    }

    [Theory]
    [InlineData("working", "claude", true)]
    [InlineData("blocked", null, true)]
    [InlineData("idle", "codex", true)]
    [InlineData("done", "claude", true)]
    [InlineData("idle", "shell", false)]
    [InlineData("working", "SHELL", false)]
    [InlineData("unknown", "claude", false)]
    [InlineData(null, "claude", false)]
    public void APaneShowsAnAgentOnlyWithARunningStatusAndNotAShell(string? status, string? type, bool shows) =>
        Assert.Equal(shows, LivenessRules.PaneShowsAgent(status, type));

    [Fact]
    public void SettleIsTheSameStepForACallerThatHoldsAVerdict()
    {
        Assert.Equal((LivenessVerdict.ProvenDead, "held"), LivenessRules.Settle((LivenessVerdict.ProvenDead, "held"), null, null));
        Assert.Equal((LivenessVerdict.Live, "pane"), LivenessRules.Settle((LivenessVerdict.ProvenDead, "held"), "pane", null));
        Assert.Equal((LivenessVerdict.Unknown, "starting (spawned 9s ago)"), LivenessRules.Settle((LivenessVerdict.Unknown, "held"), null, 9));
    }
}
