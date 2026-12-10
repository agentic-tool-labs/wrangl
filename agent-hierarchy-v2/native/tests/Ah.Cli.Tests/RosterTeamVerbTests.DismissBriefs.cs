using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>dismiss --close retires the open briefs to the dismissed member, so nothing keeps timing them.</summary>
public sealed partial class RosterTeamVerbTests
{
    [Fact]
    public void DismissCloseAbandonsTheMembersOpenBriefsButNotAnothersOrARunAnchor()
    {
        _branch = "ah/feature";
        ArrangeImplementor();
        _ = AskRelease("20261016-010000-aaaa", slug: "work");
        _ = AskRelease("20261016-010000-bbbb", member: "proj-other", slug: "work");
        _ = AskRelease("20261016-010000-cccc", slug: Ah.Hierarchy.HierarchyModule.PipelineAnchorSlug);

        var (code, stdout, stderr) = CloseImplementor();

        Assert.True(code == 0, stdout + stderr);
        var closed = JsonText.Parse(stdout).Member("briefs_abandoned")?.AsArray().Select(static id => id.AsString());
        Assert.Equal(["20261016-010000-aaaa"], closed);
    }

    [Fact]
    public void DisbandCloseAbandonsTheClosedMembersOpenBriefsButNotAnothersOrARunAnchor()
    {
        _branch = "ah/feature";
        ArrangeImplementor();
        _ = AskRelease("20261016-010000-aaaa", slug: "work");
        _ = AskRelease("20261016-010000-bbbb", member: "proj-other", slug: "work");
        _ = AskRelease("20261016-010000-cccc", slug: Ah.Hierarchy.HierarchyModule.PipelineAnchorSlug);

        var plan = Roster(["disband", "--team", "proj"]);
        var token = JsonText.Parse(plan.Stdout).Member("close_token") is { IsText: true } t ? t.AsString() : "none";
        var (code, stdout, stderr) = Roster(["disband", "--close", "--confirm", "--plan-token", token, "--team", "proj"]);

        Assert.True(code == 0, stdout + stderr);
        var closed = JsonText.Parse(stdout).Member("briefs_abandoned")?.AsArray().Select(static id => id.AsString());
        Assert.Equal(["20261016-010000-aaaa"], closed);
    }

    /// <summary>
    /// ah2-1509: a new implementor's report on the brief its dismissed predecessor left is recorded as its own, with the abandoner kept.
    /// Negatives: another role's fill on that brief, and the same role's fill on a brief closed superseded, are refused as before.
    /// </summary>
    [Fact]
    public void AReplacementOfTheSameRoleReportsOnTheAbandonedBriefButNoOtherRoleOrClosureIsAccepted()
    {
        _branch = "ah/feature";
        ArrangeImplementor();
        var request = AskRelease("20261016-010000-aaaa", slug: "work");
        _ = AskRelease("20261016-010000-bbbb", member: "proj-implementor-2", slug: "older");
        _ = TestMsgStore.Plant(
            _sandbox.AhHome,
            MsgPath("20261016-010000-bbbb", "orchestrator", "older", "response"),
            "---\nid: 20261016-010000-bbbb\ntype: response\nto: orchestrator\nfrom: implementor\nslug: older\nparent: null\nreason: null\neta: null\nto_name: null\nfrom_name: null\nteam: proj\ncreated: 2026-10-16T01:00:00-04:00\nclosed: true\nclosed_by: orchestrator\nclosed_reason: superseded\n---\n");
        var seeded = false;
        _seedGraph = graph =>
        {
            if (!seeded)
            {
                seeded = true;
                Assert.Null(graph.Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "_run", "orchestrator@proj", [new PlanInput("work", "add", "Do the work")]).Refused);
                Assert.Null(HierarchyModule.ChecklistOnDispatch(graph.Hierarchy.Progress, Hierarchy, "proj", "_run/work", "implementor", "20261016-010000-aaaa", "orchestrator@proj", null));
            }
        };
        Assert.Equal(0, CloseImplementor().Code);
        WriteTeam("proj", LiveTeamJson("tmux", Member("implementor", "proj-implementor-2", "%3") + "," + Member("reviewer", "proj-reviewer", "%4")));

        var otherRole = FillAs("proj-reviewer", "20261016-010000-aaaa", "reviewer");
        var superseded = FillAs("proj-implementor-2", "20261016-010000-bbbb", "implementor");
        var accepted = FillAs("proj-implementor-2", "20261016-010000-aaaa", "implementor");

        Assert.NotEqual(0, otherRole.Code);
        Assert.Contains("is from \"orchestrator\", not \"reviewer\"", otherRole.Stderr, StringComparison.Ordinal);
        Assert.NotEqual(0, superseded.Code);
        Assert.Contains("request-closed", superseded.Stderr, StringComparison.Ordinal);
        Assert.True(accepted.Code == 0, accepted.Stdout + accepted.Stderr);
        var report = File.ReadAllText(MsgPath("20261016-010000-aaaa", "orchestrator", "work", "response"));
        Assert.Contains("\nfrom: implementor\n", report, StringComparison.Ordinal);
        Assert.Contains("\nfrom_name: proj-implementor-2\n", report, StringComparison.Ordinal);
        Assert.Contains("\nabandoned_by: dismiss of " + Impl, report, StringComparison.Ordinal);
        Assert.DoesNotContain("closed", report, StringComparison.Ordinal);
        Assert.Contains("DONE built it", report, StringComparison.Ordinal);
        Assert.Equal("reported", JsonText.Parse(Roster("checklist", "show", "_run/work", "--trail", "--team", "proj").Stdout).Member("state")?.AsString());
    }

    /// <summary>Runs <c>msg fill</c> as member <paramref name="name"/> of team proj, registered as its session's box.</summary>
    private (int Code, string Stdout, string Stderr) FillAs(string name, string id, string from)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1",
            ["AH_HOME"] = _sandbox.AhHome,
            ["HOME"] = _sandbox.Home,
            ["WRANGL_HIERARCHY_DIR"] = Hierarchy,
            [Ah.Mesh.MeshModule.MemberMarkerEnv] = name,
        }, new PluginInfo(_sandbox.PluginRoot, "wrangl", "0.134.10", "1"));
        var graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, FakeRunner.KnowingSelf(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        FakeRunner.RegisterSelf(graph.Mailbox, "sess-" + name, TeamPath("proj"), name + "@proj");
        var context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(graph));
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = _sandbox.Mirrored(() => Ah.Cli.Verbs.Msg.MsgVerb.Run(context, ["fill", "--id", id, "--from", from, "--body", JsonText.Quote("DONE built it"), "--team", "proj", "--cwd", Project], stdout, stderr));
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DismissCloseAbandonsARoleBriefOnlyForTheRolesSoleMemberAndLeavesItsChecklistItemToTheOrchestrator(bool sole)
    {
        _branch = "ah/feature";
        ArrangeImplementor();
        if (!sole)
        {
            WriteTeam("proj", LiveTeamJson("tmux", OneImplementor + "," + Member("implementor", "proj-implementor-2", "%3")));
        }

        _ = AskRelease("20261016-010000-dddd", member: "null", slug: "work");
        var seeded = false;
        _seedGraph = graph =>
        {
            if (seeded)
            {
                return;
            }

            seeded = true;
            Assert.Null(graph.Hierarchy.Progress.RecordChecklist(Hierarchy, "proj", "_run", "orchestrator@proj", [new PlanInput("role-work", "add", "Do role work")]).Refused);
            Assert.Null(HierarchyModule.ChecklistOnDispatch(graph.Hierarchy.Progress, Hierarchy, "proj", "_run/role-work", "implementor", "20261016-010000-dddd", "orchestrator@proj", null));
        };

        var (code, stdout, stderr) = CloseImplementor();

        Assert.True(code == 0, stdout + stderr);
        var closed = JsonText.Parse(stdout).Member("briefs_abandoned")?.AsArray().Select(static id => id.AsString()).ToList() ?? [];
        Assert.Equal(sole, closed.Contains("20261016-010000-dddd"));
        var trail = Roster("checklist", "show", "_run/role-work", "--trail", "--team", "proj");
        Assert.Equal(sole, JsonText.Parse(trail.Stdout).Member("state")?.AsString() == "waiting-orch");
    }
}
