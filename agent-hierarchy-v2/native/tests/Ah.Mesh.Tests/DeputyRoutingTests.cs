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

        public bool PidIdentityLive(int pid, string? recordedStart) => true;
    }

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
}
