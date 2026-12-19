using System.Runtime.Versioning;
using Ah.Core.Json;
using Ah.Hierarchy;

namespace Ah.Mesh.Tests;

/// <summary>S2: what the on-duty deputy cannot handle reaches the chief at <c>chief@T</c>, and only urgent items there ring.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class DeputyRoutingTests
{
    private const double T0 = MailDoorbellTests.T0;

    private sealed class Liveness(bool live) : IMemberLiveness
    {
        public MemberRegistrationLiveness? ForMember(string memberName, string team) => memberName == "tm-dep" ? new("dep-s", live, "test") : null;

        public bool PidIdentityLive(int pid, string? recordedStart) => pid != GonePid;
    }

    private const int GonePid = 2147483000;

    private const string OnDuty = "{\"members\":[{\"name\":\"tm-dep\",\"role\":\"deputy-chief\"}],\"orchestrator\":{\"pid\":1,\"session_id\":\"chief-s\"},\"duty\":{\"deputy\":\"tm-dep\",\"since\":\"2020-01-01T00:00:00.000Z\"}}\n";

    private static (MailDoorbellTests.Rig Rig, string Hier) Make(bool live)
    {
        var rig = new MailDoorbellTests.Rig();
        Directory.CreateDirectory(rig.Root + "/h/teams");
        File.WriteAllText(rig.Root + "/h/teams/tm.json", OnDuty);
        rig.Fx.Hierarchy.Core.Liveness = new Liveness(live);
        return (rig, rig.Root + "/h");
    }

    private static List<JsonValue> Box(MailDoorbellTests.Rig rig, string hier, string name) =>
        [.. rig.Fx.Mailbox.ReadEntries(rig.Fx.Mailbox.BoxDirFor(hier + "/teams/tm.json", name)).Entries];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDeputysUnackedMailGoesToTheChiefAfterTheReRingsOnlyWhileItIsLive(bool live)
    {
        var (rig, hier) = Make(live);
        rig.Add("n1", T0 - 60_000);
        rig.Add("n2", T0 - 59_000);
        _ = rig.Decide(T0, hier: hier);
        for (var i = 1; i <= 3; i++)
        {
            _ = rig.Decide(T0 + (i * 30_000), hier: hier);
        }

        var escalated = rig.Decide(T0 + 120_000, hier: hier);

        Assert.Equal(live, escalated.Escalation is null);
        Assert.Equal(live ? 1 : 0, Box(rig, hier, "chief").Count(e => e.Member("event")?.AsString() == "mail-unacked"));
    }

    /// <summary>lane-spawn slice 2: orchestrator@T is held by the live deputy on duty; negative: a dead deputy or no duty gives the recorded Orchestrator.</summary>
    [Theory]
    [InlineData(true, true, "dep-s")]
    [InlineData(true, false, "chief-s")]
    [InlineData(false, true, "chief-s")]
    public void TheOrchestratorNowIsTheLiveDeputyOnDutyElseTheRecordedOrchestrator(bool duty, bool live, string expected)
    {
        var (rig, hier) = Make(live);
        if (!duty)
        {
            File.WriteAllText(hier + "/teams/tm.json", OnDuty.Replace(",\"duty\":{\"deputy\":\"tm-dep\",\"since\":\"2020-01-01T00:00:00.000Z\"}", string.Empty, StringComparison.Ordinal));
        }

        var holder = rig.Fx.Mailbox.OrchestratorNow(hier + "/teams/tm.json", "tm");

        Assert.Equal(expected, holder?.SessionId);
        Assert.Equal(duty && live, holder?.OnDuty);
        Assert.Equal("orchestrator@tm", holder?.Address);
    }

    [Theory]
    [InlineData("member-blocked", "orchestrator")]
    [InlineData("step-needs-user", "chief")]
    [InlineData("member-down", "orchestrator")]
    public void AStepNeedingTheUserGoesStraightToTheChiefAndOtherEventsStayWithTheDeputy(string ev, string box)
    {
        var (rig, hier) = Make(live: true);

        Assert.True(rig.Fx.Mailbox.Send(MeshModule.EventRequest("orchestrator@tm", "ahd", hier, hier, ev, "x")).Ok);

        Assert.Single(Box(rig, hier, box));
    }

    /// <summary>ah2-1417 (adr-115): on duty, a report whose response says <c>to: chief</c> lands in chief@T only; negative: <c>to: orchestrator</c> stays with the deputy. ah2-1426 (adr-116): a lane lead's report (<c>from: sub-orchestrator</c>) stays with the deputy.</summary>
    [Theory]
    [InlineData("chief", "implementor", "chief", "orchestrator")]
    [InlineData("orchestrator", "implementor", "orchestrator", "chief")]
    [InlineData("chief", "sub-orchestrator", "orchestrator", "chief")]
    public void OnDutyAReportAnsweringTheChiefGoesToTheChiefBoxOnly(string responseTo, string responseFrom, string box, string empty)
    {
        var (rig, hier) = Make(live: true);
        Directory.CreateDirectory(hier + "/msgs");
        var response = $"{hier}/msgs/20260101-000000-aa11--{responseTo}--work--response.md";
        File.WriteAllText(response, $"---\nid: 20260101-000000-aa11\ntype: response\nto: {responseTo}\nfrom: {responseFrom}\nteam: tm\n---\n\n## [0] tldr\n- [1] status: DONE\n");

        Assert.True(rig.Fx.Mailbox.Send(new JsonObject { ["to"] = "orchestrator@tm", ["from"] = "impl@tm", ["kind"] = "report", ["ref"] = response, ["cwd"] = hier, ["hierarchy_dir"] = hier }).Ok);

        Assert.Single(Box(rig, hier, box));
        Assert.Empty(Box(rig, hier, empty));
    }

    [Fact]
    public void OnDutyAStandardItemInTheChiefBoxDoesNotRingButAnUrgentOneDoes()
    {
        var (rig, hier) = Make(live: true);
        var teamFile = hier + "/teams/tm.json";
        var chief = rig.Fx.Mailbox.BoxDirFor(teamFile, "chief");
        Assert.True(rig.Fx.Mailbox.WriteRegistration(new RegistrationWrite(MailDoorbellTests.Session, [new BoxRef("chief@tm", chief)], teamFile, "claude", Environment.ProcessId, PidStart: rig.Fx.OwnStart, Bound: true)));
        Directory.CreateDirectory(chief);
        void Put(string id, string kind, string text) => File.AppendAllText(chief + "/entries.jsonl", JsonText.Stringify(new JsonObject
        {
            ["id"] = id, ["kind"] = kind, ["from"] = "tm-dep", ["to"] = "chief@tm", ["created"] = MailDoorbellTests.Rig.Iso(T0 - 60_000), ["text"] = text, ["route"] = "pull",
        }, 0) + "\n");

        Put("1789999940000-a", "report", "30-minute note");
        Assert.Null(rig.Decide(T0, hier: hier).Ring);

        Put("1789999940001-b", "note", "QUESTION: ship the hotfix now? default: wait");
        Assert.NotNull(rig.Decide(T0 + 1, hier: hier).Ring);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnDutyTheSecondWindowCopyRingsTheChiefAndAPlainMemberWaitingDoesNot(bool copy)
    {
        var (rig, hier) = Make(live: true);
        var teamFile = hier + "/teams/tm.json";
        var chief = rig.Fx.Mailbox.BoxDirFor(teamFile, "chief");
        Assert.True(rig.Fx.Mailbox.WriteRegistration(new RegistrationWrite(MailDoorbellTests.Session, [new BoxRef("chief@tm", chief)], teamFile, "claude", Environment.ProcessId, PidStart: rig.Fx.OwnStart, Bound: true)));
        Directory.CreateDirectory(chief);
        var data = new JsonObject { ["item"] = "_run/a", ["member"] = "impl-1" };
        if (copy)
        {
            data["copy"] = true;
        }

        File.WriteAllText(chief + "/entries.jsonl", JsonText.Stringify(new JsonObject
        {
            ["id"] = "1789999940000-a", ["kind"] = "event", ["event"] = "member-waiting", ["from"] = "ahd", ["to"] = "chief@tm", ["created"] = MailDoorbellTests.Rig.Iso(T0 - 60_000), ["text"] = "waited 20m", ["route"] = "pull", ["data"] = data,
        }, 0) + "\n");

        Assert.Equal(copy, rig.Decide(T0, hier: hier).Ring is not null);
    }

    private static void Register(MailDoorbellTests.Rig rig, string teamFile, string session, string address, int? pid = null, string? dir = null) =>
        Assert.True(rig.Fx.Mailbox.WriteRegistration(new RegistrationWrite(
            session, [new BoxRef(address, dir ?? rig.Fx.Mailbox.BoxDirFor(teamFile, address.Split('@')[0]))], teamFile, "claude", pid ?? Environment.ProcessId, PidStart: pid is null ? rig.Fx.OwnStart : null, Bound: true)));

    /// <summary>b587: the chief's plain note to <c>orchestrator@tm</c> lands in the box the deputy got with duty and rings the idle deputy in the quiet window, never the chief.</summary>
    [Fact]
    public void TheChiefsPlainNoteReachesAndRingsTheIdleDeputyOnDutyAndNotTheChief()
    {
        var (rig, hier) = Make(live: true);
        var teamFile = hier + "/teams/tm.json";
        Register(rig, teamFile, MailDoorbellTests.Session, "chief@tm");
        Register(rig, teamFile, "dep-s", "tm-dep@tm");
        Assert.Equal(1, rig.Fx.Mailbox.SetDutyBox("tm-dep@tm", teamFile, "tm", add: true));
        rig.Fx.Mailbox.WriteHeartbeat(rig.Fx.Mailbox.BoxDirFor(teamFile, "orchestrator"), MailDue.Adapter, "dep-s", 5000);

        Assert.True(rig.Fx.Mailbox.Send(new JsonObject { ["to"] = "orchestrator@tm", ["from"] = "chief@tm", ["session_id"] = MailDoorbellTests.Session, ["kind"] = "note", ["text"] = "take the next item", ["cwd"] = hier, ["hierarchy_dir"] = hier }).Ok);

        Assert.Single(Box(rig, hier, "orchestrator"));
        var rungAt = T0 + IMailCore.DoorbellQuietMs;
        Assert.NotNull(rig.Bell.Decide(new DoorbellRequest("dep-s", rungAt, null, new Dictionary<string, HandedState>(), DoorbellCarrier.Prompt) { HierarchyDir = hier }).Ring);
        Assert.Null(rig.Decide(rungAt, hier: hier).Ring);
    }

    /// <summary>
    /// b587: a send to <c>orchestrator@tm</c> that no live session can take says so. Negatives: a live holder, a chief that takes the box
    /// back from its dead deputy, a fresh poll on the box, and <c>chief@tm</c> keep the plugin-prompt line.
    /// </summary>
    [Theory]
    [InlineData("none", true)]
    [InlineData("gone", true)]
    [InlineData("other-team-file", true)]
    [InlineData("live", false)]
    [InlineData("chief-takes-back", false)]
    [InlineData("fresh-poll", false)]
    [InlineData("chief-address", false)]
    public void ASendToTheOrchestratorSaysWhenNoLiveSessionHoldsTheBox(string state, bool queued)
    {
        var (rig, hier) = Make(live: false);
        File.WriteAllText(rig.Home + "/agent-hierarchy.json", "{\"single_carrier\":true}\n");
        var teamFile = hier + "/teams/tm.json";
        _ = rig.Fx.Mailbox.RemoveRegistration(MailDoorbellTests.Session);
        switch (state)
        {
            case "gone":
                Register(rig, teamFile, "s2", "orchestrator@tm", pid: GonePid);
                break;
            case "other-team-file":
                Register(rig, teamFile, "s2", "orchestrator@tm", dir: rig.Dir("orchestrator"));
                break;
            case "live":
                Register(rig, teamFile, "s2", "orchestrator@tm");
                break;
            case "chief-takes-back":
                Register(rig, teamFile, "s2", "chief@tm");
                break;
            case "fresh-poll":
                rig.Fx.Mailbox.WriteHeartbeat(rig.Fx.Mailbox.BoxDirFor(teamFile, "orchestrator"), MailDue.Adapter, "s2", 5000);
                break;
        }

        var to = state == "chief-address" ? "chief@tm" : "orchestrator@tm";
        var sent = rig.Fx.Mailbox.Send(new JsonObject { ["id"] = "e1", ["to"] = to, ["from"] = "user", ["kind"] = "note", ["text"] = "hello", ["cwd"] = hier, ["hierarchy_dir"] = hier });

        Assert.True(sent.Ok);
        Assert.Equal(
            queued
                ? "delivery: queued — no live session holds orchestrator@tm now; ah delivers it when one registers; check with ah msg status e1; nothing to send now"
                : "delivery: plugin prompt — nothing more to do",
            rig.Fx.Mailbox.RenderSend(sent.Value!).Split('\n')[1]);
    }
}
