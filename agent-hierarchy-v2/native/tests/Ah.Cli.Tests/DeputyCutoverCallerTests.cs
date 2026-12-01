using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.Mesh;

namespace Ah.Cli.Tests;

/// <summary>C1: the live deputy on duty is classified from the record's duty and its member row, and decides as the chief does (adr-58).</summary>
public sealed class DeputyCutoverCallerTests
{
    private const string TeamFile = "/h/.claude/agent-hierarchy/teams/tm.json";

    private sealed class Facts(JsonValue record) : ICutoverFacts
    {
        public string? TeamFileEntry(string sessionId, string address) => TeamFile;

        public JsonValue ReadTeamFile(string path) => record;

        public bool ProcessIs(int pid, string pidStart) => pidStart == "start-" + pid;

        public bool IsMemberProcess(int pid) => pid == 20;

        public bool ManagerNamesLane(string hierDir, string team) => false;
    }

    private static JsonValue Team(string deputy) => JsonText.Parse(
        "{\"orchestrator\":{\"pid\":10,\"pid_start\":\"start-10\"},\"duty\":{\"deputy\":\"" + deputy + "\"},"
        + "\"members\":[{\"name\":\"tm-dep\",\"pid\":20,\"pid_start\":\"start-20\"},{\"name\":\"tm-imp\",\"pid\":30,\"pid_start\":\"start-30\"}]}");

    private static CutoverCaller Classify(int pid, string deputy = "tm-dep") =>
        CutoverCallers.Classify(new CallerPrincipal(PrincipalKind.Session, [new SessionRegistration("s", pid, "start-" + pid, ["orchestrator@tm"])]), new Facts(Team(deputy)));

    [Fact]
    public void TheLiveDeputyIsTheDeputyChiefOfItsTeamAndDecidesThere()
    {
        var caller = Classify(20);

        Assert.Equal(CutoverCallerKind.DeputyChief, caller.Kind);
        Assert.True(caller.MayChangeAuthority);
        Assert.Null(DecisionProof.Judge(caller, "tm", memberOfAnchorTeam: true).Code);
        Assert.Equal(DecisionProof.NotTheRunOrchestrator, DecisionProof.Judge(caller, "other", memberOfAnchorTeam: false).Code);
    }

    [Fact]
    public void NegativeAnotherMemberOrADutyNamingAnotherRowIsAMember()
    {
        Assert.Equal(CutoverCallerKind.Member, Classify(30).Kind);
        Assert.Equal(CutoverCallerKind.Member, Classify(20, deputy: "tm-imp").Kind);
    }

    /// <summary>adr-58: the new rights are the live duty row's alone. The same session after duty off, and a duty naming a dead row, change no authority.</summary>
    [Fact]
    public void NegativeOffDutyOrADutyNamingADeadRowMayNotChangeAuthority()
    {
        var offDuty = Classify(20, deputy: string.Empty);
        Assert.Equal(CutoverCallerKind.Member, offDuty.Kind);
        Assert.False(offDuty.MayChangeAuthority);

        // the row duty names records another start: that process is gone and pid 20 is someone else
        var deadRow = JsonText.Parse(
            "{\"orchestrator\":{\"pid\":10,\"pid_start\":\"start-10\"},\"duty\":{\"deputy\":\"tm-dep\"},\"members\":[{\"name\":\"tm-dep\",\"pid\":20,\"pid_start\":\"start-gone\"}]}");
        var dead = CutoverCallers.Classify(new CallerPrincipal(PrincipalKind.Session, [new SessionRegistration("s", 20, "start-20", ["orchestrator@tm"])]), new Facts(deadRow));
        Assert.Equal(CutoverCallerKind.Member, dead.Kind);
        Assert.False(dead.MayChangeAuthority);
    }

    /// <summary>Facts whose registration has a team_files entry only under <paramref name="key"/>.</summary>
    private sealed class KeyedFacts(JsonValue record, string key) : ICutoverFacts
    {
        public string? TeamFileEntry(string sessionId, string address) => address == key ? TeamFile : null;

        public JsonValue ReadTeamFile(string path) => record;

        public bool ProcessIs(int pid, string pidStart) => pidStart == "start-" + pid;

        public bool IsMemberProcess(int pid) => pid is 20 or 30;

        public bool ManagerNamesLane(string hierDir, string team) => false;
    }

    private static CutoverCaller ClassifyChief(int pid, JsonValue? record = null, string key = "chief@tm") =>
        CutoverCallers.Classify(new CallerPrincipal(PrincipalKind.Session, [new SessionRegistration("s", pid, "start-" + pid, ["chief@tm"])]), new KeyedFacts(record ?? Team("tm-dep"), key));

    [Fact]
    public void TheChiefBesideALiveDeputyHoldingOnlyChiefIsTheTopOrchestratorOfItsTeam()
    {
        var caller = ClassifyChief(10);

        Assert.Equal(CutoverCallerKind.TopOrchestrator, caller.Kind);
        Assert.Equal("orchestrator@tm", caller.Detail);
        Assert.True(caller.MayChangeAuthority);
        Assert.Equal("tm", DecisionProof.TeamOf(caller.Detail));
    }

    [Fact]
    public void NegativeAChiefClaimTheRecordDoesNotNameIsNoTopOrchestrator()
    {
        // the record names pid 10 as its Orchestrator: a member (30) or an outsider (99) claiming chief@tm is refused
        Assert.Equal(CutoverCallerKind.Member, ClassifyChief(30).Kind);
        Assert.False(ClassifyChief(30).MayChangeAuthority);
        Assert.Equal(CutoverCallerKind.Member, ClassifyChief(99).Kind);
        // the right pid with another start time is another process
        var otherStart = JsonText.Parse("{\"orchestrator\":{\"pid\":10,\"pid_start\":\"start-other\"},\"members\":[]}");
        Assert.Equal(CutoverCallerKind.Member, ClassifyChief(10, otherStart).Kind);
    }

    [Fact]
    public void NegativeAChiefClaimWithNoEntryUnderItsOwnAddressOrAnUnreadableRecordIsUnknown()
    {
        Assert.Equal(CutoverCallerKind.Unknown, ClassifyChief(10, key: "orchestrator@tm").Kind);
        Assert.Equal(CutoverCallerKind.Unknown, ClassifyChief(10, JsonValue.Null).Kind);
    }

    [Fact]
    public void ASessionWithNoAddressThatIsNoMemberProcessIsTheTopOrchestrator()
    {
        CutoverCaller Of(int pid, params string[] addresses) =>
            CutoverCallers.Classify(new CallerPrincipal(PrincipalKind.Session, [new SessionRegistration("s", pid, "start-" + pid, addresses)]), new Facts(Team("tm-dep")));

        Assert.True(Of(99).MayChangeAuthority);
        Assert.Equal(CutoverCallerKind.TopOrchestrator, Of(99).Kind);
        Assert.Equal(CutoverCallerKind.Member, Of(20).Kind); // a member process with no address stays a member
        Assert.Equal(CutoverCallerKind.Member, Of(99, "tm-imp@tm").Kind); // a member address stays a member
    }
}
