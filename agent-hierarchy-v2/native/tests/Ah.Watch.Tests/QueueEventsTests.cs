using Ah.Core.Json;
using Ah.Core.Time;
using Ah.Hierarchy;

namespace Ah.Watch.Tests;

/// <summary>The queue-stall and member-waiting alarms: what fires, what must not, and once per episode.</summary>
public sealed class QueueEventsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    private static string Iso(double minutesAfterT0) => Timestamps.ToIsoString(T0.AddMinutes(minutesAfterT0));

    private static double Ms(double minutesAfterT0) => T0.AddMinutes(minutesAfterT0).ToUnixTimeMilliseconds();

    private static ChecklistEntry Item(string id, string state = "next", string? role = "implementor", double queuedAt = 0, double? updatedAt = null, string? holder = null, string? todo = null, string[]? refs = null) =>
        new("_run", new PlanItem(id, id, state, Iso(queuedAt), null, null, [], null, null, null, Role: role, Holder: holder, Todo: todo, Refs: refs, UpdatedAt: Iso(updatedAt ?? queuedAt), StateSince: Iso(queuedAt)));

    private static MemberView Member(string name, string role = "implementor", string activity = "idle", double idleAt = 0, bool? live = null, bool dismissed = false) =>
        new(name, new JsonObject { ["role"] = role, ["dismissed"] = dismissed }, live, activity, null, Iso(idleAt), "sess-" + name);

    private static OwnedTeam Team(params MemberView[] members) => new("tm", new JsonObject(), members);

    private static DispatchCandidate Dispatch(string toName, bool open, double createdAt) =>
        new("20261021-120000-aaaa", "implementor", "work", toName + "@tm", toName, "medium", Iso(createdAt), open, string.Empty, false, string.Empty, "/h") { Team = "tm" };

    private static IReadOnlyList<WatchEvent> Run(double nowMinutes, IReadOnlyList<ChecklistEntry> entries, OwnedTeam team, IReadOnlyList<DispatchCandidate>? candidates = null, HashSet<string>? told = null, Func<MemberView, bool>? onJob = null, bool delivered = true)
    {
        var events = QueueEvents.Evaluate("s1", Ms(nowMinutes), [team], candidates ?? [], _ => entries, onJob ?? (_ => false), told ?? [], out var keys);
        if (told is not null && delivered)
        {
            foreach (var key in keys.Values)
            {
                _ = told.Add(key);
            }
        }

        return events;
    }

    private static ChecklistEntry After(ChecklistEntry entry, string predecessor) => entry with { Item = entry.Item with { After = predecessor } };

    [Fact]
    public void AnItemWaitingOnAnOpenItemDrawsNoStaffingAlarmAndIsToldOnceItsPredecessorIsDone()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<WatchEvent> Tick(double minutes, params ChecklistEntry[] items) =>
            Unstaffed(minutes, HierarchyModule.ChecklistWithWaiting(items), told);

        // A open: the unstaffed watch tells A, and B is not told on the next tick either
        var first = Tick(11, Item("a"), After(Item("b"), "_run/a"));
        Assert.Equal("_run/a", Assert.Single(first, static e => e.Name == "queue-stall-unstaffed").Data.Str("item"));
        Assert.Contains("or `ah roster checklist set _run/a --after <item>` if it must wait for another", first[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Tick(12, Item("a"), After(Item("b"), "_run/a")), static e => e.Data.Str("item") == "_run/b");

        // negative: A done, so B no longer waits and is told
        var after = Tick(13, Item("a", state: "done"), After(Item("b"), "_run/a"));
        Assert.Equal("_run/b", Assert.Single(after, static e => e.Name == "queue-stall-unstaffed").Data.Str("item"));
    }

    [Fact]
    public void ARoleLessRunItemDrawsNoStaffingAlarmButARoleLessItemOfAnotherStreamDoes()
    {
        var runNote = Item("friction-1", role: null);
        var laneNote = runNote with { Stream = "web" };

        Assert.DoesNotContain(Unstaffed(11, [runNote], []), static e => e.Name == "queue-stall-unstaffed");
        // negative: the same role-less item in another stream, and a run item with a role, are still told
        Assert.Equal("web/friction-1", Assert.Single(Unstaffed(11, [laneNote], []), static e => e.Name == "queue-stall-unstaffed").Data.Str("item"));
        Assert.Equal("_run/a", Assert.Single(Unstaffed(11, [Item("a")], []), static e => e.Name == "queue-stall-unstaffed").Data.Str("item"));
    }

    /// <summary>ah2-885 S6: a deputy is put on duty, never spawned for an item, so a queued deputy-chief item is never unstaffed, in any stream.</summary>
    [Fact]
    public void AQueuedDeputyChiefItemWithNoLiveDeputyDrawsNoStaffingAlarmInAnyStream()
    {
        var run = Item("run-con", role: "deputy-chief");
        var lane = run with { Stream = "web" };

        Assert.DoesNotContain(Unstaffed(11, [run], []), static e => e.Name == "queue-stall-unstaffed");
        Assert.DoesNotContain(Unstaffed(11, [lane], []), static e => e.Name == "queue-stall-unstaffed");
        // negative: the nearest other roles, same age and stream, are still told
        Assert.Equal("_run/q", Assert.Single(Unstaffed(11, [Item("q", role: "qa")], []), static e => e.Name == "queue-stall-unstaffed").Data.Str("item"));
        Assert.Equal("_run/d", Assert.Single(Unstaffed(11, [Item("d", role: "deputy")], []), static e => e.Name == "queue-stall-unstaffed").Data.Str("item"));
    }

    [Fact]
    public void AnItemWaitingOnAnOpenItemIsNotOfferedToAnIdleMemberAndIsOnceItsPredecessorIsDropped()
    {
        var team = Team(Member("impl-1"));

        var waiting = Run(11, HierarchyModule.ChecklistWithWaiting([Item("a", state: "blocked"), After(Item("b"), "_run/a")]), team);
        var dropped = Run(11, HierarchyModule.ChecklistWithWaiting([Item("a", state: "dropped"), After(Item("b"), "_run/a")]), team);

        Assert.DoesNotContain(waiting, static e => e.Name == "queue-stall");
        Assert.Equal("_run/b", Assert.Single(dropped, static e => e.Name == "queue-stall").Data.Str("item"));
    }

    private static IReadOnlyList<WatchEvent> Unstaffed(double minutes, IReadOnlyList<ChecklistEntry> entries, HashSet<string> told)
    {
        var events = QueueEvents.Evaluate("s1", Ms(minutes), [Team()], [], _ => entries, _ => false, told, out var keys, budgetOf: _ => null);
        foreach (var key in keys.Values)
        {
            _ = told.Add(key);
        }

        return events;
    }

    [Fact]
    public void ThreeQueuedItemsWithIdleMembersOfTheirRolesRaiseThreeQueueStallEventsNamingEachItemAndMember()
    {
        var entries = new[] { Item("stab-a6"), Item("feat-p1"), Item("ui-p1", role: "ux-engineer") };
        var team = Team(Member("implementor-38"), Member("implementor-39"), Member("ux-engineer-2", "ux-engineer"));

        var events = Run(11, entries, team);

        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal("queue-stall", e.Name));
        Assert.Contains(events, e => e.Data.Str("item") == "_run/ui-p1" && e.Data.Str("member") == "ux-engineer-2");
        Assert.Contains(events, e => e.Text.StartsWith("ahd alarm: queue-stall — dispatch _run/stab-a6 to implementor-38 (queued 11m, implementor-38 idle 11m)\n", StringComparison.Ordinal));
        Assert.All(events, e => Assert.True(e.Data.Get("request_id") is null or { IsText: false }));
    }

    [Theory]
    [InlineData("_run", "other", "open", 1)]
    [InlineData("s1", "s1", "open", 1)]
    [InlineData("s1", "other", "open", 0)]
    [InlineData("_run", "other", "done", 0)]
    public void QueueStallProposesOnlyAMemberOfTheItemsStreamAndNeverOneOnAClosedStream(string itemStream, string memberStream, string state, int stalls)
    {
        var member = new MemberView("impl", new JsonObject { ["role"] = "implementor", ["stream"] = memberStream }, null, "idle", null, Iso(0), "sess-impl");
        var doc = new JsonObject { ["streams"] = new JsonObject { [memberStream] = new JsonObject { ["state"] = state } } };

        var events = Run(11, [Item("x") with { Stream = itemStream }], new OwnedTeam("tm", doc, [member]));

        Assert.Equal(stalls, events.Count(static e => e.Name == "queue-stall"));
    }

    public static TheoryData<string> NoStallCases() => new() { "working", "open-dispatch", "blocked-item", "waiting-user-item", "role", "recent-dispatch", "job", "dead", "queued-short", "idle-short", "dismissed" };

    [Theory]
    [MemberData(nameof(NoStallCases))]
    public void NegativeTheNearestInputThatMustNotStallRaisesNothing(string kind)
    {
        var entries = new[] { Item("a", state: kind == "blocked-item" ? "blocked" : kind == "waiting-user-item" ? "waiting_user" : "next", role: kind == "role" ? "reviewer" : "implementor", queuedAt: kind == "queued-short" ? 2 : 0) };
        var member = kind switch
        {
            "working" => Member("impl-1", activity: "working"),
            "dead" => Member("impl-1", live: false),
            "dismissed" => Member("impl-1", dismissed: true),
            "idle-short" => Member("impl-1", idleAt: 4),
            _ => Member("impl-1"),
        };
        var candidates = kind switch
        {
            "open-dispatch" => new[] { Dispatch("impl-1", true, -30) },
            "recent-dispatch" => new[] { Dispatch("other", false, 5) },
            _ => [],
        };
        var team = kind == "recent-dispatch" ? Team(member, Member("other", activity: "working")) : Team(member);

        var events = Run(10.5, entries, team, candidates, onJob: _ => kind == "job");

        Assert.DoesNotContain(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void AQueuedItemWhoseLatestRefIsADispatchStillRunningIsNotStalled()
    {
        var entries = new[] { Item("a", refs: ["20261021-120000-aaaa"]) };

        var events = Run(11, entries, Team(Member("impl-1")), [Dispatch("other", true, -30)]);

        Assert.DoesNotContain(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void TheSharedFilterDropsOnlyQueuedItemsWhoseLatestRefIsRunning()
    {
        var entries = new[]
        {
            Item("running", refs: ["r0", "r1"]),
            Item("old-ref-running", refs: ["r1", "r2"]),
            Item("finished", refs: ["r3"]),
            Item("no-refs"),
            Item("not-queued", state: "in_progress", refs: ["r1"]),
        };

        var kept = HierarchyModule.ChecklistWithoutRunningDispatch(entries, ["r1"]);

        Assert.Equal(["old-ref-running", "finished", "no-refs", "not-queued"], kept.Select(e => e.Item.Item));
    }

    [Fact]
    public void NegativeAQueuedItemWhoseLatestRefIsAFinishedDispatchStillStalls()
    {
        var entries = new[] { Item("a", refs: ["20261021-120000-aaaa"]) };

        var events = Run(11, entries, Team(Member("impl-1")), [Dispatch("other", false, -30)]);

        Assert.Contains(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void NegativeAQueuedItemWhoseLatestRefIsNotADispatchTheTeamKnowsStillStalls()
    {
        var entries = new[] { Item("a", refs: ["20261021-999999-zzzz"]) };

        var events = Run(11, entries, Team(Member("impl-1")), [Dispatch("other", false, -30)]);

        Assert.Contains(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void AnAnsweredItemWithNoRefsDoesNotStall()
    {
        var answered = Item("a", todo: "answer user: a");
        var events = Run(11, [answered with { Item = answered.Item with { Answer = "Don't enroll" } }], Team(Member("impl-1")));

        Assert.DoesNotContain(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void NegativeAnAnsweredItemWithARefStillStalls()
    {
        var answered = Item("a", todo: "answer user: a", refs: ["20261021-110000-bbbb"]);
        var events = Run(11, [answered with { Item = answered.Item with { Answer = "Ship it" } }], Team(Member("impl-1")));

        Assert.Contains(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void NegativeAnAnsweredItemWhoseAnswerTodoWasClearedStillStalls()
    {
        var answered = Item("a");
        var events = Run(11, [answered with { Item = answered.Item with { Answer = "Ship it" } }], Team(Member("impl-1")));

        Assert.Contains(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void NegativeAQueuedItemWithNoRefsStillStallsWhileADispatchExists()
    {
        var events = Run(11, [Item("a")], Team(Member("impl-1")), [Dispatch("other", false, -30)]);

        Assert.Contains(events, e => e.Name == "queue-stall");
    }

    [Fact]
    public void ANoteOnAQueuedItemDoesNotRestartItsQueuedClock()
    {
        var entries = new[] { Item("a", queuedAt: 0, updatedAt: 9) };

        var events = Run(11, entries, Team(Member("impl-1")));

        Assert.Single(events);
    }

    [Fact]
    public void AStallIsToldOncePerEpisodeAndAgainAfterTheItemChanges()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var team = Team(Member("impl-1"));

        var first = Run(11, [Item("a")], team, told: told);
        var again = Run(12, [Item("a")], team, told: told);
        var retitled = Run(12.5, [Item("a", queuedAt: 0, updatedAt: 12)], team, told: told);
        var requeued = Run(13, [Item("a", queuedAt: 2)], Team(Member("impl-1"), Member("impl-2")), told: told);
        var gone = Run(14, [], team, told: told);

        Assert.Single(first);
        Assert.Empty(again);
        Assert.Empty(retitled);
        Assert.Single(requeued);
        Assert.Empty(gone);
        Assert.Empty(told);
    }

    [Fact]
    public void AStallWhoseMailFailedIsToldAgainOnTheNextPass()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var team = Team(Member("impl-1"));

        var failed = Run(11, [Item("a")], team, told: told, delivered: false);
        var retry = Run(12, [Item("a")], team, told: told);
        var after = Run(13, [Item("a")], team, told: told);

        Assert.Single(failed);
        Assert.Single(retry);
        Assert.Empty(after);
    }

    [Fact]
    public void ANoteOnAWaitingItemDoesNotRestartItsWaitedClock()
    {
        var entry = Item("a", state: "waiting_orch", queuedAt: 0, updatedAt: 9, holder: "impl-1", todo: "closed: decide done or re-dispatch");

        var due = Run(10, [entry], Team(Member("impl-1", activity: "working")));

        Assert.Single(due);
    }

    [Fact]
    public void AMemberReportAlreadyMailedRaisesNoMemberWaiting()
    {
        var entry = Item("a", state: "waiting_orch", holder: "impl-1", todo: "answer impl-1: DONE", refs: ["20261021-115500-ffff"]);

        Assert.Empty(Run(30, [entry], Team(Member("impl-1"))));
    }

    [Fact]
    public void AnAnswerTheUserGaveRaisesMemberWaitingAtTheThresholdAndNotBefore()
    {
        var entry = Item("a", state: "waiting_orch", holder: "impl-1", todo: "answer user: a", refs: ["20261021-115500-ffff"]);
        var team = Team(Member("impl-1", activity: "working"));

        var early = Run(9.5, [entry], team);
        var due = Run(10, [entry], team);

        Assert.Empty(early);
        var ev = Assert.Single(due);
        Assert.Equal("member-waiting", ev.Name);
        Assert.Equal("20261021-115500-ffff", ev.Data.Str("request_id"));
        Assert.Equal("_run/a", ev.Data.Str("item"));
        Assert.True(ev.Data.Get("due_slot") is { IsNumber: true });
        Assert.StartsWith("ahd alarm: member-waiting — impl-1 has waited 10m on you: answer user: a (_run/a, 20261021-115500-ffff)", ev.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AHandSetWaitingItemNeedsItsOwnerLiveAndIdleWhileAReportedOneDoesNot()
    {
        var manual = Item("a", state: "waiting_orch", holder: "impl-1", todo: "decide the schema");

        var idle = Run(11, [manual], Team(Member("impl-1")));
        var working = Run(11, [manual], Team(Member("impl-1", activity: "working")));
        var dead = Run(11, [manual], Team(Member("impl-1", live: false)));
        var unknownOwner = Run(11, [manual], Team(Member("impl-2")));

        Assert.Single(idle);
        Assert.Empty(working);
        Assert.Empty(dead);
        Assert.Empty(unknownOwner);
    }

    [Fact]
    public void APausedOwnerRaisesNoMemberWaitingAndAnUnpausedOneDoes()
    {
        var manual = Item("a", state: "waiting_orch", holder: "impl-1", todo: "decide the schema");

        Assert.Empty(Run(11, [manual], Team(Member("impl-1") with { Paused = true })));
        Assert.Single(Run(11, [manual], Team(Member("impl-1") with { Paused = false })));
    }

    [Fact]
    public void APausedMemberIsNotIdleCapacityAndTheUnpausedPairStillIs()
    {
        IReadOnlyList<WatchEvent> Idle(OwnedTeam team) =>
            [.. QueueEvents.Evaluate("s1", Ms(11), [team], [], _ => [], _ => false, new HashSet<string>(), out _,
                readyBacklog: _ => [new ReadyBacklogItem("b260", "Prevent idle members while ready work waits", "now", 1)],
                idleCapacityAt: new Dictionary<string, (double At, string Signature)>(StringComparer.Ordinal))
                .Where(static e => e.Name == "idle-capacity")];

        // ah2-180 A2: the unpaused one alone is idle capacity; with both paused there is none
        Assert.DoesNotContain("reviewer-94", Assert.Single(Idle(Team(Member("implementor-96"), Member("reviewer-94", "reviewer") with { Paused = true }))).Text, StringComparison.Ordinal);
        Assert.Empty(Idle(Team(Member("implementor-96") with { Paused = true }, Member("reviewer-94", "reviewer") with { Paused = true })));
        var told = Assert.Single(Idle(Team(Member("implementor-96"), Member("reviewer-94", "reviewer"), Member("qa-3", "qa") with { Paused = true })));
        Assert.DoesNotContain("qa-3", told.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberWaitingAlarmIsToldOncePerUpdateOfTheItem()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var team = Team(Member("impl-1"));
        var entry = Item("a", state: "waiting_orch", holder: "impl-1", todo: "closed: decide done or re-dispatch");

        Assert.Single(Run(11, [entry], team, told: told));
        Assert.Empty(Run(12, [entry], team, told: told));
        Assert.Single(Run(30, [Item("a", state: "waiting_orch", queuedAt: 15, holder: "impl-1", todo: "closed: decide again")], team, told: told));
    }

    [Fact]
    public void AWaitingItemWhoseHolderGotANewerBriefRaisesNoMemberWaiting()
    {
        var entry = Item("a", state: "waiting_orch", queuedAt: 5, holder: "impl-1", todo: "closed: decide done or re-dispatch");
        var team = Team(Member("impl-1"));

        Assert.Empty(Run(30, [entry], team, [Dispatch("impl-1", open: false, createdAt: 6) with { Item = "a" }]));
        Assert.Single(Run(30, [entry], team, [Dispatch("impl-1", open: false, createdAt: 4) with { Item = "a" }]));
        Assert.Single(Run(30, [entry], team, [Dispatch("impl-1", open: false, createdAt: 6) with { Item = "b" }]));
    }

    [Fact]
    public void IdleCapacityFiresForIdleMembersWithReadyBacklogOnceWhileTheIdleSetGrowsAndForOneMemberAlone()
    {
        var stamped = new Dictionary<string, (double At, string Signature)>(StringComparer.Ordinal);
        IReadOnlyList<WatchEvent> Idle(double minutes, OwnedTeam team)
        {
            var events = QueueEvents.Evaluate("s1", Ms(minutes), [team], [], _ => [], _ => false, new HashSet<string>(), out _,
                readyBacklog: _ => [new ReadyBacklogItem("b260", "Prevent idle members while ready work waits", "now", 1)], idleCapacityAt: stamped)
                .Where(static e => e.Name == "idle-capacity").ToList();
            foreach (var ev in events)
            {
                stamped[QueueEvents.UnstaffedTeamKey("s1", ev.Team)] = (Ms(minutes), QueueEvents.IdleCapacitySignature(ev));
            }

            return events;
        }

        var pair = Team(Member("implementor-96"), Member("reviewer-94", "reviewer"));

        var first = Assert.Single(Idle(11, pair));
        Assert.Contains("implementor-96, reviewer-94", first.Text, StringComparison.Ordinal);
        Assert.Contains("b260 Prevent idle members while ready work waits", first.Text, StringComparison.Ordinal);
        Assert.Empty(Idle(16, pair));
        Assert.Empty(Idle(42, pair));
        // ah2-1469: the idle set grew and the items are the same: not told again
        Assert.Empty(Idle(42, Team(Member("implementor-96"), Member("reviewer-94", "reviewer"), Member("qa-3", "qa"))));

        // ah2-180 A2: one idle member is enough
        stamped.Clear();
        Assert.Contains("1 member idle 10+ min with no open request: implementor-96.", Assert.Single(Idle(11, Team(Member("implementor-96")))).Text, StringComparison.Ordinal);
        stamped.Clear();
        Assert.Single(Idle(11, Team(Member("implementor-96"), Member("reviewer-94", "reviewer", dismissed: true))));
    }

    [Fact]
    public void NegativeNoIdleMemberRaisesNoIdleCapacity()
    {
        var events = QueueEvents.Evaluate("s1", Ms(11), [Team(Member("implementor-96", activity: "working"), Member("reviewer-94", "reviewer", idleAt: 2))], [], _ => [], _ => false, new HashSet<string>(), out _,
            readyBacklog: _ => [new ReadyBacklogItem("b260", "Ready work", "now", 1)], idleCapacityAt: new Dictionary<string, (double At, string Signature)>(StringComparer.Ordinal));

        Assert.DoesNotContain(events, static e => e.Name == "idle-capacity");
    }

    [Fact]
    public void AnIdleCapacityIsNotRepeatedWhileOneNamedMemberStaysIdleAndFiresAgainOnceAllWereBusy()
    {
        var stamped = new Dictionary<string, (double At, string Signature)>(StringComparer.Ordinal);
        IReadOnlyList<WatchEvent> Idle(double minutes, OwnedTeam team)
        {
            var events = QueueEvents.Evaluate("s1", Ms(minutes), [team], [], _ => [], _ => false, new HashSet<string>(), out _,
                readyBacklog: _ => [new ReadyBacklogItem("b260", "Ready work", "now", 1)], idleCapacityAt: stamped)
                .Where(static e => e.Name == "idle-capacity").ToList();
            foreach (var ev in events)
            {
                stamped[QueueEvents.UnstaffedTeamKey("s1", ev.Team)] = (Ms(minutes), QueueEvents.IdleCapacitySignature(ev));
            }

            return events;
        }

        // mailed at 11, then dropped at delivery because implementor-96 was sent work
        Assert.Single(Idle(11, Team(Member("implementor-96"), Member("reviewer-94", "reviewer"))));
        // negative: with no break in their idleness the same pair is not told again
        Assert.Empty(Idle(15, Team(Member("implementor-96"), Member("reviewer-94", "reviewer"))));
        // ah2-1469: the set shrank, reviewer-94 stayed idle and the items are the same: the episode goes on, not told again
        Assert.Empty(Idle(16, Team(Member("implementor-96", activity: "working"), Member("reviewer-94", "reviewer"))));
        Assert.Empty(Idle(47, Team(Member("implementor-96", idleAt: 16), Member("reviewer-94", "reviewer"))));

        // every named member busy ends the episode; one idle again with the same items is a new episode and is told
        Assert.Empty(Idle(48, Team(Member("implementor-96", activity: "working"), Member("reviewer-94", "reviewer", activity: "working"))));
        Assert.Contains("implementor-96", Assert.Single(Idle(60, Team(Member("implementor-96", idleAt: 49), Member("reviewer-94", "reviewer", activity: "working")))).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void IdleCapacityOffersOnlyItemsInAThemeTheTeamHoldsAndAllItemsWhenItHoldsNone()
    {
        IReadOnlySet<string>? seen = null;
        WatchEvent Idle(IReadOnlySet<string> themes, OwnedTeam? team = null) => Assert.Single(QueueEvents.Evaluate("s1", Ms(11), [team ?? Team(Member("implementor-96"))], [], _ => [], _ => false, new HashSet<string>(), out _,
            readyBacklog: _ => [new ReadyBacklogItem("b1", "Tooling bug", "now", 1, "ah-tooling"), new ReadyBacklogItem("b2", "Feature step", "now", 2, " feature-x "), new ReadyBacklogItem("b3", "Unthemed", "now", 3)],
            idleCapacityAt: new Dictionary<string, (double At, string Signature)>(StringComparer.Ordinal),
            teamThemes: (_, names) =>
            {
                seen = names;
                return themes;
            }), static e => e.Name == "idle-capacity");

        var scoped = Idle(new HashSet<string>(StringComparer.Ordinal) { "feature-x" });
        Assert.Equal("b2", QueueEvents.IdleCapacitySignature(scoped).Split('|')[1]);
        // Amendment 1: member names and, for a top-level team, "orchestrator"; never a shared role word
        Assert.Equal(["implementor-96", "orchestrator"], seen!.Order(StringComparer.Ordinal));
        // negative: a lane (team with a parent) does not count "orchestrator"
        _ = Idle(new HashSet<string>(), new OwnedTeam("tm-lane", new JsonObject { ["parent"] = new JsonObject { ["team"] = "tm", ["stream"] = "ws" } }, [Member("implementor-96")]));
        Assert.Equal(["implementor-96"], seen!);

        // negative: a team holding no themed work is offered every ready item
        Assert.Equal("b1,b2,b3", QueueEvents.IdleCapacitySignature(Idle(new HashSet<string>())).Split('|')[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeputyOnDutyAnItemStillWaitingASecondWindowIsCopiedToTheChiefOnce(bool deputyLive)
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        // the deputy is working, so the deputy-idle signal (ah2-885 S9) stays out of this test's counts
        var team = new OwnedTeam("tm", new JsonObject { ["duty"] = new JsonObject { ["deputy"] = "tm-dep" } }, [Member("tm-dep", "deputy-chief", activity: "working", live: deputyLive)]);
        var entry = Item("a", state: "waiting_orch", holder: "impl-1", todo: "answer user: a");

        var first = Run(10, [entry], team, told: told);
        var second = Run(20, [entry], team, told: told);
        var later = Run(30, [entry], team, told: told);

        Assert.Null(Assert.Single(first).To);
        Assert.Empty(later);
        if (deputyLive)
        {
            Assert.Equal("chief@tm", Assert.Single(second).To);
        }
        else
        {
            Assert.Empty(second);
        }
    }

    private static OwnedTeam DutyTeam(MemberView deputy, bool duty = true) =>
        new("tm", duty ? new JsonObject { ["duty"] = new JsonObject { ["deputy"] = "tm-dep" } } : new JsonObject(), [deputy, Member("impl-1", activity: "working")]);

    private static List<WatchEvent> DeputyIdle(IReadOnlyList<WatchEvent> events) => [.. events.Where(static e => e.Name == "deputy-idle")];

    /// <summary>ah2-885 S9: the deputy idle a threshold while a row has waited on the Orchestrator a threshold is told to the chief once per idle episode.</summary>
    [Fact]
    public void ADeputyIdleWhileARowWaitsOnTheOrchestratorIsToldToTheChiefOncePerIdleEpisode()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var entry = Item("a", state: "reported", holder: "impl-1", refs: ["20261021-120000-aaaa"]);
        var lane = Item("b", state: "waiting_orch", holder: "lane-lead", todo: "answer lane-lead: STATUS");
        var team = DutyTeam(Member("tm-dep", "deputy-chief", live: true));

        var first = DeputyIdle(Run(10, [entry, lane], team, told: told));
        var second = DeputyIdle(Run(11, [entry, lane], team, told: told));
        // the deputy worked and went idle again at minute 20: a new episode
        var again = DeputyIdle(Run(31, [entry, lane], DutyTeam(Member("tm-dep", "deputy-chief", idleAt: 20, live: true)), told: told));

        var ev = Assert.Single(first);
        Assert.Equal("chief@tm", ev.To);
        Assert.Contains("tm-dep has been idle 10m", ev.Text, StringComparison.Ordinal);
        Assert.Contains("_run/a (impl-1, 10m)", ev.Text, StringComparison.Ordinal);
        Assert.Contains("_run/b (lane-lead, 10m)", ev.Text, StringComparison.Ordinal);
        Assert.Empty(second);
        Assert.Equal("chief@tm", Assert.Single(again).To);
    }

    /// <summary>Within one idle episode a row that stops waiting for a tick and waits again is not told a second time.</summary>
    [Fact]
    public void ARowThatLeavesAndReturnsWithinOneIdleEpisodeIsNotToldTwice()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var team = DutyTeam(Member("tm-dep", "deputy-chief", live: true));

        Assert.Single(DeputyIdle(Run(10, [Item("a", state: "reported", holder: "impl-1")], team, told: told)));
        Assert.Empty(DeputyIdle(Run(11, [Item("a", state: "in_progress", holder: "impl-1")], team, told: told)));
        Assert.Empty(DeputyIdle(Run(30, [Item("a", state: "reported", holder: "impl-1", queuedAt: 12)], team, told: told)));
    }

    /// <summary>Negative: each nearest tick that must raise no deputy-idle.</summary>
    [Theory]
    [InlineData("working")]
    [InlineData("paused")]
    [InlineData("dead")]
    [InlineData("no-duty")]
    [InlineData("idle-under-threshold")]
    [InlineData("no-row")]
    [InlineData("row-waits-on-user")]
    [InlineData("row-under-threshold")]
    public void NegativeTheNearestTickRaisesNoDeputyIdle(string kind)
    {
        // the control: the same tick with nothing taken away does raise it, so each case below fails for its own reason
        Assert.Single(DeputyIdle(Run(10, [Item("a", state: "reported", holder: "impl-1")], DutyTeam(Member("tm-dep", "deputy-chief", live: true)))));

        var deputy = kind switch
        {
            "working" => Member("tm-dep", "deputy-chief", activity: "working", live: true),
            "paused" => Member("tm-dep", "deputy-chief", live: true) with { Paused = true },
            "dead" => Member("tm-dep", "deputy-chief", live: false),
            "idle-under-threshold" => Member("tm-dep", "deputy-chief", idleAt: 5, live: true),
            _ => Member("tm-dep", "deputy-chief", live: true),
        };
        IReadOnlyList<ChecklistEntry> entries = kind switch
        {
            "no-row" => [Item("a", state: "in_progress", holder: "impl-1")],
            "row-waits-on-user" => [Item("a", state: "waiting_user", holder: "impl-1")],
            "row-under-threshold" => [Item("a", state: "reported", holder: "impl-1", queuedAt: 5)],
            _ => [Item("a", state: "reported", holder: "impl-1")],
        };

        Assert.Empty(DeputyIdle(Run(10, entries, DutyTeam(deputy, duty: kind != "no-duty"))));
    }

    [Fact]
    public void AReportedRowTenMinutesOldIsToldOnceAsReportWaitingWhateverItsOwnerIsDoing()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var entry = Item("a", state: "reported", holder: "impl-1", refs: ["20261021-120000-aaaa"]);
        var team = Team(Member("impl-1", activity: "working"));

        var first = Run(10, [entry], team, told: told);
        var again = Run(11, [entry], team, told: told);

        var ev = Assert.Single(first);
        Assert.Equal("report-waiting", ev.Name);
        Assert.Contains("impl-1 reported _run/a 10m ago", ev.Text, StringComparison.Ordinal);
        Assert.Contains("20261021-120000-aaaa", ev.Text, StringComparison.Ordinal);
        Assert.Empty(again);
    }

    [Fact]
    public void AReportedRowBriefedAgainAfterItsReportRaisesNoReportWaitingAndWithoutTheBriefTheAlarmNamesMsgAck()
    {
        var entry = Item("a", state: "reported", holder: "impl-1", refs: ["20261021-120000-aaaa"]);
        var team = Team(Member("impl-1"), Member("impl-2"));

        // reported at minute 0, now minute 11; the brief went to another member at minute 6
        var acted = Run(11, [entry], team, [Dispatch("impl-2", open: true, createdAt: 6) with { Item = "a" }]);
        var parentActed = Run(11, [entry with { Item = entry.Item with { Parent = "p" } }], team, [Dispatch("impl-2", open: true, createdAt: 6) with { Item = "p" }]);
        var plain = Run(11, [entry], team);

        Assert.DoesNotContain(acted, static e => e.Name == "report-waiting");
        Assert.DoesNotContain(parentActed, static e => e.Name == "report-waiting");
        var ev = Assert.Single(plain, static e => e.Name == "report-waiting");
        Assert.Contains("<ah> msg ack 20261021-120000-aaaa --cwd <abs cwd>", ev.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1, "a")] // nearest non-match: a brief for the same item sent before the report
    [InlineData(6, "b")] // nearest non-match: a brief for another item sent after it
    public void NegativeABriefBeforeTheReportOrForAnotherItemStillRaisesReportWaiting(double briefAt, string briefItem)
    {
        var entry = Item("a", state: "reported", holder: "impl-1", refs: ["20261021-120000-aaaa"]);

        var events = Run(11, [entry], Team(Member("impl-1")), [Dispatch("impl-1", open: true, createdAt: briefAt) with { Item = briefItem }]);

        Assert.Contains(events, static e => e.Name == "report-waiting");
    }

    [Fact]
    public void AReportWaitingWithNoRequestNamesChecklistDoneAndAnActedOneIsNotRelistedAsStillWaiting()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var remindAt = new Dictionary<string, double>(StringComparer.Ordinal);
        var reported = Item("a", state: "reported", holder: "impl-1");

        var first = Assert.Single(Remind(10, [reported], told, remindAt));
        var later = QueueEvents.Evaluate("s1", Ms(31), [Team(Member("impl-1"))], [Dispatch("impl-1", open: true, createdAt: 12) with { Item = "a" }], _ => [reported], _ => false, told, out _, remindAt: remindAt);

        Assert.Contains("<ah> roster checklist done _run/a --cwd <abs cwd>", first.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(later, static e => e.Name is "report-waiting" or "work-still-waiting");
    }

    [Fact]
    public void AReportWhoseRequestWasAckedAfterItWasReportedIsNotHeldOrRelisted()
    {
        const string request = "20261021-120000-aaaa";
        var told = new HashSet<string>(StringComparer.Ordinal);
        var remindAt = new Dictionary<string, double>(StringComparer.Ordinal);
        var reported = Item("a", state: "reported", holder: "impl-1", refs: [request]);
        Func<string, double, bool> AckedAt(double minute) => (r, sinceMs) => r == request && Ms(minute) > sinceMs;

        Assert.Equal("report-waiting", Assert.Single(Remind(10, [reported], told, remindAt)).Name);
        var later = QueueEvents.Evaluate("s1", Ms(31), [Team(Member("impl-1"))], [], _ => [reported], _ => false, told, out _, remindAt: remindAt, ackedAfter: AckedAt(12));
        // nearest non-match: an ack from before the row was reported does not settle it
        var early = QueueEvents.Evaluate("s1", Ms(10), [Team(Member("impl-1"))], [], _ => [reported], _ => false, new HashSet<string>(), out _, ackedAfter: AckedAt(-1));

        Assert.DoesNotContain(later, static e => e.Name is "report-waiting" or "work-still-waiting");
        Assert.Contains(early, static e => e.Name == "report-waiting");
    }

    [Theory]
    [InlineData("reported", 9)]
    [InlineData("in_review", 30)]
    public void NegativeAReportedRowUnderTenMinutesOrARowInReviewRaisesNoReportWaiting(string state, double now)
    {
        var events = Run(now, [Item("a", state: state, holder: "impl-1")], Team(Member("impl-1")));

        Assert.DoesNotContain(events, static e => e.Name == "report-waiting");
    }

    private static IReadOnlyList<WatchEvent> Remind(double minutes, IReadOnlyList<ChecklistEntry> entries, HashSet<string> told, Dictionary<string, double> remindAt)
    {
        var events = QueueEvents.Evaluate("s1", Ms(minutes), [Team(Member("impl-1"))], [], _ => entries, _ => false, told, out var keys, remindAt: remindAt);
        foreach (var key in keys.Values)
        {
            _ = told.Add(key);
        }

        foreach (var ev in events.Where(static e => e.Name == "work-still-waiting"))
        {
            remindAt[QueueEvents.UnstaffedTeamKey("s1", ev.Team)] = Ms(minutes);
        }

        return events;
    }

    [Fact]
    public void AToldReportWaitingStillTrueTwentyMinutesOnIsListedOnceInWorkStillWaitingAndNotAfterTheRowIsDone()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var remindAt = new Dictionary<string, double>(StringComparer.Ordinal);
        var reported = Item("a", state: "reported", holder: "impl-1");

        Assert.Equal("report-waiting", Assert.Single(Remind(10, [reported], told, remindAt)).Name);
        Assert.Empty(Remind(11, [reported], told, remindAt));
        Assert.Empty(Remind(30, [reported], told, remindAt));
        var still = Assert.Single(Remind(31, [reported], told, remindAt));
        Assert.Equal("work-still-waiting", still.Name);
        Assert.Contains("report-waiting _run/a", still.Text, StringComparison.Ordinal);
        Assert.Empty(Remind(40, [reported], told, remindAt));
        Assert.Equal("work-still-waiting", Assert.Single(Remind(51, [reported], told, remindAt)).Name);

        var done = Item("a", state: "done", holder: "impl-1", queuedAt: 52);
        Assert.Empty(Remind(52, [done], told, remindAt));
        Assert.Empty(Remind(80, [done], told, remindAt));
    }

    [Fact]
    public void WorkStillWaitingNamesARowWhoseIdHoldsABarWhole()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var remindAt = new Dictionary<string, double>(StringComparer.Ordinal);
        var reported = Item("a|b", state: "reported", holder: "impl-1");

        _ = Remind(10, [reported], told, remindAt);
        _ = Remind(11, [reported], told, remindAt);
        var still = Assert.Single(Remind(31, [reported], told, remindAt));

        Assert.Equal("ahd alarm: work-still-waiting — still waiting on you: report-waiting _run/a|b", still.Text);
    }

    [Fact]
    public void WorkStillWaitingNeverListsIdleCapacityAndIsNotRaisedWithNothingOutstanding()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var remindAt = new Dictionary<string, double>(StringComparer.Ordinal);
        var idleAt = new Dictionary<string, (double At, string Signature)>(StringComparer.Ordinal);
        IReadOnlyList<WatchEvent> Tick(double minutes, OwnedTeam team, params ChecklistEntry[] entries)
        {
            var events = QueueEvents.Evaluate("s1", Ms(minutes), [team], [], _ => entries, _ => false, told, out var keys,
                readyBacklog: _ => [new ReadyBacklogItem("b260", "Ready work", "now", 1)], idleCapacityAt: idleAt, remindAt: remindAt);
            foreach (var key in keys.Values)
            {
                _ = told.Add(key);
            }

            foreach (var ev in events)
            {
                if (ev.Name == "idle-capacity")
                {
                    idleAt[QueueEvents.UnstaffedTeamKey("s1", ev.Team)] = (Ms(minutes), QueueEvents.IdleCapacitySignature(ev));
                }
                else if (ev.Name == "work-still-waiting")
                {
                    remindAt[QueueEvents.UnstaffedTeamKey("s1", ev.Team)] = Ms(minutes);
                }
            }

            return events;
        }

        // idle-capacity alone for an hour, with a member working: told once, never reminded
        var busy = Team(Member("impl-1"), Member("impl-2", activity: "working"));
        Assert.Equal("idle-capacity", Assert.Single(Tick(11, busy)).Name);
        foreach (var minutes in new[] { 12.0, 32, 52, 71 })
        {
            Assert.Empty(Tick(minutes, busy));
        }

        Assert.Empty(remindAt);

        // idle-capacity with a told report-waiting: the reminder at 20 minutes lists the report only
        var reported = Item("a", state: "reported", holder: "impl-2", queuedAt: 60);
        Assert.Equal("report-waiting", Assert.Single(Tick(72, busy, reported)).Name);
        Assert.Empty(Tick(73, busy, reported));
        var still = Assert.Single(Tick(93, busy, reported));
        Assert.Equal("ahd alarm: work-still-waiting — still waiting on you: report-waiting _run/a", still.Text);

        // negative: the only open row waits on the user and nothing is in flight, so nothing is outstanding and no reminder runs
        told.Clear();
        remindAt.Clear();
        idleAt.Clear();
        var idle = Team(Member("impl-1"));
        var userRow = Item("u", state: "waiting_user", holder: "impl-1");
        Assert.Equal("idle-capacity", Assert.Single(Tick(11, idle, userRow)).Name);
        Assert.Empty(Tick(12, idle, userRow));
        Assert.Empty(Tick(40, idle, userRow));
        Assert.Empty(remindAt);

        // ah2-1194 S9: an unshipped row waits on a merge or the user, so it is not outstanding either
        told.Clear();
        remindAt.Clear();
        idleAt.Clear();
        var unshippedRow = Item("h", state: "unshipped", holder: "impl-1");
        Assert.Equal("idle-capacity", Assert.Single(Tick(11, idle, unshippedRow)).Name);
        Assert.Empty(Tick(12, idle, unshippedRow));
        Assert.Empty(Tick(40, idle, unshippedRow));
        Assert.Empty(remindAt);
    }

    [Fact]
    public void IdleMembersWhoseOnlyOpenItemIsUnshippedRaiseNoAlarmAndNegativeAQueuedOneStalls()
    {
        IReadOnlyList<WatchEvent> Tick(string state) => QueueEvents.Evaluate("s1", Ms(40), [Team(Member("impl-1"))], [], _ => [Item("h", state: state, role: "implementor")], _ => false,
            new HashSet<string>(StringComparer.Ordinal), out _, readyBacklog: _ => [], idleCapacityAt: new Dictionary<string, (double At, string Signature)>(StringComparer.Ordinal), remindAt: new Dictionary<string, double>(StringComparer.Ordinal));
        Assert.Empty(Tick("unshipped"));
        Assert.NotEmpty(Tick("next"));
    }

    [Fact]
    public void NegativeWorkStillWaitingNeverListsAConditionNotYetTold()
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        var remindAt = new Dictionary<string, double>(StringComparer.Ordinal);
        var reported = Item("a", state: "reported", holder: "impl-1");

        // the first tell's mail failed, so the condition was never told: nothing is reminded however long it holds
        _ = QueueEvents.Evaluate("s1", Ms(10), [Team(Member("impl-1"))], [], _ => [reported], _ => false, told, out _, remindAt: remindAt);
        var later = QueueEvents.Evaluate("s1", Ms(40), [Team(Member("impl-1"))], [], _ => [reported], _ => false, told, out _, remindAt: remindAt);

        Assert.DoesNotContain(later, static e => e.Name == "work-still-waiting");
        Assert.Empty(remindAt);
    }
}
