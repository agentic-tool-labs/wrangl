using Ah.Watch.Model;

namespace Ah.Watch.Tests;

/// <summary>team-summary serves each member's state from the same readings its counts come from.</summary>
public sealed partial class TreeLanesTests
{
    private static string MemberId(ReadModel model, string member) => TreeIds.Member(TreeData.Teams(model.Records).Single().Dir, "default", member);

    private static TreeReader FiveStates()
    {
        var reader = Truth();
        reader.Teams[TeamPath] = Doc("so", "dev", "qa", "blk", "gn");
        reader.Registrations["s-blk"] = (Reg("s-blk", "blk", 43, "2026-06-01T10:06:00Z"), [TeamPath]);
        reader.Registrations["s-gn"] = (Reg("s-gn", "gn", 44, "2026-06-01T10:07:00Z"), [TeamPath]);
        reader.LivePids.AddRange([1, 42, 43]);
        reader.Activities["s-dev"] = Act("working");
        reader.Activities["so"] = Act("idle");
        reader.Activities["s-blk"] = Act("blocked");
        reader.Activities["s-gn"] = Act("working");
        return reader;
    }

    [Fact]
    public void TheSummaryServesEveryMembersStateAndItsCountsAgreeWithThem()
    {
        var (model, _) = SeededWithActivity(FiveStates());
        using var owner = model;

        var body = Summary(model);
        var states = body.Member("member_states")!.Value;
        Assert.Equal("working", Text(states.Member(MemberId(model, "dev"))!.Value, "state"));
        Assert.Equal("idle", Text(states.Member(MemberId(model, TreeIds.Orchestrator))!.Value, "state"));
        Assert.Equal("blocked", Text(states.Member(MemberId(model, "blk"))!.Value, "state"));
        Assert.Equal("gone", Text(states.Member(MemberId(model, "gn"))!.Value, "state"));
        Assert.Equal("idle", Text(states.Member(MemberId(model, "qa"))!.Value, "state")); // ah2-242 C1: no activity record
        var served = states.AsObject().Keys.Select(k => Text(states.Member(k)!.Value, "state")).ToList();
        Assert.Equal(5, served.Count);
        Assert.Equal(Num(body, "working"), served.Count(static s => s == "working"));
        Assert.Equal(Num(body, "blocked"), served.Count(static s => s == "blocked"));
        Assert.Equal(Num(body, "members"), served.Count(static s => s != "gone"));
    }

    // ah2-62: an open turn is served for a live Orchestrator only, beside a state that stays as the activity says.
    [Fact]
    public void TheSummaryServesTheOrchestratorsOpenTurnWhileItIsLive()
    {
        var reader = FiveStates();
        reader.Activities["so"] = Act("idle").Replace("{\"activity\"", "{\"turn_open\":true,\"activity\"", StringComparison.Ordinal);
        reader.Activities["s-dev"] = Act("idle").Replace("{\"activity\"", "{\"turn_open\":true,\"activity\"", StringComparison.Ordinal);
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;

        var body = Summary(model);
        var states = body.Member("member_states")!.Value;
        var orchestrator = states.Member(MemberId(model, TreeIds.Orchestrator))!.Value;
        Assert.True(orchestrator.Member("turn_open")!.Value.AsBool());
        Assert.Equal("idle", Text(orchestrator, "state"));
        Assert.Null(states.Member(MemberId(model, "dev"))!.Value.Member("turn_open"));
        Assert.Equal(0, Num(body, "working"));
    }

    [Fact]
    public void NegativeADeadOrchestratorsOpenTurnIsNotServed()
    {
        var reader = FiveStates();
        reader.Activities["so"] = Act("idle").Replace("{\"activity\"", "{\"turn_open\":true,\"activity\"", StringComparison.Ordinal);
        _ = reader.LivePids.Remove(1);
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;

        var orchestrator = Summary(model).Member("member_states")!.Value.Member(MemberId(model, TreeIds.Orchestrator))!.Value;
        Assert.Equal("gone", Text(orchestrator, "state"));
        Assert.Null(orchestrator.Member("turn_open"));
    }

    // ah2-749: on duty the Orchestrator's row serves the chief's own (chief@) registration, the deputy's row the deputy's; off duty unchanged.
    private static string? PaneOf(TreeReader reader, string member)
    {
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;
        return Summary(model).Member("member_states")!.Value.Member(MemberId(model, member))!.Value.Member("pane_id") is { IsText: true } p ? p.AsString() : null;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEndedRegistrationWithItsPidAliveReadsNotLiveAndNegativeANotEndedOneReadsLive(bool ended)
    {
        // adr-96 (ah2-1282): a closed session is never live in the tree, so no pane is served for it
        var reader = Truth();
        reader.LivePids.AddRange([1, 42]);
        if (ended)
        {
            reader.Registrations["s-dev"] = (Reg("s-dev", "dev@default", 42, "2026-06-01T10:05:00Z").Replace("\"addresses\":[", "\"ended\":true,\"addresses\":[", StringComparison.Ordinal), [TeamPath]);
        }

        var (model, _) = SeededWithActivity(reader);
        using var owner = model;

        var dev = SummaryData.Members(model.Records, TreeData.Teams(model.Records).Single(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Single(static m => m.Member == "dev");
        Assert.Equal(ended ? Ah.Core.Time.LivenessVerdict.Unknown : Ah.Core.Time.LivenessVerdict.Live, dev.Verdict);
    }

    private static TreeReader ChiefAndDeputy(bool onDuty, bool chiefRegistered = true)
    {
        var reader = FiveStates();
        reader.Teams[TeamPath] = reader.Teams[TeamPath].Replace("\"members\":[", "\"duty\":{\"deputy\":\"" + (onDuty ? "dev" : "nobody") + "\"},\"members\":[", StringComparison.Ordinal);
        // the deputy holds orchestrator@ and its member box, newer than the chief's registration
        reader.Registrations["s-dev"] = (Reg("s-dev", "dev@default", 42, "2026-06-01T10:05:00Z").Replace("\"addresses\":[", "\"pane_id\":\"p-deputy\",\"addresses\":[\"orchestrator@default\",", StringComparison.Ordinal), [TeamPath]);
        reader.Registrations["so"] = chiefRegistered
            ? (Reg("so", "chief@default", 1, "2026-06-01T10:00:30Z").Replace("\"addresses\":[", "\"pane_id\":\"p-chief\",\"addresses\":[", StringComparison.Ordinal), [TeamPath])
            : (Reg("so", "stranger@elsewhere", 1, "2026-06-01T10:00:30Z"), []);
        return reader;
    }

    [Fact]
    public void OnDutyTheOrchestratorsRowServesTheChiefsPaneAndTheDeputysRowItsOwn()
    {
        Assert.Equal("p-chief", PaneOf(ChiefAndDeputy(onDuty: true), TreeIds.Orchestrator));
        Assert.Equal("p-deputy", PaneOf(ChiefAndDeputy(onDuty: true), "dev"));
    }

    [Fact]
    public void NegativeOffDutyTheOrchestratorsRowServesTheOrchestratorRegistrationAsBefore()
    {
        // a stale duty (deputy not a member) is off duty: the newest orchestrator@ registration, here the would-be deputy's, stands
        Assert.Equal("p-deputy", PaneOf(ChiefAndDeputy(onDuty: false), TreeIds.Orchestrator));
        Assert.Equal("p-deputy", PaneOf(ChiefAndDeputy(onDuty: false), "dev"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTeamSliceNamesTheDeputyOnDutyAndServesNoDutyBlockOffDuty(bool onDuty)
    {
        var (model, _) = SeededWithActivity(ChiefAndDeputy(onDuty));
        using var owner = model;

        var duty = Slice(model, TeamSliceId).Member("duty");
        Assert.Equal(onDuty ? MemberId(model, "dev") : null, duty is { IsMap: true } d ? Text(d, "member") : null);
    }

    [Fact]
    public void NegativeOnDutyWithNoChiefRegistrationTheOrchestratorsRowServesNoPane() =>
        Assert.Null(PaneOf(ChiefAndDeputy(onDuty: true, chiefRegistered: false), TreeIds.Orchestrator));

    /// <summary>How long before the composers' clock the processes lane stamped its table reading.</summary>
    private static long LaneBehindByMs;

    /// <summary>How long after the composers' clock a response is served.</summary>
    private static long ServeLaterMs;

    /// <summary>The processes lane of the model built last, so a test can poll it.</summary>
    private static ProcessesLane? LastProcesses;

    [Fact]
    public void TheSummaryServesEachMembersLivenessFromTheSharedVerdict()
    {
        var (model, _) = SeededWithActivity(FiveStates());
        using var owner = model;

        var states = Summary(model).Member("member_states")!.Value;
        Assert.Equal("live", Text(states.Member(MemberId(model, "dev"))!.Value, "liveness"));
        Assert.Equal("live", Text(states.Member(MemberId(model, "blk"))!.Value, "liveness"));
        Assert.Equal("proven_dead", Text(states.Member(MemberId(model, "gn"))!.Value, "liveness"));
        Assert.Equal("unknown", Text(states.Member(MemberId(model, "qa"))!.Value, "liveness"));
        Assert.Equal("gone", Text(states.Member(MemberId(model, "gn"))!.Value, "state"));
    }

    [Fact]
    public void NegativeAPidMissingFromTheTableIsNotGoneWhenTheObserverSeesNoOtherProcess()
    {
        var reader = FiveStates();
        reader.LivePids.Clear();
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;

        var states = Summary(model).Member("member_states")!.Value;
        Assert.Equal("unknown", Text(states.Member(MemberId(model, "gn"))!.Value, "liveness"));
        Assert.NotEqual("gone", Text(states.Member(MemberId(model, "gn"))!.Value, "state"));
        Assert.Equal(5, (int)Num(Summary(model), "members"));
    }

    [Fact]
    public void NegativeAnAbsenceReadMoreThanTheObservationBoundAgoIsNotGone()
    {
        LaneBehindByMs = (Ah.Core.Time.LivenessRules.ObservationAgeSeconds + 1) * 1000L;
        try
        {
            var (model, _) = SeededWithActivity(FiveStates());
            using var owner = model;

            var states = Summary(model).Member("member_states")!.Value;
            Assert.Equal("unknown", Text(states.Member(MemberId(model, "gn"))!.Value, "liveness"));
            Assert.NotEqual("gone", Text(states.Member(MemberId(model, "gn"))!.Value, "state"));
        }
        finally
        {
            LaneBehindByMs = 0;
        }
    }

    [Fact]
    public void AnAbsenceReadJustInsideTheObservationBoundIsStillProvenDead()
    {
        LaneBehindByMs = Ah.Core.Time.LivenessRules.ObservationAgeSeconds * 1000L;
        try
        {
            var (model, _) = SeededWithActivity(FiveStates());
            using var owner = model;

            Assert.Equal("proven_dead", Text(Summary(model).Member("member_states")!.Value.Member(MemberId(model, "gn"))!.Value, "liveness"));
        }
        finally
        {
            LaneBehindByMs = 0;
        }
    }

    [Theory]
    [InlineData("gone", "proven_dead", "gone")]
    [InlineData("gone", "unknown", "unknown")]
    [InlineData("gone", "live", "unknown")]
    [InlineData("working", "unknown", "working")]
    public void TheAssigneeStateReadsGoneOnlyForAProvenDeath(string state, string liveness, string expected) =>
        Assert.Equal(expected, StuckProjection.ServedState(Ah.Core.Json.JsonText.Parse("{\"state\":\"" + state + "\",\"liveness\":\"" + liveness + "\"}")));

    [Fact]
    public void NegativeAnEntryWithNoLivenessNeverReadsGone() =>
        Assert.Equal("unknown", StuckProjection.ServedState(Ah.Core.Json.JsonText.Parse("{\"state\":\"gone\"}")));

    private static string TeamStateWith(Action<TreeReader> arrange)
    {
        var reader = Truth();
        arrange(reader);
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;
        return Text(Summary(model), "state");
    }

    [Fact]
    public void TheSummaryServesTheTeamStateWordFromItsOwnCounts()
    {
        Assert.Equal("needs_you", TeamStateWith(r => { r.Teams[TeamPath] = Doc("so", "dev", "blk"); r.Registrations["s-blk"] = (Reg("s-blk", "blk", 43, "2026-06-01T10:06:00Z"), [TeamPath]); r.LivePids.AddRange([1, 42, 43]); r.Activities["s-dev"] = Act("working"); r.Activities["s-blk"] = Act("blocked"); }));
        Assert.Equal("working", TeamStateWith(r => { r.LivePids.AddRange([1, 42]); r.Activities["s-dev"] = Act("working"); }));
        Assert.Equal("idle", TeamStateWith(r => { r.LivePids.AddRange([1, 42]); r.Activities["s-dev"] = Act("idle"); }));
        Assert.Equal("ended", TeamStateWith(r => { r.Teams[TeamPath] = Doc("so", "dev"); r.LivePids.Add(77); r.Registrations["s-ref"] = (Reg("s-ref", "stranger", 77, "2026-06-01T10:08:00Z"), []); r.Activities["s-dev"] = Act("working"); }));
    }

    [Theory]
    [InlineData(true, false, 1, 0, "needs_you")]
    [InlineData(true, false, 0, 0, "ended")]
    [InlineData(false, false, 0, 0, "idle")]
    [InlineData(true, true, 1, 3, "needs_you")]
    [InlineData(true, true, 0, 1, "working")]
    [InlineData(true, true, 0, 0, "idle")]
    public void TheTeamStateIsTheFirstMatchOfNeedsYouEndedWorkingIdle(bool hasMembers, bool running, long needsYou, long working, string expected) =>
        Assert.Equal(expected, SummaryData.TeamState(hasMembers, running, needsYou, working));

    [Fact]
    public void AMemberCountsAsRunningUnlessItsVerdictIsProvenDead()
    {
        Assert.False(SummaryData.IsRunning(new MemberReading("m", "gone", "working", 0, Ah.Core.Time.LivenessVerdict.ProvenDead)));
        Assert.True(SummaryData.IsRunning(new MemberReading("m", "unknown", string.Empty, 0, Ah.Core.Time.LivenessVerdict.Unknown)));
        Assert.True(SummaryData.IsRunning(new MemberReading("m", "idle", "idle", 0, Ah.Core.Time.LivenessVerdict.Live)));
    }

    [Fact]
    public void AMembersStateAtIsTheTransitionTimeAndIsAbsentWhenNoActivityRecordExists()
    {
        var (model, _) = SeededWithActivity(FiveStates());
        using var owner = model;

        var states = Summary(model).Member("member_states")!.Value;
        var read = SummaryData.Members(model.Records, TreeData.Teams(model.Records).Single(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Single(static m => m.Member == "dev");
        Assert.True(read.StateAtMs > 0);
        Assert.Equal(Iso(read.StateAtMs), Text(states.Member(MemberId(model, "dev"))!.Value, "state_at"));
        Assert.Null(states.Member(MemberId(model, "qa"))!.Value.Member("state_at"));
    }

    // ah2-848: a herdr team with no recorded flavour serves tui on the body and on every member; a tmux team serves the field nowhere.
    // Amendment 2: a recorded flavour is read case-insensitively, so "Core" serves core.
    [Theory]
    [InlineData("herdr", "tui", null)]
    [InlineData("tmux", null, null)]
    [InlineData("herdr", "core", "Core")]
    public void TheSummaryServesTheHerdrFlavourOnlyForATeamOnHerdr(string transport, string? flavour, string? recorded)
    {
        var reader = FiveStates();
        var stamp = recorded is null ? "" : "\"herdr_flavour\":\"" + recorded + "\",";
        reader.Teams[TeamPath] = reader.Teams[TeamPath].Replace("{\"team_id\"", "{\"transport\":\"" + transport + "\"," + stamp + "\"team_id\"", StringComparison.Ordinal);
        var (model, _) = SeededWithActivity(reader);
        using var owner = model;

        var body = Summary(model);
        var states = body.Member("member_states")!.Value;
        Assert.Equal(flavour, body.Member("herdr_flavour")?.AsString());
        Assert.Equal(5, states.AsObject().Keys.Count);
        Assert.All(states.AsObject().Keys, k => Assert.Equal(flavour, states.Member(k)!.Value.Member("herdr_flavour")?.AsString()));
    }

    // ah2-848 Amendment 1: the teams lane record carries the team's transport and herdr flavour only when its document names them.
    [Fact]
    public void TheTeamsLaneRecordCarriesTransportAndFlavourOnlyWhenTheDocumentNamesThem()
    {
        var plain = TeamLane.ValueOf(Canon, TeamPath, "default", Ah.Core.Json.JsonText.Parse(Doc("so", "dev")));
        var core = TeamLane.ValueOf(Canon, TeamPath, "default", Ah.Core.Json.JsonText.Parse(Doc("so", "dev").Replace("{\"team_id\"", "{\"transport\":\"herdr\",\"herdr_flavour\":\"core\",\"team_id\"", StringComparison.Ordinal)));

        Assert.DoesNotContain("transport", plain.Keys);
        Assert.DoesNotContain("herdr_flavour", plain.Keys);
        Assert.Equal(["herdr", "core"], [core["transport"].AsString(), core["herdr_flavour"].AsString()]);
        Assert.Equal(plain.Keys.Count + 2, core.Keys.Count);
    }
}
