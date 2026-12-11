using Ah.Cli.Composition;
using Ah.Commands;
using Ah.Core.Json;
using Ah.Hierarchy;

namespace Ah.Cli.Tests;

/// <summary>Dismissing the deputy on duty clears <c>duty</c> before its row goes; duty off hands the deputy's checklist items to the Orchestrator.</summary>
public sealed partial class RosterTeamVerbTests
{
    private const string DeputyRow = "{\"role\":\"deputy-chief\",\"name\":\"proj-deputy-chief\",\"route\":\"peer\",\"transport_id\":\"%3\",\"model\":\"sonnet\"}";

    private void WriteTeamWithDeputy(bool onDuty) =>
        WriteTeam("proj", LiveTeamJson("tmux", TwoPeers + "," + DeputyRow).TrimEnd('}')
            + (onDuty ? ",\"duty\":{\"deputy\":\"proj-deputy-chief\",\"since\":\"2026-11-08T00:00:00.000Z\",\"cause\":\"duty on\"}}" : "}"));

    /// <summary>
    /// ah2-1532 (Amendment 2): a deputy whose row has no session and pid gets orchestrator@proj in its registration on duty on, so a prompt
    /// carrying an entry of that box acks it on receipt; duty off takes the box away. Nearest non-match: another member's registration
    /// never gains the box.
    /// </summary>
    [Fact]
    public void DutyOnWritesTheOrchestratorBoxIntoTheDeputysRegistrationAndDutyOffRemovesItAndNegativeAPeerNeverGainsIt()
    {
        WriteTeamWithDeputy(onDuty: false);
        _exposeMailbox = true;
        ServiceGraph? graph = null;
        _seedGraph = g =>
        {
            if (graph is null)
            {
                FakeRunner.RegisterSelf(g.Mailbox, "s-dep", TeamPath("proj"), "proj-deputy-chief@proj");
                FakeRunner.RegisterSelf(g.Mailbox, "s-impl", TeamPath("proj"), "proj-implementor@proj");
            }

            graph = g;
        };
        List<string> Held(string session) => [.. graph!.Mailbox.RegistrationBoxes(graph.Mailbox.ReadRegistration(session) ?? new JsonObject()).Select(static b => b.Address)];

        var (on, _, onErr) = Roster("duty", "on", "proj-deputy-chief", "--team", "proj");
        var heldOn = Held("s-dep");
        var peerOn = Held("s-impl");
        var box = graph!.Mailbox.BoxDirFor(TeamPath("proj"), "orchestrator");
        Assert.True(graph.Mailbox.AppendEntry(box, new JsonObject { ["v"] = 1, ["id"] = "o-1", ["kind"] = "note", ["from"] = "chief@proj", ["to"] = "orchestrator@proj", ["created"] = "2026-11-08T00:00:00+00:00", ["text"] = "for the deputy", ["route"] = "fallback" }).Ok);
        var hooks = Ah.Mesh.MeshModule.CreateMailboxHooks(graph.Mailbox, Ah.Mesh.MeshModule.CreateRelayObligations(graph.Mailbox, graph.Hierarchy), graph.Hierarchy, new Ah.TestKit.FakeClock(DateTimeOffset.UtcNow));
        _ = hooks.AckFromPrompt("s-dep", "ah mail for proj-deputy-chief@proj (1):\n- note from chief@proj\n[ah-entry o-1 to orchestrator@proj]");
        var acked = graph.Mailbox.IsAcked(box, "o-1");
        var (off, _, offErr) = Roster("duty", "off", "--team", "proj");

        Assert.True(on == 0, onErr);
        Assert.Contains("orchestrator@proj", heldOn);
        Assert.Contains("proj-deputy-chief@proj", heldOn);
        Assert.DoesNotContain("orchestrator@proj", peerOn);
        Assert.True(acked);
        Assert.True(off == 0, offErr);
        Assert.Equal(["proj-deputy-chief@proj"], Held("s-dep"));
    }

    /// <summary>
    /// ah2-1542: a deputy whose row records a session and pid, and whose own registration is bound, reads orchestrator@proj as soon as duty
    /// on returns, before it checks in again. Nearest non-match: after duty off the box is gone from its registration.
    /// </summary>
    [Fact]
    public void DutyOnGivesARegisteredDeputyWithASessionOnItsRowTheOrchestratorBoxBeforeItChecksInAndNegativeDutyOffTakesItAway()
    {
        WriteTeam("proj", LiveTeamJson("tmux", TwoPeers + "," + DeputyRow.Replace("\"route\"", $"\"session_id\":\"s-dep\",\"pid\":{Self},\"pid_start\":\"{SelfStart}\",\"route\"", StringComparison.Ordinal)));
        _exposeMailbox = true;
        ServiceGraph? graph = null;
        _seedGraph = g =>
        {
            if (graph is null)
            {
                FakeRunner.RegisterSelf(g.Mailbox, "s-dep", TeamPath("proj"), "proj-deputy-chief@proj");
            }

            graph = g;
        };
        List<string> Held() => [.. graph!.Mailbox.RegistrationBoxes(graph.Mailbox.ReadRegistration("s-dep") ?? new JsonObject()).Select(static b => b.Address)];

        var (on, _, onErr) = Roster("duty", "on", "proj-deputy-chief", "--team", "proj");
        var heldOn = Held();
        var (off, _, offErr) = Roster("duty", "off", "--team", "proj");

        Assert.True(on == 0, onErr);
        Assert.Contains("orchestrator@proj", heldOn);
        Assert.True(off == 0, offErr);
        Assert.DoesNotContain("orchestrator@proj", Held());
    }

    [Fact]
    public void DismissingTheDeputyOnDutyClearsTheDuty()
    {
        WriteTeamWithDeputy(onDuty: true);
        var token = TokenOf(Roster("dismiss", "proj-deputy-chief", "--plan", "--team", "proj").Stdout);

        var (code, _, err) = Roster("dismiss", "proj-deputy-chief", "--close", "--confirm", "--plan-token", token, "--team", "proj");

        Assert.True(code == 0, err);
        Assert.Null(JsonText.Parse(_sandbox.TeamText(TeamPath("proj"))).Member("duty"));
    }

    /// <summary>deputy-parity §5.3: duty on tells the deputy with one event to its member address; duty off tells it again. Negative: an off with no deputy on duty tells no one.</summary>
    [Fact]
    public void DutyOnAndOffEachTellTheDeputyOnceAndANoOpOffTellsNoOne()
    {
        WriteTeamWithDeputy(onDuty: false);
        var mail = new RecordingMail();
        _eventMail = mail;

        Assert.Equal(0, Roster("duty", "off", "--team", "proj").Code);
        Assert.Empty(mail.Sent);

        var (code, _, err) = Roster("duty", "on", "proj-deputy-chief", "--team", "proj");
        Assert.True(code == 0, err);
        var told = Assert.Single(mail.Sent);
        Assert.StartsWith("duty-on:proj:proj-deputy-chief:", told.Id, StringComparison.Ordinal);
        Assert.Equal(["proj-deputy-chief@proj"], told.Recipients);

        Assert.Equal(0, Roster("duty", "off", "--team", "proj").Code);
        Assert.Equal(2, mail.Sent.Count);
        Assert.StartsWith("duty-off:proj:proj-deputy-chief:", mail.Sent[1].Id, StringComparison.Ordinal);
    }

    /// <summary>ah2-1153 (S5): a refused duty-on event's warning carries the refusal's code and message. Negative: zero boxes with no refusal keeps "reached no box".</summary>
    [Theory]
    [InlineData(true, "duty: proj-deputy-chief@proj was not told that its duty is on: ambiguous_address: two files")]
    [InlineData(false, "duty: proj-deputy-chief@proj was not told that its duty is on: the event reached no box")]
    public void ARefusedDutyEventsWarningCarriesTheRefusal(bool refused, string warning)
    {
        WriteTeamWithDeputy(onDuty: false);
        _eventMail = new RefusingMail(refused);

        var (code, stdout, err) = Roster("duty", "on", "proj-deputy-chief", "--team", "proj");

        Assert.True(code == 0, err);
        Assert.Contains(warning, stdout, StringComparison.Ordinal);
        Assert.Equal(refused, stdout.Contains("ambiguous_address", StringComparison.Ordinal));
    }

    private sealed class RefusingMail(bool refused) : IRosterEventMail
    {
        public IReadOnlyList<string> SendEvent(string cwd, string hierarchyDir, string id, string eventName, string text, JsonObject data, IReadOnlyList<string> recipients) => [];

        public EventSent SendEventWithRefusals(string cwd, string hierarchyDir, string id, string eventName, string text, JsonObject data, IReadOnlyList<string> recipients) =>
            new([], refused ? [new EventRefusal(recipients[0], "ambiguous_address", "two files")] : []);
    }

    /// <summary>The checklist the hand-over tests start from: what the deputy holds or its role names, beside the nearest items that must stay.</summary>
    private void SeedDutyChecklist()
    {
        const string Deputy = "proj-deputy-chief";
        var seeded = JobGraph().Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "_run", "orchestrator@proj",
        [
            new PlanInput("run-con", "add", "Run con"), new PlanInput("run-con", "next"), new PlanInput("run-con", "role", Role: "deputy-chief"),
            new PlanInput("held", "add", "Held"), new PlanInput("held", "assign", Holder: Deputy), new PlanInput("held", "start"),
            new PlanInput("ask", "add", "Ask"), new PlanInput("ask", "assign", Holder: Deputy), new PlanInput("ask", "wait-user", Note: "Which?"),
            new PlanInput("lane", "add", "Lane"), new PlanInput("lane", "assign", Holder: "proj-implementor"), new PlanInput("lane", "start"),
            new PlanInput("finished", "add", "Finished"), new PlanInput("finished", "assign", Holder: Deputy), new PlanInput("finished", "done"),
        ]);
        Assert.Null(seeded.Refused);
    }

    private Dictionary<string, PlanItem> DutyItems() =>
        (JobGraph().Hierarchy.Progress.ReadPlan(Hierarchy, "proj", "_run")?.Items ?? []).ToDictionary(static i => i.Item);

    /// <summary>ah2-885 S7: duty off hands over the deputy's open items and every open item of role deputy-chief.</summary>
    [Fact]
    public void DutyOffHandsTheDeputysOpenItemsToTheOrchestratorAndListsThem()
    {
        WriteTeamWithDeputy(onDuty: true);
        SeedDutyChecklist();

        var (code, stdout, err) = Roster("duty", "off", "--team", "proj");

        Assert.True(code == 0, stdout + err);
        var output = JsonText.Parse(stdout);
        Assert.True(output.Member("changed")!.Value.AsBool());
        var handed = output.Member("handed_over")!.Value.AsArray().Select(static k => k.AsString()).ToList();
        Assert.Contains("_run/run-con", handed);
        Assert.Contains("_run/held", handed);
        var items = DutyItems();
        foreach (var id in new[] { "run-con", "held" })
        {
            Assert.Equal("waiting_orch", items[id].State);
            Assert.Equal("orchestrator@proj", items[id].Holder);
            Assert.Equal("take over from proj-deputy-chief: duty off", items[id].Todo);
        }

        // an item waiting on the user keeps waiting on the user; only its holder moves
        Assert.Equal("waiting_user", items["ask"].State);
        Assert.Equal("orchestrator@proj", items["ask"].Holder);
        Assert.Contains("_run/ask", handed);

        // negative: another member's item and the deputy's done item are untouched
        Assert.Equal(("in_progress", "proj-implementor"), (items["lane"].State, items["lane"].Holder));
        Assert.Equal(("done", "proj-deputy-chief"), (items["finished"].State, items["finished"].Holder));
        Assert.DoesNotContain("_run/lane", handed);
        Assert.DoesNotContain("_run/finished", handed);
    }

    /// <summary>ah2-1331: duty off hands back the deputy's live item and leaves its unshipped items, user- or team-decided, as they are.</summary>
    [Fact]
    public void DutyOffSkipsTheDeputysUnshippedItemsWhoeverDecidedThemAndNegativeHandsBackItsInProgressOne()
    {
        const string Deputy = "proj-deputy-chief";
        WriteTeamWithDeputy(onDuty: true);
        var userHold = new UnshipRecord("ah/b", Sha, [Sha], 1, "awaiting-user: X", "rework", "user", null, null);
        Assert.Null(JobGraph().Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "_run", "orchestrator@proj",
        [
            new PlanInput("a", "add", "A"), new PlanInput("a", "assign", Holder: Deputy), new PlanInput("a", "start"),
            new PlanInput("b", "add", "B"), new PlanInput("b", "assign", Holder: Deputy), new PlanInput("b", "unship") { Unshipped = userHold },
            new PlanInput("c", "add", "C"), new PlanInput("c", "assign", Holder: Deputy), new PlanInput("c", "unship") { Unshipped = userHold with { Why = "awaiting-merge", Decider = "team" } },
        ]).Refused);
        var before = DutyItems();

        var (code, stdout, err) = Roster("duty", "off", "--team", "proj");

        Assert.True(code == 0, stdout + err);
        var handed = JsonText.Parse(stdout).Member("handed_over")!.Value.AsArray().Select(static k => k.AsString()).ToList();
        var items = DutyItems();
        Assert.Equal(("waiting_orch", "orchestrator@proj"), (items["a"].State, items["a"].Holder));
        Assert.Contains("_run/a", handed);
        foreach (var id in new[] { "b", "c" })
        {
            Assert.DoesNotContain("_run/" + id, handed);
            Assert.Equal(("unshipped", Deputy), (items[id].State, items[id].Holder));
            Assert.Equal((before[id].Todo, before[id].StateSince, before[id].Unshipped!.Why, before[id].Unshipped!.Decider), (items[id].Todo, items[id].StateSince, items[id].Unshipped!.Why, items[id].Unshipped!.Decider));
        }

        Assert.Equal(("user", "awaiting-user: X"), (items["b"].Unshipped!.Decider, items["b"].Unshipped!.Why));
    }

    /// <summary>ah2-1394: duty off leaves the deputy's reported and approved items as they are and hands back its in-progress one.</summary>
    [Fact]
    public void DutyOffLeavesTheDeputysReportedAndApprovedItemsAndNegativeHandsBackItsInProgressOne()
    {
        const string Deputy = "proj-deputy-chief";
        WriteTeamWithDeputy(onDuty: true);
        Assert.Null(JobGraph().Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "_run", "orchestrator@proj",
        [
            new PlanInput("r", "add", "R"), new PlanInput("r", "assign", Holder: Deputy), new PlanInput("r", "start"), new PlanInput("r", "report"),
            new PlanInput("p", "add", "P"), new PlanInput("p", "assign", Holder: Deputy), new PlanInput("p", "start"), new PlanInput("p", "report"), new PlanInput("p", "approve"),
            new PlanInput("a", "add", "A"), new PlanInput("a", "assign", Holder: Deputy), new PlanInput("a", "start"),
        ]).Refused);
        var before = DutyItems();

        var (code, stdout, err) = Roster("duty", "off", "--team", "proj");

        Assert.True(code == 0, stdout + err);
        var handed = JsonText.Parse(stdout).Member("handed_over")!.Value.AsArray().Select(static k => k.AsString()).ToList();
        var items = DutyItems();
        Assert.Equal(["_run/a"], handed);
        Assert.Equal(("waiting_orch", "orchestrator@proj"), (items["a"].State, items["a"].Holder));
        Assert.Equal(("reported", Deputy), (items["r"].State, items["r"].Holder));
        Assert.Equal(("approved", Deputy), (items["p"].State, items["p"].Holder));
        foreach (var id in new[] { "r", "p" })
        {
            Assert.Equal((before[id].Todo, before[id].StateSince), (items[id].Todo, items[id].StateSince));
        }
    }

    /// <summary>§6: an item already waiting on the Orchestrator and held by the deputy changes holder, keeps its state and gets the take-over todo.</summary>
    [Fact]
    public void DutyOffMovesTheHolderOfAnItemAlreadyWaitingOnTheOrchestratorAndReplacesItsTodo()
    {
        WriteTeamWithDeputy(onDuty: true);
        Assert.Null(JobGraph().Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "_run", "orchestrator@proj",
        [
            new PlanInput("w", "add", "W"), new PlanInput("w", "assign", Holder: "proj-deputy-chief"),
            new PlanInput("w", "wait-orch", Note: "earlier"), new PlanInput("w", "todo", Todo: "answer proj-implementor: STATUS"),
        ]).Refused);
        var since = DutyItems()["w"].StateSince;

        var (code, stdout, err) = Roster("duty", "off", "--team", "proj");

        Assert.True(code == 0, stdout + err);
        var item = DutyItems()["w"];
        Assert.Equal(("waiting_orch", "orchestrator@proj", "take over from proj-deputy-chief: duty off"), (item.State, item.Holder, item.Todo));
        Assert.Equal(since, item.StateSince);
    }

    /// <summary>§6: with progress off for the team, duty off still succeeds, hands nothing over and says so in one warning.</summary>
    [Fact]
    public void DutyOffWithProgressOffStillSucceedsWithOneWarning()
    {
        WriteTeamWithDeputy(onDuty: true);
        SeedDutyChecklist();
        _ = JobGraph().Hierarchy.Progress.SetOff(Hierarchy, "proj", true);

        var (code, stdout, err) = Roster("duty", "off", "--team", "proj");

        Assert.True(code == 0, stdout + err);
        var output = JsonText.Parse(stdout);
        Assert.True(output.Member("changed")!.Value.AsBool());
        Assert.Null(output.Member("handed_over"));
        Assert.Single(output.Member("warnings")!.Value.AsArray(), static w => w.AsString().Contains("progress is off for proj", StringComparison.Ordinal));
        Assert.Equal("proj-deputy-chief", DutyItems()["held"].Holder);
    }

    /// <summary>Negative: duty off with no deputy on duty writes nothing and lists nothing.</summary>
    [Fact]
    public void NegativeDutyOffWithNoDeputyOnDutyHandsNothingOver()
    {
        WriteTeamWithDeputy(onDuty: false);
        SeedDutyChecklist();

        var (code, stdout, err) = Roster("duty", "off", "--team", "proj");

        Assert.True(code == 0, stdout + err);
        Assert.False(JsonText.Parse(stdout).Member("changed")!.Value.AsBool());
        Assert.Null(JsonText.Parse(stdout).Member("handed_over"));
        var items = DutyItems();
        Assert.Equal(("next", null), (items["run-con"].State, items["run-con"].Holder));
        Assert.Equal(("in_progress", "proj-deputy-chief"), (items["held"].State, items["held"].Holder));
    }

    /// <summary>ah2-885 S7: the same hand-over runs when the deputy is dismissed while on duty.</summary>
    [Fact]
    public void DismissingTheDeputyOnDutyHandsItsOpenItemsOver()
    {
        WriteTeamWithDeputy(onDuty: true);
        SeedDutyChecklist();
        var token = TokenOf(Roster("dismiss", "proj-deputy-chief", "--plan", "--team", "proj").Stdout);

        var (code, _, err) = Roster("dismiss", "proj-deputy-chief", "--close", "--confirm", "--plan-token", token, "--team", "proj");

        Assert.True(code == 0, err);
        var items = DutyItems();
        Assert.Equal(("waiting_orch", "orchestrator@proj"), (items["held"].State, items["held"].Holder));
        Assert.Equal(("waiting_orch", "orchestrator@proj"), (items["run-con"].State, items["run-con"].Holder));
    }
}
