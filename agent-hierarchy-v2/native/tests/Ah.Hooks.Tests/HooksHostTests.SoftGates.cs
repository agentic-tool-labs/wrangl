using Ah.Core.Json;

namespace Ah.Hooks.Tests;

/// <summary>The soft-gate channel, one row per rule: the bad call bounces once, the fixed call passes, and the bad call never loops.</summary>
public sealed partial class HooksHostTests
{
    private static Rig SoftRig(Dictionary<string, string>? env = null, Ah.Abstractions.IProcessTable? processTable = null)
    {
        var rig = new Rig(env, processTable: processTable);
        rig.Writer.Executing = rig.Services.Hierarchy.StateDomains.Where(d => d.Name == "gates").ToList();
        return rig;
    }

    private static List<JsonValue> SoftRows(Rig rig, string? outcome = null) =>
        [.. rig.Services.Hierarchy.Roster.ReadGates(rig.Services.Config.HierarchyDir(rig.Sandbox.Root + "/proj"))
            .Where(r => r.Member("type")?.NonEmptyText == "soft-gate" && (outcome is null || r.Member("outcome")?.NonEmptyText == outcome))];

    private static string AsSubagent(string eventJson, string agentId = "a-1")
    {
        var e = JsonText.Parse(eventJson).AsObject();
        e["agent_id"] = agentId;
        return JsonText.Stringify(e, 0);
    }

    private static string Chain(Rig rig, string eventJson) => Text(rig.Run("pretooluse-chain", eventJson));

    private static string Ask() => Event("AskUserQuestion", string.Empty, new JsonObject { ["questions"] = new JsonArray() });

    private static string WriteAs(string agentType, string path) =>
        Event("Write", agentType, new JsonObject { ["file_path"] = path, ["content"] = "x" });

    /// <summary>A bounce is a nudge: <c>[ah-nudge] NOT DONE:</c> and at most one <c>Fix:</c> line.</summary>
    private static void AssertTwoLineBounce(string reason)
    {
        Assert.StartsWith("[ah-nudge] NOT DONE: ", reason, StringComparison.Ordinal);
        var lines = reason.Split('\n');
        Assert.InRange(lines.Length, 1, 2);
        Assert.True(lines.Length == 1 || lines[1].StartsWith("Fix: ", StringComparison.Ordinal));
    }

    /// <summary>Bounces twice, then the third identical call passes as giveup: a hold rule never loops.</summary>
    private static void AssertHoldsThenGivesUp(Rig rig, string rule, string bad)
    {
        var first = rig.Run("pretooluse-chain", bad);
        Assert.True(IsDenied(first));
        AssertTwoLineBounce(Reason(first));
        Assert.Equal(rule, Assert.Single(SoftRows(rig, "bounce")).Member("rule")!.Value.AsString());
        Assert.True(IsDenied(rig.Run("pretooluse-chain", bad)));
        Assert.Equal(string.Empty, Chain(rig, bad));
        Assert.Equal(rule, Assert.Single(SoftRows(rig, "giveup")).Member("rule")!.Value.AsString());
    }

    /// <summary>Conduit never gives up: every identical repeat is denied and leaves its own bounce row.</summary>
    [Fact]
    public void ConduitBouncesARoleSubagentsQuestionAndNeverLoops()
    {
        var rig = SoftRig();
        var ask = AsSubagent(Ask());
        for (var i = 0; i < 3; i++)
        {
            var outcome = rig.Run("pretooluse-chain", ask);
            Assert.True(IsDenied(outcome));
            AssertTwoLineBounce(Reason(outcome));
        }

        Assert.Equal(3, SoftRows(rig, "bounce").Count(r => r.Member("rule")!.Value.AsString() == "conduit"));
        Assert.Empty(SoftRows(rig, "giveup"));
    }

    /// <summary>The soft-rules unit stays hard on <c>ConduitFires</c>, which is right only while Conduit is the first rule.</summary>
    [Fact]
    public void ConduitIsTheFirstSoftRule() =>
        Assert.Equal("Conduit", Ah.Hooks.Gates.SoftRules.Rows[0].Method.Name);

    public static TheoryData<string, string, bool, bool> ConduitCallers()
    {
        var data = new TheoryData<string, string, bool, bool>();
        foreach (var tool in new[] { "AskUserQuestion", "ExitPlanMode", "SendUserFile", "PushNotification" })
        {
            // tool, agent_type, member session (WRANGL_TEAM_FILE), subagent (agent_id)
            data.Add(tool, "wrangl:ux-engineer", true, false);
            data.Add(tool, "wrangl:architect", true, false);
            data.Add(tool, "wrangl:sub-orchestrator", true, false);
            data.Add(tool, "acme:ui-implementor", true, false);
            data.Add(tool, "general-purpose", false, true);
        }

        return data;
    }

    /// <summary>Under the classifier with no gate_mode, conduit's deny is not turned into advisory context, three times running.</summary>
    [Theory]
    [MemberData(nameof(ConduitCallers))]
    public void ConduitDeniesEveryNonLeadCallerUnderAutoAndNeverGivesUp(string tool, string agentType, bool member, bool subagent)
    {
        var rig = SoftRig(member ? new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" } : null);
        var call = Event(tool, agentType, new JsonObject(), "auto");
        call = subagent ? AsSubagent(call) : call;
        for (var i = 0; i < 3; i++)
        {
            var outcome = rig.Run("pretooluse-chain", call);
            Assert.True(IsDenied(outcome), Text(outcome));
            Assert.Contains("You never reach the user.", Reason(outcome), StringComparison.Ordinal);
        }

        Assert.Equal(3, SoftRows(rig, "bounce").Count);
    }

    [Theory]
    [InlineData("AskUserQuestion")]
    [InlineData("ExitPlanMode")]
    [InlineData("SendUserFile")]
    [InlineData("PushNotification")]
    public void ConduitPassesTheLeadUnderAuto(string tool)
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, Event(tool, string.Empty, new JsonObject(), "auto")));
        Assert.Empty(SoftRows(rig));
    }

    /// <summary>Negative: another soft rule on a member under auto is still advisory context, not a deny.</summary>
    [Fact]
    public void AnotherSoftRuleStaysAdvisoryUnderAuto()
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        var outcome = rig.Run("pretooluse-chain", Event("Bash", "wrangl:reviewer", new JsonObject { ["command"] = "grep -n x f" }, "auto"));
        Assert.DoesNotContain("permissionDecision", Text(outcome), StringComparison.Ordinal);
        Assert.Contains("ah advisory (pretooluse-soft-rules)", Text(outcome), StringComparison.Ordinal);
    }

    /// <summary>Negative: a member's tool outside the four is not touched by conduit under auto.</summary>
    [Fact]
    public void ConduitIgnoresAMembersOtherToolsUnderAuto()
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        Assert.Equal(string.Empty, Chain(rig, Event("SendMessage", "wrangl:implementor", new JsonObject { ["to"] = "orchestrator", ["message"] = "x" }, "auto")));
        Assert.Empty(SoftRows(rig));
    }

    [Fact]
    public void ConduitBouncesAPlainSubagentAndAMemberSession()
    {
        var rig = SoftRig();
        Assert.True(IsDenied(rig.Run("pretooluse-chain", AsSubagent(Event("AskUserQuestion", "general-purpose", new JsonObject())))));
        var member = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        Assert.True(IsDenied(member.Run("pretooluse-chain", Ask())));
    }

    [Fact]
    public void ConduitPassesTheOrchestratorWithNoRow()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, Ask()));
        Assert.Empty(SoftRows(rig));
    }

    [Fact]
    public void ReviewerWriteBouncesASourceEditAndNeverLoops() =>
        AssertHoldsThenGivesUp(SoftRig(), "reviewer-write", WriteAs("wrangl:reviewer", "/w/src/Foo.cs"));

    private static string HierDir(Rig rig) => rig.Services.Config.HierarchyDir(rig.Sandbox.Root + "/proj");

    [Fact]
    public void SelfCareBouncesAReviewersGrepAndAChainAndNeverLoops()
    {
        AssertHoldsThenGivesUp(SoftRig(), "self-care", BashAs("wrangl:reviewer", "grep -n x f"));
        AssertHoldsThenGivesUp(SoftRig(), "self-care", BashAs("wrangl:reviewer", "ah msg list; grep x f"));
        AssertHoldsThenGivesUp(SoftRig(), "self-care", BashAs("wrangl:reviewer", "git -C /w add src/Foo.cs"));
    }

    [Fact]
    public void AnArchitectOrReviewerMayLogWorkButNotChangeTheRegistry()
    {
        var rig = SoftRig();
        foreach (var verb in new[] { "list", "show ah-1", "log ah-1", "mine", "record ah-1 --type design --title done", "attach ah-1 docs/specs/a.md", "add thing" })
        {
            Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:architect", "ah work " + verb)));
        }

        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:reviewer", "ah work record ah-1 --type review --title ok")));
        Assert.Empty(SoftRows(rig));

        // the negatives: what §6.6 leaves out stays out
        foreach (var verb in new[] { "set ah-1 --title x", "link ah-1 --blocks ah-2", "prefix ah", "export" })
        {
            AssertHoldsThenGivesUp(SoftRig(), "self-care", BashAs("wrangl:reviewer", "ah work " + verb));
        }
    }

    [Fact]
    public void SelfCarePassesASelfCareCallASpecCommitAndOtherRoles()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:architect", "/home/u/.local/bin/ah msg new --type response --id 1 --cwd /w")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:architect", "git -C /w add docs/specs/a.md")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:architect", "git -C /w commit -m \"spec: a\" -- docs/specs/a.md")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:implementor", "grep -n x f")));
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "grep -n x f")));
        Assert.Empty(SoftRows(rig));
    }

    [Fact]
    public void SelfCarePassesABriefReadAndNamesNoVerbThatDoesNotExist()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:architect", "ah msg show 20261102-093333-1hxh --cwd /w")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:reviewer", "/home/u/.local/bin/ah msg show 20261102-093333-1hxh --section 1 --cwd /w")));
        Assert.Empty(SoftRows(rig));

        var wait = SoftRig();
        var bounce = Reason(wait.Run("pretooluse-chain", BashAs("wrangl:reviewer", "ah msg wait 1")));
        Assert.StartsWith("[ah-nudge] NOT DONE: ", bounce, StringComparison.Ordinal);
        Assert.Contains("index|show|send", bounce, StringComparison.Ordinal);
        Assert.DoesNotContain("wait", bounce, StringComparison.Ordinal);
    }

    [Fact]
    public void SelfCareSendsAChainedBriefReadBackToItsOwnCallNotToAGopher()
    {
        var bounce = Reason(SoftRig().Run("pretooluse-chain", BashAs("wrangl:reviewer", "pwd; ah msg show 1")));

        Assert.Contains("as a call of its own", bounce, StringComparison.Ordinal);
        Assert.DoesNotContain("task-gopher", bounce, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeSelfCareStillDelegatesAChainWithNoBriefReadAndAGitShow()
    {
        var chain = Reason(SoftRig().Run("pretooluse-chain", BashAs("wrangl:reviewer", "ah msg list; grep x f")));
        var gitShow = Reason(SoftRig().Run("pretooluse-chain", BashAs("wrangl:reviewer", "git show HEAD; grep x f")));

        Assert.Contains("task-gopher", chain, StringComparison.Ordinal);
        Assert.Contains("task-gopher", gitShow, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ah msg show 1 --out /w/f")]
    [InlineData("ah msg show 1 --out=/w/f")]
    [InlineData("ah msg show 1 --out /w/f --force")]
    public void SelfCareBouncesABriefReadThatWritesAFileAndDelegatesIt(string command)
    {
        var bounce = Reason(SoftRig().Run("pretooluse-chain", BashAs("wrangl:reviewer", command)));

        Assert.Contains("task-gopher", bounce, StringComparison.Ordinal);
        Assert.DoesNotContain("as a call of its own", bounce, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeSelfCarePassesAShowWhoseArgumentOnlyStartsLikeOut()
    {
        var rig = SoftRig();

        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:reviewer", "ah msg show 1 --section --outline")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:reviewer", "ah msg show 1 --section out")));
        Assert.Empty(SoftRows(rig));
    }

    [Fact]
    public void SelfCarePassesMsgFillAndReadOnlyGitForAReviewerAndACommitMessageIsNotAPath()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:reviewer", "ah msg fill --body-file /w/b.md")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:reviewer", "git -C /w diff HEAD~1")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:reviewer", "git log --oneline")));
        Assert.Equal(string.Empty, Chain(rig, BashAs("wrangl:architect", "git -C /w commit -am \"spec: a\"")));
        Assert.Empty(SoftRows(rig));

        AssertHoldsThenGivesUp(SoftRig(), "self-care", BashAs("wrangl:reviewer", "git -C /w push"));
        AssertHoldsThenGivesUp(SoftRig(), "self-care", BashAs("wrangl:reviewer", "git -C /w commit -am \"x\" src/Foo.cs"));
    }

    /// <summary>A rig whose session <c>sess-1</c> carries <paramref name="role"/> as its persisted role, as a role session does.</summary>
    private static Rig SessionRoleRig(string role)
    {
        var rig = SoftRig();
        Ah.TestKit.TestHomeDocs.Put(rig.Sandbox.Root + "/ah", Ah.TestKit.TestHomeDocs.SessionRoles, $"{{\"version\":1,\"sessions\":{{\"sess-1\":{{\"role\":\"{role}\"}}}}}}");
        return rig;
    }

    [Fact]
    public void SelfCareNudgesAnArchitectSessionOnceAndNeverDeniesIt()
    {
        var rig = SessionRoleRig("architect");
        var first = Chain(rig, BashAs(string.Empty, "cat foo"));
        Assert.DoesNotContain("permissionDecision", first, StringComparison.Ordinal);
        Assert.Contains(Ah.Hooks.Gates.SoftRules.ArchitectNudge, first, StringComparison.Ordinal);

        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "cat foo")));
    }

    [Fact]
    public void NegativeSelfCareStillBouncesAReviewerSessionsOwnEcho() =>
        AssertHoldsThenGivesUp(SessionRoleRig("reviewer"), "self-care", BashAs(string.Empty, "echo ok"));

    [Fact]
    public void SelfCarePassesALegworkRunnerAnArchitectDispatched()
    {
        var rig = SessionRoleRig("architect");
        Assert.Equal(string.Empty, Chain(rig, BashAsSubagent("task-gopher:task-gopher", "git rev-parse HEAD")));
        Assert.Empty(SoftRows(rig));
    }

    [Fact]
    public void NegativeSelfCareStillBouncesAReviewersSubagentThatIsNoLegworkRunner() =>
        AssertHoldsThenGivesUp(SessionRoleRig("reviewer"), "self-care", BashAsSubagent("general-purpose", "echo ok"));

    [Fact]
    public void SelfCarePassesAReviewerSessionsGitGrepAndAdrShow()
    {
        var rig = SessionRoleRig("reviewer");
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "git grep -n foo HEAD")));
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "ah adr show adr-1")));
        Assert.Empty(SoftRows(rig));
    }

    [Fact]
    public void AMembersApprovalIsFoundBySessionIdFromTheRosterNotTheEnvironment()
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json", ["AH_MEMBER_NAME"] = "wrong-name" });
        var sw = BashAs(string.Empty, "git switch x");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        UpRow(rig);
        rig.Services.Hierarchy.Roster.AppendGateRouted(HierDir(rig), new JsonObject { ["type"] = "soft-gate", ["rule"] = "worktree", ["outcome"] = "approve", ["member"] = "impl-1" });

        Assert.Equal(string.Empty, Chain(rig, sw));
        Assert.Equal("impl-1", Assert.Single(SoftRows(rig, "approved")).Member("member")!.Value.AsString());
    }

    [Fact]
    public void RosterSkillBouncesOnceThenTheRetryPassesAndALoadedSkillPassesUntilAReset()
    {
        var rig = SoftRig();
        var close = BashAs(string.Empty, "ah roster disband tm --close --cwd /w");

        Assert.True(IsDenied(rig.Run("pretooluse-chain", close)));
        Assert.Equal(string.Empty, Chain(rig, close));
        Assert.Single(SoftRows(rig, "retry-pass"));

        var loaded = SoftRig();
        Assert.Equal(string.Empty, Chain(loaded, Event("Skill", string.Empty, new JsonObject { ["skill"] = "wrangl:agent-team" })));
        Assert.Equal(string.Empty, Chain(loaded, close));
        loaded.Services.Hierarchy.Roster.AppendGateRouted(HierDir(loaded), new JsonObject { ["type"] = "soft-gate", ["outcome"] = "reset", ["session_id"] = "sess-1" });
        Assert.True(IsDenied(loaded.Run("pretooluse-chain", close)));
    }

    [Fact]
    public void RosterSkillPassesAPlanAReadAndASubagent()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "ah roster disband tm --plan")));
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "ah roster status")));
        Assert.Equal(string.Empty, Chain(rig, AsSubagent(BashAs("general-purpose", "ah roster dismiss m --close"))));
        Assert.Empty(SoftRows(rig));
    }

    /// <summary>ah2-888 C2: a team verb that carries a plan's token passes first time with the skill not loaded; an empty or missing token does not.</summary>
    [Theory]
    [InlineData("ah roster disband tm --close --plan-token t --cwd /w", false)]
    [InlineData("ah roster disband tm --close --plan-token=t --cwd /w", false)]
    [InlineData("ah roster disband tm --close --plan-token \"\" --cwd /w", true)]
    [InlineData("ah roster disband tm --close --plan-token= --cwd /w", true)]
    [InlineData("ah roster disband tm --close --plan-token --cwd /w", true)]
    [InlineData("ah roster disband tm --close --cwd /w", true)]
    public void RosterSkillPassesATeamVerbThatCarriesANonEmptyPlanToken(string command, bool bounces)
    {
        var rig = SoftRig();
        Assert.Equal(bounces, IsDenied(rig.Run("pretooluse-chain", BashAs(string.Empty, command))));
        Assert.Equal(bounces ? 1 : 0, SoftRows(rig).Count);
    }

    /// <summary>adr-57: ah never bounces a dismiss, so it is no verb of the skill gate; disband and untrack still are.</summary>
    [Fact]
    public void RosterSkillNeverBouncesADismissAndStillBouncesDisbandAndUntrackOnce()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "ah roster dismiss x --cwd /w")));
        Assert.Empty(SoftRows(rig));

        foreach (var command in new[] { "ah roster disband tm --close --cwd /w", "ah roster untrack x --commit --cwd /w" })
        {
            var other = SoftRig();
            var call = BashAs(string.Empty, command);
            Assert.True(IsDenied(other.Run("pretooluse-chain", call)));
            Assert.Equal(string.Empty, Chain(other, call));
        }
    }

    [Fact]
    public void HerdrNameBouncesABadNameOnceAndPassesAGoodOne()
    {
        var rig = SoftRig();
        var bad = BashAs(string.Empty, "herdr agent start Bad_Name --pane p1 -- claude");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", bad)));
        Assert.Equal(string.Empty, Chain(rig, bad));
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "herdr agent start good-name --pane p1 -- claude")));
        Assert.Single(SoftRows(rig, "bounce"));
    }

    private static void WriteAnchor(Rig rig, string answer, string bullet = "")
    {
        var dir = HierDir(rig) + "/msgs";
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            $"{dir}/20261030-120000-ab12--orchestrator--pipeline-run-anchor--request.md",
            $"---\nid: 20261030-120000-ab12\ntype: request\nto: orchestrator\nfrom: orchestrator\nslug: pipeline-run-anchor\ncreated: 2026-10-30T12:00:00.000Z\n---\n## [0] tldr\n- run\n{bullet}ultra-advisor: {answer}\n");
    }

    [Fact]
    public void ABulletedNoAnchorLineBouncesAndABulletedYesPasses()
    {
        var no = SoftRig();
        WriteAnchor(no, "no", "- ");
        Assert.True(IsDenied(no.Run("pretooluse-chain", BashAs(string.Empty, "ah roster team spawn-one ultra-advisor"))));
        var yes = SoftRig();
        WriteAnchor(yes, "yes", "- ");
        Assert.Equal(string.Empty, Chain(yes, BashAs(string.Empty, "ah roster team spawn-one ultra-advisor")));
    }

    [Theory]
    [InlineData("no", true)]
    [InlineData("yes", false)] // negative
    public void UltraAdvisorReadsTheAnchorFromTheStoreWithNoFile(string answer, bool denied)
    {
        var rig = SoftRig();
        WriteAnchor(rig, answer);
        Ah.TestKit.TestMsgStore.DropFiles(rig.Sandbox.Root + "/ah", rig.Sandbox.Root);

        Assert.Equal(denied, IsDenied(rig.Run("pretooluse-chain", BashAs(string.Empty, "ah roster team spawn-one ultra-advisor --cwd /w"))));
    }

    [Fact]
    public void UltraAdvisorBouncesADispatchWhileTheAnchorSaysNoThenTheRetryPasses()
    {
        var rig = SoftRig();
        WriteAnchor(rig, "no");
        var spawn = BashAs(string.Empty, "ah roster team spawn-one ultra-advisor --cwd /w");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", spawn)));
        Assert.Equal(string.Empty, Chain(rig, spawn));
        Assert.Equal("ultra-advisor", Assert.Single(SoftRows(rig, "retry-pass")).Member("rule")!.Value.AsString());
    }

    [Fact]
    public void UltraAdvisorPassesWithAYesAnchorOrNone()
    {
        var none = SoftRig();
        Assert.Equal(string.Empty, Chain(none, BashAs(string.Empty, "ah roster team spawn-one ultra-advisor")));
        var yes = SoftRig();
        WriteAnchor(yes, "yes");
        Assert.Equal(string.Empty, Chain(yes, BashAs(string.Empty, "ah roster team spawn-one ultra-advisor")));
        Assert.Empty(SoftRows(none));
        Assert.Empty(SoftRows(yes));
    }

    private static Rig MemberSoftRig()
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        UpRow(rig);
        return rig;
    }

    private static void UpRow(Rig rig)
    {
        Directory.CreateDirectory(HierDir(rig));
        rig.PutPeers(HierDir(rig), "{\"type\":\"peer\",\"status\":\"up\",\"session_id\":\"sess-1\",\"name\":\"impl-1\",\"role\":\"implementor\",\"ts\":\"" + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + "\"}\n");
    }

    [Fact]
    public void WorktreeBouncesAMembersSwitchAndNeverLoops() =>
        AssertHoldsThenGivesUp(MemberSoftRig(), "worktree", BashAs(string.Empty, "git -C t switch feature"));

    /// <summary>b502: the forms the detector used to miss bounce like a plain switch; a read and a file restore still pass.</summary>
    [Theory]
    [InlineData("git -c core.x=1 switch feature", true)]
    [InlineData("git --work-tree=/w checkout feature", true)]
    [InlineData("git --work-tree /w checkout feature", true)]
    [InlineData("git --git-dir=/w/.git switch feature", true)]
    [InlineData("/usr/bin/git switch feature", true)]
    [InlineData("env FOO=1 git checkout feature", true)]
    [InlineData("env -u FOO /usr/bin/git -c a=b switch feature", true)]
    [InlineData("sh -c \"git switch feature\"", true)]
    [InlineData("bash -c 'cd t && git checkout feature'", true)]
    [InlineData("git -c core.x=1 status", false)]
    [InlineData("env FOO=1 git checkout -- file.txt", false)]
    public void WorktreeSeesASwitchThroughOptionsEnvAPathAndAShellString(string line, bool bounces)
    {
        var rig = MemberSoftRig();
        var call = BashAs(string.Empty, line);
        if (bounces)
        {
            AssertHoldsThenGivesUp(rig, "worktree", call);
        }
        else
        {
            Assert.Equal(string.Empty, Chain(rig, call));
        }
    }

    [Fact]
    public void AnApprovalLetsOneSwitchThroughAndTheNextBouncesAgain()
    {
        var rig = MemberSoftRig();
        var sw = BashAs(string.Empty, "git switch x");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        rig.Services.Hierarchy.Roster.AppendGateRouted(HierDir(rig), new JsonObject { ["type"] = "soft-gate", ["rule"] = "worktree", ["outcome"] = "approve", ["member"] = "impl-1" });

        Assert.Equal(string.Empty, Chain(rig, sw));
        Assert.Equal("impl-1", Assert.Single(SoftRows(rig, "approved")).Member("member")!.Value.AsString());
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
    }

    /// <summary>
    /// ah2-310: the up row SessionStart writes carries <c>team</c> and never <c>name</c>; the member's name is on its team row, stamped
    /// with the session id. The session is sess-1; <paramref name="sessionOfImpl1"/> other than sess-1 makes it impl-2's.
    /// </summary>
    private static Rig StartedMemberRig(string sessionOfImpl1 = "sess-1")
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        AutoTrackTests.WriteTeam(rig, new JsonObject
        {
            ["members"] = new JsonArray
            {
                new JsonObject { ["name"] = "impl-1", ["role"] = "implementor", ["session_id"] = sessionOfImpl1 },
                new JsonObject { ["name"] = "impl-2", ["role"] = "implementor", ["session_id"] = sessionOfImpl1 == "sess-1" ? "sess-2" : "sess-1" },
            },
        });
        rig.PutPeers(HierDir(rig), "{\"type\":\"peer\",\"status\":\"up\",\"session_id\":\"sess-1\",\"team\":\"tm\",\"role\":\"implementor\",\"ts\":\"" + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + "\"}\n");
        return rig;
    }

    private static void Approve(Rig rig, string member) =>
        rig.Services.Hierarchy.Roster.AppendGateRouted(HierDir(rig), new JsonObject { ["type"] = "soft-gate", ["rule"] = "worktree", ["outcome"] = "approve", ["member"] = member });

    [Fact]
    public void AnApprovalLiftsTheSwitchOfAMemberWhoseUpRowHasNoName()
    {
        var rig = StartedMemberRig();
        var sw = BashAs(string.Empty, "git switch -c b abc123");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Approve(rig, "impl-1");

        Assert.Equal(string.Empty, Chain(rig, sw));
        Assert.Equal("impl-1", Assert.Single(SoftRows(rig, "approved")).Member("member")!.Value.AsString());
    }

    [Fact]
    public void NegativeWithNoApprovalTheSwitchIsStillRefused()
    {
        var rig = StartedMemberRig();
        var sw = BashAs(string.Empty, "git switch -c b abc123");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Empty(SoftRows(rig, "approved"));
    }

    [Fact]
    public void NegativeAnotherMembersApprovalDoesNotLiftThisOne()
    {
        // this session (sess-1) is impl-2; only impl-1 was approved
        var rig = StartedMemberRig(sessionOfImpl1: "sess-2");
        var sw = BashAs(string.Empty, "git switch -c b abc123");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Approve(rig, "impl-1");

        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Empty(SoftRows(rig, "approved"));
    }

    /// <summary>
    /// ah2-881 A1: a lane leader's session (sess-1): no up row, and its parent-team row so-ws1 carries <paramref name="rowSession"/>.
    /// </summary>
    private static Rig LaneRig(string rowSession, string? marker = null)
    {
        var env = new Dictionary<string, string> { ["WRANGL_TEAM_FILE"] = "/x/team.json" };
        if (marker is not null)
        {
            env["AH_MEMBER_NAME"] = marker;
        }

        var rig = SoftRig(env);
        // route peer: the team is found by the role scan (the env team file names no file here)
        var row = new JsonObject { ["name"] = "so-ws1", ["role"] = "sub-orchestrator", ["route"] = "peer" };
        if (rowSession.Length > 0)
        {
            row["session_id"] = rowSession;
        }

        AutoTrackTests.WriteTeam(rig, new JsonObject { ["members"] = new JsonArray { row } });
        Ah.TestKit.TestHomeDocs.Put(rig.Sandbox.Root + "/ah", Ah.TestKit.TestHomeDocs.SessionRoles, "{\"version\":1,\"sessions\":{\"sess-1\":{\"role\":\"sub-orchestrator\"}}}");
        return rig;
    }

    [Fact]
    public void ALaneSessionWithNoUpRowIsLiftedOnceByTheApprovalOfTheRowStampedWithItsSessionId()
    {
        var rig = LaneRig("sess-1");
        var sw = BashAs(string.Empty, "git switch x");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Equal("so-ws1", Assert.Single(SoftRows(rig, "bounce")).Member("member")!.Value.AsString());
        Approve(rig, "so-ws1");

        Assert.Equal(string.Empty, Chain(rig, sw));
        Assert.Equal("so-ws1", Assert.Single(SoftRows(rig, "approved")).Member("member")!.Value.AsString());
        // one approval, one call: the lane's own subagent (same session, its own agent id) bounces under the lane's name
        Assert.True(IsDenied(rig.Run("pretooluse-chain", AsSubagent(sw))));
        Assert.Equal("so-ws1", SoftRows(rig, "bounce")[^1].Member("member")!.Value.AsString());
    }

    /// <summary>A1 negatives: a row stamped with another session's id, and one never stamped, are not this session's, whatever the member marker says.</summary>
    [Theory]
    [InlineData("sess-old")]
    [InlineData("")]
    public void NegativeALaneRowNotStampedWithThisSessionIsNotItsEvenWhenTheMarkerNamesIt(string rowSession)
    {
        var rig = LaneRig(rowSession, marker: "so-ws1");
        var sw = BashAs(string.Empty, "git switch x");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Null(Assert.Single(SoftRows(rig, "bounce")).Member("member"));
        Approve(rig, "so-ws1");

        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Empty(SoftRows(rig, "approved"));
    }

    private static string ApproveCommand(Rig rig, string member) =>
        $"`{rig.Services.Config.CliCommand(Ah.Config.CliTool.Roster)} approve {member} worktree --cwd {Ah.Core.CoreModule.QuoteShellWord(rig.Sandbox.Root + "/proj")}`";

    /// <summary>ah2-881 A2: the refusal prints the approve command with the resolved ah, the member and the call's cwd, and what the rows hold.</summary>
    [Fact]
    public void TheWorktreeRefusalPrintsTheApproveCommandFilledInAndWhatItFoundOfTheApproval()
    {
        var rig = StartedMemberRig();
        var none = Reason(rig.Run("pretooluse-chain", BashAs(string.Empty, "git switch x")));
        AssertTwoLineBounce(none);
        Assert.Contains(ApproveCommand(rig, "impl-1"), none, StringComparison.Ordinal);
        Assert.Contains(rig.Sandbox.Root + "/proj", none, StringComparison.Ordinal);
        Assert.DoesNotContain("<ah>", none, StringComparison.Ordinal);
        Assert.DoesNotContain("<cwd>", none, StringComparison.Ordinal);
        Assert.Contains(Ah.Config.ConfigModule.ApprovalCovers, none, StringComparison.Ordinal);
        Assert.Contains($"no approval is recorded for impl-1 under {HierDir(rig)}.", none, StringComparison.Ordinal);

        Approve(rig, "impl-1");
        Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "git switch x")));
        var usedAt = Assert.Single(SoftRows(rig, "approved")).Member("ts")?.NonEmptyText;
        Assert.NotNull(usedAt);
        var used = Reason(rig.Run("pretooluse-chain", BashAs(string.Empty, "git switch y")));
        Assert.Contains($"the last approval for impl-1 under {HierDir(rig)} was used at {usedAt}.", used, StringComparison.Ordinal);
        Assert.DoesNotContain("no approval is recorded", used, StringComparison.Ordinal);

        // a session that matches no member row is told so, and gets neither of the other two clauses
        var unmatched = Reason(SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" }).Run("pretooluse-chain", BashAs(string.Empty, "git switch x")));
        AssertTwoLineBounce(unmatched);
        Assert.Contains("approve <your member name> worktree --cwd ", unmatched, StringComparison.Ordinal);
        Assert.Contains("this session matches no member row, so no approval can match it (session sess-1).", unmatched, StringComparison.Ordinal);
        Assert.DoesNotContain("no approval is recorded", unmatched, StringComparison.Ordinal);
        Assert.DoesNotContain("was used at", unmatched, StringComparison.Ordinal);
    }

    private static Rig StartedReviewerRig()
    {
        var rig = StartedMemberRig();
        Ah.TestKit.TestHomeDocs.Put(rig.Sandbox.Root + "/ah", Ah.TestKit.TestHomeDocs.SessionRoles, "{\"version\":1,\"sessions\":{\"sess-1\":{\"role\":\"reviewer\"}}}");
        return rig;
    }

    [Fact]
    public void AWorktreeApprovalLiftsTheReviewersCloneAndTheBounceRowNamesTheMember()
    {
        var rig = StartedReviewerRig();
        var clone = BashAs(string.Empty, "git clone /w/repo /tmp/rv");
        var refused = rig.Run("pretooluse-chain", clone);
        Assert.True(IsDenied(refused));
        // ah2-881 A2: the same approve command as the worktree refusal, and no approval-state clause (that is the worktree rule's)
        Assert.Contains(ApproveCommand(rig, "impl-1"), Reason(refused), StringComparison.Ordinal);
        Assert.DoesNotContain("Approval state:", Reason(refused), StringComparison.Ordinal);
        Assert.Equal("impl-1", Assert.Single(SoftRows(rig, "bounce")).Member("member")!.Value.AsString());
        Approve(rig, "impl-1");

        Assert.Equal(string.Empty, Chain(rig, clone));
        Assert.Equal("worktree", Assert.Single(SoftRows(rig, "approved")).Member("rule")!.Value.AsString());
    }

    /// <summary>A4: the team file sits in another tree's hierarchy dir, named by the up row's <c>team_home</c>.</summary>
    [Fact]
    public void AnApprovalLiftsAMemberWhoseTeamHomeIsAnotherTree()
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        var other = rig.Sandbox.Root + "/main";
        Directory.CreateDirectory(other + "/.git");
        Directory.CreateDirectory(other + "/.claude/ah2");
        File.WriteAllText(other + "/.claude/ah2/agent-hierarchy.json", """{"version":1}""");
        var home = rig.Services.Config.HierarchyDir(other);
        Assert.NotEqual(HierDir(rig), home);
        Directory.CreateDirectory(Path.GetDirectoryName(rig.Services.Roster.TeamPath(home, "tm"))!);
        File.WriteAllBytes(rig.Services.Roster.TeamPath(home, "tm"), JsonText.ToUtf8(new JsonObject
        {
            ["members"] = new JsonArray { new JsonObject { ["name"] = "impl-1", ["role"] = "implementor", ["session_id"] = "sess-1" } },
        }, 0));
        Directory.CreateDirectory(HierDir(rig));
        rig.PutPeers(HierDir(rig), "{\"type\":\"peer\",\"status\":\"up\",\"session_id\":\"sess-1\",\"team\":\"tm\",\"team_home\":\"" + home + "\",\"role\":\"implementor\",\"ts\":\"" + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + "\"}\n");
        var sw = BashAs(string.Empty, "git switch -c b abc123");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Approve(rig, "impl-1");

        Assert.Equal(string.Empty, Chain(rig, sw));
    }

    /// <summary>
    /// ah2-910: the member is recorded in tree A (proj) and <c>approve --cwd B</c> wrote one row under each tree, each naming the other in
    /// <c>twin</c>. The switch in B is lifted and spends A's copy too, so the next switch in A bounces. Negative: rows with no
    /// <c>twin</c> (written before this) are used in their own dir only, so A's copy still lifts.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UsingAnApprovalWrittenUnderTwoTreesSpendsItsTwin(bool withTwin)
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        var treeA = rig.Sandbox.Root + "/proj";
        var treeB = rig.Sandbox.Root + "/main";
        Directory.CreateDirectory(treeB + "/.git");
        Directory.CreateDirectory(treeB + "/.claude/ah2");
        File.WriteAllText(treeB + "/.claude/ah2/agent-hierarchy.json", """{"version":1}""");
        var dirA = HierDir(rig);
        var dirB = rig.Services.Config.HierarchyDir(treeB);
        Assert.NotEqual(dirA, dirB);
        Directory.CreateDirectory(Path.GetDirectoryName(rig.Services.Roster.TeamPath(dirB, "tm"))!);
        File.WriteAllBytes(rig.Services.Roster.TeamPath(dirB, "tm"), JsonText.ToUtf8(new JsonObject
        {
            ["members"] = new JsonArray { new JsonObject { ["name"] = "impl-1", ["role"] = "implementor", ["session_id"] = "sess-1" } },
        }, 0));
        Directory.CreateDirectory(dirA);
        var up = "{\"type\":\"peer\",\"status\":\"up\",\"session_id\":\"sess-1\",\"team\":\"tm\",\"team_home\":\"" + dirB + "\",\"role\":\"implementor\",\"ts\":\"" + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + "\"}\n";
        rig.PutPeers(dirA, up);
        rig.PutPeers(dirB, up);
        foreach (var (into, twin) in new[] { (dirA, dirB), (dirB, dirA) })
        {
            var row = new JsonObject { ["type"] = "soft-gate", ["rule"] = "worktree", ["outcome"] = "approve", ["member"] = "impl-1" };
            if (withTwin)
            {
                row["twin"] = twin;
            }

            rig.Services.Hierarchy.Roster.AppendGateRouted(into, row);
        }

        var sw = BashAs(string.Empty, "git switch -c b abc123");
        Assert.Equal(string.Empty, Chain(rig, InCwd(sw, treeB)));

        Assert.Equal(withTwin, IsDenied(rig.Run("pretooluse-chain", InCwd(sw, treeA))));
    }

    /// <summary>
    /// ah2-561 A1: a member whose team row carries no session id (the up row names no member) but whose pane is
    /// <paramref name="rowPane"/> (and, for ah2-608 P1, session id <paramref name="rowSession"/>; for P4, pid 4242 started at
    /// <paramref name="rowStart"/>); this session's up row is on pane p1, pid 4242 started at start-a.
    /// </summary>
    private static Rig UnstampedMemberRig(string rowPane, string? rowSession = null, string? rowStart = null)
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" });
        var row = new JsonObject { ["name"] = "qa-1", ["role"] = "qa", ["transport_id"] = rowPane };
        if (rowSession is not null)
        {
            row["session_id"] = rowSession;
        }

        if (rowStart is not null)
        {
            row["pid"] = 4242;
            row["pid_start"] = rowStart;
        }

        AutoTrackTests.WriteTeam(rig, new JsonObject { ["members"] = new JsonArray { row } });
        rig.PutPeers(HierDir(rig), "{\"type\":\"peer\",\"status\":\"up\",\"session_id\":\"sess-1\",\"team\":\"tm\",\"pane_id\":\"p1\",\"pid\":4242,\"pid_start\":\"start-a\",\"role\":\"qa\",\"ts\":\"" + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + "\"}\n");
        return rig;
    }

    [Fact]
    public void ARefusedSwitchIsLetThroughByAnApprovalGivenAfterItWhenTheRowHasNoSessionId()
    {
        var rig = UnstampedMemberRig("p1");
        var sw = BashAs(string.Empty, "git switch -c b abc123");
        var refused = rig.Run("pretooluse-chain", sw);
        Assert.True(IsDenied(refused));
        Assert.Contains(Ah.Config.ConfigModule.ApprovalCovers, Reason(refused), StringComparison.Ordinal);
        Assert.Equal("qa-1", Assert.Single(SoftRows(rig, "bounce")).Member("member")!.Value.AsString());
        Approve(rig, "qa-1");

        Assert.Equal(string.Empty, Chain(rig, sw));
        Assert.Equal("qa-1", Assert.Single(SoftRows(rig, "approved")).Member("member")!.Value.AsString());
    }

    [Fact]
    public void NegativeARowOnAnotherPaneIsNotThisSessionsAndItsApprovalLiftsNothing()
    {
        var rig = UnstampedMemberRig("p2");
        var sw = BashAs(string.Empty, "git switch -c b abc123");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Approve(rig, "qa-1");

        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Empty(SoftRows(rig, "approved"));
    }

    [Fact]
    public void NegativeARowOnThisPaneStampedWithAnotherSessionIsNotThisSessionsAndItsApprovalLiftsNothing()
    {
        // ah2-608 P1: pane p1 reused; the row still carries the old session's id.
        var rig = UnstampedMemberRig("p1", "sess-old");
        var sw = BashAs(string.Empty, "git switch -c b abc123");
        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Null(Assert.Single(SoftRows(rig, "bounce")).Member("member"));
        Approve(rig, "qa-1");

        Assert.True(IsDenied(rig.Run("pretooluse-chain", sw)));
        Assert.Empty(SoftRows(rig, "approved"));
    }

    [Theory]
    [InlineData("start-a", "qa-1")]
    [InlineData("start-b", null)]
    public void ARowOnThisPaneFromTheSameProcessIsThisSessionsWhateverItsSessionIdButNotFromAnotherStart(string rowStart, string? expected)
    {
        // ah2-608 P4: /clear in the same process (pid 4242) with SessionStart skipped; start-b is a new process on a reused pid.
        var rig = UnstampedMemberRig("p1", "sess-old", rowStart);
        Assert.True(IsDenied(rig.Run("pretooluse-chain", BashAs(string.Empty, "git switch -c b abc123"))));
        Assert.Equal(expected, Assert.Single(SoftRows(rig, "bounce")).Member("member")?.AsString());
    }

    /// <summary>ah2-561 A3: a QA session (cwd checkout <c>proj</c>) and a run-set clone, <c>/private/tmp/ahprobe.&lt;hex&gt;</c>.</summary>
    private static (Rig Rig, string Clone) QaRunSetRig(bool member = false)
    {
        var rig = TreeRig(member);
        if (!member)
        {
            Ah.TestKit.TestHomeDocs.Put(rig.Sandbox.Root + "/ah", Ah.TestKit.TestHomeDocs.SessionRoles, "{\"version\":1,\"sessions\":{\"sess-1\":{\"role\":\"qa\"}}}");
        }

        var clone = "/private/tmp/ahprobe." + Guid.NewGuid().ToString("N")[..12];
        Directory.CreateDirectory(clone + "/.git");
        File.WriteAllText(clone + "/.git/config", "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = /src\n");
        return (rig, clone);
    }

    [Fact]
    public void AQaMembersCheckoutInItsRunSetCloneIsNotRefused()
    {
        var (rig, clone) = QaRunSetRig();
        try
        {
            Assert.Equal(string.Empty, Chain(rig, BashAs(string.Empty, "git -C " + clone + " checkout -q --detach abc123")));
            Assert.Empty(SoftRows(rig));
        }
        finally
        {
            Directory.Delete(clone, recursive: true);
        }
    }

    [Theory]
    [InlineData("git -C {clone} checkout --detach abc")] // a plain clone, but not where run-set makes one
    [InlineData("git -C {root} checkout main")]
    [InlineData("git checkout --detach abc")]
    public void NegativeAQaMembersSwitchOutsideARunSetCloneIsStillRefused(string command)
    {
        var (rig, clone) = QaRunSetRig();
        try
        {
            AssertHoldsThenGivesUp(rig, "worktree", BashAs(string.Empty, Line(rig, command)));
        }
        finally
        {
            Directory.Delete(clone, recursive: true);
        }
    }

    [Fact]
    public void NegativeAnImplementorsCheckoutInARunSetCloneIsStillRefused()
    {
        var (rig, clone) = QaRunSetRig(member: true);
        try
        {
            AssertHoldsThenGivesUp(rig, "worktree", BashAs(string.Empty, "git -C " + clone + " checkout --detach abc"));
        }
        finally
        {
            Directory.Delete(clone, recursive: true);
        }
    }

    [Theory]
    [InlineData("git clone -u /tmp/x /w/repo /tmp/rv")]
    [InlineData("git clone --upload-pack=/tmp/x /w/repo /tmp/rv")]
    [InlineData("git clone --template=/tmp/t /w/repo /tmp/rv")]
    [InlineData("git clone -c core.hooksPath=/tmp/h /w/repo /tmp/rv")]
    [InlineData("git clone --config core.hooksPath=/tmp/h /w/repo /tmp/rv")]
    [InlineData("git -c core.hooksPath=/tmp/h clone /w/repo /tmp/rv")]
    public void NegativeAWorktreeApprovalDoesNotLiftACloneWithAnOptionThatRunsCode(string line)
    {
        var rig = StartedReviewerRig();
        Approve(rig, "impl-1");

        Assert.True(IsDenied(rig.Run("pretooluse-chain", BashAs(string.Empty, line))));
        Assert.Empty(SoftRows(rig, "approved"));
    }

    [Fact]
    public void NegativeAWorktreeApprovalLiftsNoOtherSelfCareCall()
    {
        var rig = StartedReviewerRig();
        Approve(rig, "impl-1");

        Assert.True(IsDenied(rig.Run("pretooluse-chain", BashAs(string.Empty, "grep -n x f"))));
        Assert.True(IsDenied(rig.Run("pretooluse-chain", BashAs(string.Empty, "git clone /w/repo /tmp/rv && grep x f"))));
        Assert.Empty(SoftRows(rig, "approved"));
    }

    [Fact]
    public void WorktreePassesAPathRestoreAndTheOrchestrator()
    {
        var member = MemberSoftRig();
        Assert.Equal(string.Empty, Chain(member, BashAs(string.Empty, "git checkout -- file.cs")));
        Assert.Empty(SoftRows(member));
        var orchestrator = SoftRig();
        Assert.Equal(string.Empty, Chain(orchestrator, BashAs(string.Empty, "git switch x")));
        Assert.Equal(string.Empty, Chain(orchestrator, Event("EnterWorktree", string.Empty, new JsonObject())));
        Assert.Empty(SoftRows(orchestrator));
    }

    /// <summary>ah2-780: a deputy on duty switches as the chief does; off duty (the nearest non-match) it bounces as any member.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorktreePassesADeputyOnDutyAndBouncesItOffDuty(bool onDuty)
    {
        var sessions = new HarnessSessions();
        var rig = new Rig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json", ["AH_MEMBER_NAME"] = "m1" }, processTable: sessions.Table);
        rig.Writer.Executing = rig.Services.Hierarchy.StateDomains.Where(d => d.Name == "gates").ToList();
        var path = rig.Services.Roster.TeamPath(HierDir(rig), "t1");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var duty = onDuty ? "\"duty\":{\"deputy\":\"m1\"}," : string.Empty;
        File.WriteAllText(path, $$"""{"version":1,{{duty}}"orchestrator":{"session_id":"chief"},"members":[{"name":"m1","role":"deputy-chief","pid":{{HarnessSessions.Pid}},"pid_start":"{{HarnessSessions.Start}}"}]}""");
        var services = rig.Services with { Sessions = sessions, Process = rig.Services.Process with { ParentPid = HarnessSessions.Pid } };

        var outcome = rig.Run("pretooluse-chain", BashAs("wrangl:deputy-chief", "git switch main"), services: () => services);

        Assert.Equal(!onDuty, IsDenied(outcome));
    }

    /// <summary>adr-58 (C4): a deputy on duty reaches the user as the chief does; off duty (the nearest non-match) conduit denies it as any member.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConduitPassesADeputyOnDutyAndDeniesItOffDuty(bool onDuty)
    {
        var sessions = new HarnessSessions();
        var rig = new Rig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json", ["AH_MEMBER_NAME"] = "m1" }, processTable: sessions.Table);
        rig.Writer.Executing = rig.Services.Hierarchy.StateDomains.Where(d => d.Name == "gates").ToList();
        var path = rig.Services.Roster.TeamPath(HierDir(rig), "t1");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var duty = onDuty ? "\"duty\":{\"deputy\":\"m1\"}," : string.Empty;
        File.WriteAllText(path, $$"""{"version":1,{{duty}}"orchestrator":{"session_id":"chief"},"members":[{"name":"m1","role":"deputy-chief","pid":{{HarnessSessions.Pid}},"pid_start":"{{HarnessSessions.Start}}"}]}""");
        var services = rig.Services with { Sessions = sessions, Process = rig.Services.Process with { ParentPid = HarnessSessions.Pid } };

        var outcome = rig.Run("pretooluse-chain", Event("AskUserQuestion", "wrangl:deputy-chief", new JsonObject { ["questions"] = new JsonArray() }), services: () => services);

        Assert.Equal(!onDuty, IsDenied(outcome));
    }

    /// <summary>
    /// A reviewer session (or, with <paramref name="member"/>, an implementor member session) whose cwd <c>proj</c> is a checkout, with
    /// <c>link</c> pointing into it and <c>clone</c> a plain scratch clone outside it.
    /// </summary>
    private static Rig TreeRig(bool member = false, bool git = true, Dictionary<string, string>? env = null)
    {
        var rig = member ? MemberSoftRig() : SoftRig(env);
        if (!member)
        {
            Ah.TestKit.TestHomeDocs.Put(rig.Sandbox.Root + "/ah", Ah.TestKit.TestHomeDocs.SessionRoles, "{\"version\":1,\"sessions\":{\"sess-1\":{\"role\":\"reviewer\"}}}");
        }

        if (git)
        {
            Directory.CreateDirectory(rig.Sandbox.Root + "/proj/.git");
        }

        Directory.CreateSymbolicLink(rig.Sandbox.Root + "/link", rig.Sandbox.Root + "/proj");
        Directory.CreateDirectory(rig.Sandbox.Root + "/clone/.git");
        File.WriteAllText(rig.Sandbox.Root + "/clone/.git/config", "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = /src\n");
        return rig;
    }

    private const string ScratchCheckout = "git -C {clone} checkout --detach abc";

    private static string Line(Rig rig, string template) =>
        template.Replace("{root}", rig.Sandbox.Root + "/proj", StringComparison.Ordinal)
            .Replace("{link}", rig.Sandbox.Root + "/link", StringComparison.Ordinal)
            .Replace("{clone}", rig.Sandbox.Root + "/clone", StringComparison.Ordinal);

    [Fact]
    public void WorktreePassesAReviewersLegworkRunnerCheckingOutAScratchClone()
    {
        var rig = TreeRig();
        Assert.Equal(string.Empty, Chain(rig, BashAsSubagent("task-gopher:task-gopher", Line(rig, ScratchCheckout))));
        Assert.Empty(SoftRows(rig));
    }

    [Theory]
    [InlineData("[remote \"origin\"]\n\turl = /r/.claude/worktrees/s\n[remote \"up\"]\n\turl = /x/include/y\n")]
    [InlineData("[branch \"worktree-fix\"]\n\tremote = origin\n")]
    [InlineData("[remote \"o]include\"]\n\turl = /x\n")]
    public void WorktreePassesAScratchCloneWhoseConfigOnlyNamesWorktreeOrIncludeInAValueOrSubsection(string extra)
    {
        var rig = TreeRig();
        File.AppendAllText(rig.Sandbox.Root + "/clone/.git/config", extra);
        Assert.Equal(string.Empty, Chain(rig, BashAsSubagent("task-gopher:task-gopher", Line(rig, ScratchCheckout))));
        Assert.Empty(SoftRows(rig));
    }

    private static readonly string LongChain = string.Concat(Enumerable.Repeat("[" + new string('a', 200) + "]", 200));

    [Fact]
    public void WorktreePassesAScratchCloneWithALongChainOfHeadersQuickly()
    {
        var rig = TreeRig();
        File.AppendAllText(rig.Sandbox.Root + "/clone/.git/config", LongChain + "\n");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(string.Empty, Chain(rig, BashAsSubagent("task-gopher:task-gopher", Line(rig, ScratchCheckout))));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
        Assert.Empty(SoftRows(rig));
    }

    [Theory]
    [InlineData("worktree")]
    [InlineData("chain-worktree")]
    [InlineData("worktree-oneline")]
    [InlineData("worktree-case")]
    [InlineData("worktreeconfig")]
    [InlineData("include")]
    [InlineData("includeif")]
    [InlineData("chained")]
    [InlineData("chained-include")]
    [InlineData("chained-quoted")]
    [InlineData("gitfile")]
    [InlineData("link")]
    [InlineData("noconfig")]
    [InlineData("commondir")]
    [InlineData("configworktree")]
    public void NegativeWorktreeStillBouncesAScratchCloneWhoseGitCouldWriteElsewhere(string shape)
    {
        var rig = TreeRig();
        var git = rig.Sandbox.Root + "/clone/.git";
        switch (shape)
        {
            case "worktree":
                File.AppendAllText(git + "/config", "[core]\n\tworktree = " + rig.Sandbox.Root + "/proj\n");
                break;
            case "include":
                File.AppendAllText(git + "/config", "[include]\n\tpath = /elsewhere/config\n");
                break;
            case "worktree-oneline":
                File.AppendAllText(git + "/config", "[core] worktree = " + rig.Sandbox.Root + "/proj\n");
                break;
            case "worktree-case":
                File.AppendAllText(git + "/config", "[core]\n\tWorkTree = " + rig.Sandbox.Root + "/proj\n");
                break;
            case "worktreeconfig":
                File.AppendAllText(git + "/config", "[extensions]\n\tworktreeConfig = true\n");
                break;
            case "includeif":
                File.AppendAllText(git + "/config", "[includeIf \"gitdir:/x/\"]\n\tpath = /elsewhere/config\n");
                break;
            case "chain-worktree":
                File.AppendAllText(git + "/config", LongChain + "worktree = /p\n");
                break;
            case "chained":
                File.AppendAllText(git + "/config", "[a][core] worktree = " + rig.Sandbox.Root + "/proj\n");
                break;
            case "chained-include":
                File.AppendAllText(git + "/config", "[a] [include]\n\tpath = /elsewhere/config\n");
                break;
            case "chained-quoted":
                File.AppendAllText(git + "/config", "[x \"a]b\"][core] worktree = " + rig.Sandbox.Root + "/proj\n");
                break;
            case "noconfig":
                File.Delete(git + "/config");
                break;
            case "commondir":
                File.WriteAllText(git + "/commondir", rig.Sandbox.Root + "/proj/.git\n");
                break;
            case "configworktree":
                File.WriteAllText(git + "/config.worktree", "[core]\n\tbare = false\n");
                break;
            default:
                Directory.Delete(git, recursive: true);
                if (shape == "gitfile")
                {
                    File.WriteAllText(git, "gitdir: " + rig.Sandbox.Root + "/proj/.git\n");
                }
                else
                {
                    Directory.CreateSymbolicLink(git, rig.Sandbox.Root + "/proj/.git");
                }

                break;
        }

        AssertHoldsThenGivesUp(rig, "worktree", BashAsSubagent("task-gopher:task-gopher", Line(rig, ScratchCheckout)));
    }

    [Theory]
    [InlineData("git -C {root} checkout main")]
    [InlineData("git checkout --detach abc")]
    [InlineData("git -C {link} checkout main")]
    [InlineData("git -C $TMPDIR/clone checkout main")]
    [InlineData(ScratchCheckout + " && git checkout main")]
    [InlineData("GIT_WORK_TREE={root} " + ScratchCheckout)]
    [InlineData("export GIT_WORK_TREE={root}; " + ScratchCheckout)]
    [InlineData("A=1 " + ScratchCheckout)]
    public void NegativeWorktreeStillBouncesALegworkRunnersCheckoutInTheTreeOrUnresolved(string command)
    {
        var rig = TreeRig();
        AssertHoldsThenGivesUp(rig, "worktree", BashAsSubagent("task-gopher:task-gopher", Line(rig, command)));
    }

    [Fact]
    public void NegativeWorktreeStillBouncesATreePathSpelledInAnotherCaseOnMacOs()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        var rig = TreeRig();
        AssertHoldsThenGivesUp(rig, "worktree", BashAsSubagent("task-gopher:task-gopher", "git -C " + rig.Sandbox.Root + "/PROJ checkout main"));
    }

    [Fact]
    public void NegativeWorktreeStillBouncesAScratchCheckoutFromANonLegworkSubagentOrTheMemberItself()
    {
        var gp = TreeRig(member: true);
        AssertHoldsThenGivesUp(gp, "worktree", BashAsSubagent("general-purpose", Line(gp, ScratchCheckout)));
        var self = TreeRig(member: true);
        AssertHoldsThenGivesUp(self, "worktree", BashAs(string.Empty, Line(self, ScratchCheckout)));
    }

    [Fact]
    public void WorktreeFallsBackToTheExpectedRootAndBouncesWhenNoRootIsKnown()
    {
        var none = TreeRig(git: false);
        AssertHoldsThenGivesUp(none, "worktree", BashAsSubagent("task-gopher:task-gopher", Line(none, ScratchCheckout)));
        // With no checkout above the cwd, WRANGL_EXPECTED_ROOT is the tree: `/` holds the clone, /tmp/x does not.
        var all = TreeRig(git: false, env: new() { ["WRANGL_EXPECTED_ROOT"] = "/" });
        AssertHoldsThenGivesUp(all, "worktree", BashAsSubagent("task-gopher:task-gopher", Line(all, ScratchCheckout)));
        var rig = TreeRig(git: false, env: new() { ["WRANGL_EXPECTED_ROOT"] = "/tmp/x" });
        Assert.Equal(string.Empty, Chain(rig, BashAsSubagent("task-gopher:task-gopher", Line(rig, ScratchCheckout))));
        Assert.Empty(SoftRows(rig));
    }

    private static string Dispatch(string subagentType, string prompt) =>
        Event("Agent", string.Empty, new JsonObject { ["subagent_type"] = subagentType, ["prompt"] = prompt, ["description"] = "d" });

    [Fact]
    public void ALegworkDispatchPassesWithNoRow()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, Dispatch("wrangl:task-runner", "run the suite")));
        Assert.Empty(SoftRows(rig));
    }

    [Theory]
    [InlineData("wrangl:qa")]
    [InlineData("wrangl:backlog-groomer")]
    public void AQaOrLegworkSubagentDispatchGetsNoRouteOrMsgNudge(string subagentType)
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, Dispatch(subagentType, "run the full suite at abc1234")));
        Assert.Empty(SoftRows(rig));
    }

    [Fact]
    public void ReviewerWritePassesAnImplementor()
    {
        var rig = SoftRig();
        Assert.Equal(string.Empty, Chain(rig, WriteAs("wrangl:implementor", "/w/src/Foo.cs")));
        Assert.Empty(SoftRows(rig));
    }

    /// <summary>ah2-562: the guard keys on class review, not the name; a custom implement-class role is the nearest non-match.</summary>
    [Fact]
    public void ReviewerWriteBouncesACustomReviewClassRoleButNotACustomImplementor()
    {
        var rig = SoftRig();
        Directory.CreateDirectory(rig.Sandbox.Root + "/proj/.claude/ah2");
        File.WriteAllText(rig.Sandbox.Root + "/proj/.claude/ah2/agent-hierarchy.json",
            """{"version":1,"roles":{"critic":{"class":"review","agent":"acme:critic"},"builder":{"class":"implement","agent":"acme:builder"}}}""");

        var first = rig.Run("pretooluse-chain", WriteAs("acme:critic", "/w/src/Foo.cs"));
        Assert.True(IsDenied(first));
        Assert.Contains("--from critic", Reason(first), StringComparison.Ordinal);
        Assert.Equal(string.Empty, Chain(rig, WriteAs("acme:builder", "/w/src/Foo.cs")));
    }

    /// <summary>ah2-562 Amendment 1: a review-class role's write folders let through only paths inside its work tree that match a glob.</summary>
    [Fact]
    public void ReviewerWriteLetsAReviewRoleWriteOnlyItsDeclaredFolders()
    {
        // the member's own tree is WRANGL_EXPECTED_ROOT, so it must exist before the rig: a temp dir of its own
        var proj = Directory.CreateTempSubdirectory("ah-writes-").FullName;
        try
        {
            var rig = SoftRig(new() { ["WRANGL_EXPECTED_ROOT"] = proj });
            Directory.CreateDirectory(proj + "/.claude/ah2");
            Directory.CreateDirectory(proj + "/.git");
            File.WriteAllText(proj + "/.claude/ah2/agent-hierarchy.json",
                """{"version":1,"roles":{"tester":{"class":"review","agent":"acme:tester","writes":["tests/automation/**"]}}}""");
            string Write(string path) => InCwd(WriteAs("acme:tester", path), proj);

            Assert.Equal(string.Empty, Chain(rig, Write(proj + "/tests/automation/a.py")));
            var bounced = rig.Run("pretooluse-chain", Write(proj + "/src/Foo.cs"));
            Assert.True(IsDenied(bounced));
            Assert.Contains("tester writes only its own response and: tests/automation/**", Reason(bounced), StringComparison.Ordinal);
            Assert.True(IsDenied(rig.Run("pretooluse-chain", Write(proj + "/tests/automation/../../src/Bar.cs"))));
            Assert.True(IsDenied(rig.Run("pretooluse-chain", Write("/elsewhere/tests/automation/a.py"))));

            // a link is followed before the glob is matched; a relative path is taken against the cwd
            Directory.CreateDirectory(proj + "/src");
            Directory.CreateDirectory(proj + "/tests/automation");
            Directory.CreateSymbolicLink(proj + "/tests/automation/out", proj + "/src");
            Assert.True(IsDenied(rig.Run("pretooluse-chain", Write(proj + "/tests/automation/out/Foo.cs"))));
            Assert.Equal(string.Empty, Chain(rig, Write("tests/automation/b.py")));
        }
        finally
        {
            Directory.Delete(proj, recursive: true);
        }
    }

    /// <summary>
    /// ah2-562 V10: a cd into another checkout does not lend it the member's globs (its own tree is WRANGL_EXPECTED_ROOT); with no
    /// expected root and no recorded tree, the cwd's checkout is no root at all.
    /// </summary>
    [Fact]
    public void ReviewerWriteKeepsTheWriteFoldersToTheMembersOwnTree()
    {
        var config = """{"version":1,"roles":{"tester":{"class":"review","agent":"acme:tester","writes":["tests/automation/**"]}}}""";
        static void Tree(string tree, string config)
        {
            Directory.CreateDirectory(tree + "/.git");
            Directory.CreateDirectory(tree + "/.claude/ah2");
            File.WriteAllText(tree + "/.claude/ah2/agent-hierarchy.json", config);
        }

        var rig = SoftRig(new() { ["WRANGL_EXPECTED_ROOT"] = "/ah-test/own-tree" });
        var other = rig.Sandbox.Root + "/other";
        Tree(other, config);
        Assert.True(IsDenied(rig.Run("pretooluse-chain", InCwd(WriteAs("acme:tester", other + "/tests/automation/a.py"), other))));

        var unrecorded = SoftRig();
        var proj = unrecorded.Sandbox.Root + "/proj";
        Tree(proj, config);
        Assert.True(IsDenied(unrecorded.Run("pretooluse-chain", InCwd(WriteAs("acme:tester", proj + "/tests/automation/a.py"), proj))));
    }

    /// <summary>
    /// ah2-567 Amendment 4: a review-class member writes inside its own scratch directory (a direct child of <c>&lt;ah home&gt;/t</c>)
    /// with nothing declared; another member's scratch, a TMPDIR outside <c>&lt;ah home&gt;/t</c>, and a link out of scratch are bounced.
    /// </summary>
    [Fact]
    public void ReviewerWriteLetsAReviewMemberWriteOnlyItsOwnScratch()
    {
        var home = Directory.CreateTempSubdirectory("ah-scratch-").FullName;
        try
        {
            var own = home + "/t/aaaa1111";
            Directory.CreateDirectory(own);
            Directory.CreateDirectory(home + "/t/bbbb2222");
            Rig Rig(string tmpdir)
            {
                var rig = SoftRig(new() { ["AH_HOME"] = home, ["TMPDIR"] = tmpdir });
                Directory.CreateDirectory(rig.Sandbox.Root + "/proj/.claude/ah2");
                File.WriteAllText(rig.Sandbox.Root + "/proj/.claude/ah2/agent-hierarchy.json",
                    """{"version":1,"roles":{"critic":{"class":"review","agent":"acme:critic"}}}""");
                return rig;
            }

            var rig = Rig(own);
            var src = rig.Sandbox.Root + "/proj/src/Foo.cs";
            foreach (var agent in new[] { "wrangl:reviewer", "acme:critic" })
            {
                Assert.Equal(string.Empty, Chain(rig, WriteAs(agent, own + "/notes.md")));
                var bounced = rig.Run("pretooluse-chain", WriteAs(agent, src));
                Assert.True(IsDenied(bounced));
                Assert.Contains("its scratch directory " + Ah.Core.Text.PathGuard.RealPath(own, strict: true), Reason(bounced), StringComparison.Ordinal);
                Assert.True(IsDenied(rig.Run("pretooluse-chain", WriteAs(agent, own + "/../bbbb2222/x"))));
            }

            // a link inside scratch that points into the checkout is followed out of it
            Directory.CreateDirectory(rig.Sandbox.Root + "/proj/src");
            Directory.CreateSymbolicLink(own + "/src", rig.Sandbox.Root + "/proj/src");
            Assert.True(IsDenied(rig.Run("pretooluse-chain", WriteAs("wrangl:reviewer", own + "/src/Foo.cs"))));

            // a TMPDIR that is not a direct child of <ah home>/t is no scratch: /tmp/x, and a path inside the checkout
            Assert.True(IsDenied(Rig("/tmp/x").Run("pretooluse-chain", WriteAs("wrangl:reviewer", "/tmp/x/notes.md"))));
            var tmp = home + "/proj/tmp";
            Directory.CreateDirectory(home + "/proj/.git");
            Directory.CreateDirectory(tmp);
            Assert.True(IsDenied(Rig(tmp).Run("pretooluse-chain", InCwd(WriteAs("wrangl:reviewer", tmp + "/notes.md"), home + "/proj"))));

            // a TMPDIR that is a link under <ah home>/t into the checkout: its real path leaves t, so it is no scratch
            Directory.CreateSymbolicLink(home + "/t/cccc3333", tmp);
            var linked = Rig(home + "/t/cccc3333").Run("pretooluse-chain", WriteAs("wrangl:reviewer", home + "/t/cccc3333/notes.md"));
            Assert.True(IsDenied(linked));
            Assert.DoesNotContain("its scratch directory", Reason(linked), StringComparison.Ordinal);

            // the team row's recorded tmp is preferred over TMPDIR: the row's directory is allowed, the other valid TMPDIR is not
            var recorded = Rig(home + "/t/bbbb2222");
            AutoTrackTests.WriteTeam(recorded, new JsonObject
            {
                ["members"] = new JsonArray { new JsonObject { ["name"] = "rev-1", ["role"] = "reviewer", ["session_id"] = "sess-1", ["tmp"] = own } },
            });
            recorded.PutPeers(HierDir(recorded), "{\"type\":\"peer\",\"status\":\"up\",\"session_id\":\"sess-1\",\"team\":\"tm\",\"role\":\"reviewer\",\"ts\":\"" + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + "\"}\n");
            Assert.Equal(string.Empty, Chain(recorded, WriteAs("wrangl:reviewer", own + "/notes.md")));
            Assert.True(IsDenied(recorded.Run("pretooluse-chain", WriteAs("wrangl:reviewer", home + "/t/bbbb2222/x"))));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static string InCwd(string eventJson, string cwd)
    {
        var e = JsonText.Parse(eventJson).AsObject();
        e["cwd"] = cwd;
        return JsonText.Stringify(e, 0);
    }

    /// <summary>
    /// ah2-1108: member impl-1 (this session) records tmp <c>t/own</c> and impl-2 records <c>t/other</c>; each holds a clean linked tree of
    /// <c>src</c> (<c>rv1</c>, <c>rv2</c>) detached at a commit on origin. With <paramref name="ownTmp"/> false impl-1's row has no tmp.
    /// The gate's git runs through a real process runner.
    /// </summary>
    private static (Rig Rig, Func<GateServices> Services) OwnTreeRig(
        bool ownTmp = true, Action<string, JsonObject, JsonObject>? rows = null, Func<Rig, Ah.Abstractions.IProcessRunner, Ah.Abstractions.IProcessRunner>? runner = null,
        Ah.Abstractions.IProcessTable? processTable = null)
    {
        var rig = SoftRig(new() { ["WRANGL_TEAM_FILE"] = "/x/team.json" }, processTable);
        var root = rig.Sandbox.Root;
        Directory.CreateDirectory(root + "/proj/.git");
        var src = root + "/src";
        Directory.CreateDirectory(src);
        GitIn(src, "init", "-q", "-b", "main");
        GitIn(src, "-c", "user.email=t@t", "-c", "user.name=t", "commit", "--allow-empty", "-q", "-m", "a");
        GitIn(src, "update-ref", "refs/remotes/origin/main", "HEAD");
        GitIn(src, "remote", "add", "origin", "https://example.invalid/x.git");
        Directory.CreateDirectory(root + "/t/own");
        Directory.CreateDirectory(root + "/t/other");
        GitIn(src, "worktree", "add", "-q", "--detach", root + "/t/own/rv1", "HEAD");
        GitIn(src, "worktree", "add", "-q", "--detach", root + "/t/other/rv2", "HEAD");
        var own = new JsonObject { ["name"] = "impl-1", ["role"] = "implementor", ["session_id"] = "sess-1" };
        if (ownTmp)
        {
            own["tmp"] = root + "/t/own";
        }

        var other = new JsonObject { ["name"] = "impl-2", ["role"] = "implementor", ["session_id"] = "sess-2", ["tmp"] = root + "/t/other" };
        rows?.Invoke(root, own, other);
        AutoTrackTests.WriteTeam(rig, new JsonObject { ["members"] = new JsonArray { own, other } });
        rig.PutPeers(HierDir(rig), "{\"type\":\"peer\",\"status\":\"up\",\"session_id\":\"sess-1\",\"team\":\"tm\",\"role\":\"implementor\",\"ts\":\"" + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + "\"}\n");
        var services = rig.Services with
        {
            Advisory = new AdvisoryServices(
                null!, null!, null!, null!, (runner ?? ((_, real) => real))(rig, Ah.Platform.PlatformModule.CreateProcessRunner()), null!, null!, null!, null!, null!, null!),
        };
        return (rig, () => services);
    }

    /// <summary>
    /// A git runner for the time-budget cases: records each call's timeout, moves the rig's clock on by <paramref name="step"/> per call,
    /// and with <paramref name="hang"/> answers every call as timed out without running it; otherwise runs it for real.
    /// </summary>
    private sealed class SlowGit(Rig rig, Ah.Abstractions.IProcessRunner real, TimeSpan step, bool hang) : Ah.Abstractions.IProcessRunner
    {
        internal List<TimeSpan?> Timeouts { get; } = [];

        public Ah.Abstractions.ProcessResult Run(Ah.Abstractions.ProcessRequest request)
        {
            Timeouts.Add(request.Timeout);
            var clock = (Ah.TestKit.FakeClock)rig.Services.Clock;
            clock.UtcNow += step;
            return hang
                ? new Ah.Abstractions.ProcessResult(null, null, TimedOut: true, Truncated: false, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty)
                : real.Run(request);
        }
    }

    [Fact]
    public void NegativeSlowGitDuringTheOwnTreePassGivesTheUnchangedBounceAndEachCallWaitsTwoSeconds()
    {
        SlowGit? slow = null;
        var (rig, services) = OwnTreeRig(runner: (r, real) => slow = new SlowGit(r, real, TimeSpan.FromSeconds(2), hang: true));

        var outcome = rig.Run("pretooluse-chain", BashAs(string.Empty, "git -C " + rig.Sandbox.Root + "/t/own/rv1 checkout --detach HEAD"), services: services);

        Assert.True(IsDenied(outcome));
        Assert.Contains("switching this member's tree or branch is the Orchestrator's call.", Reason(outcome), StringComparison.Ordinal);
        Assert.DoesNotContain("timed out", Reason(outcome), StringComparison.Ordinal);
        Assert.NotEmpty(slow!.Timeouts);
        Assert.All(slow.Timeouts, t => Assert.Equal(TimeSpan.FromSeconds(2), t));
    }

    /// <summary>Six git calls at 1 s each fit the 8 s budget and pass; at 3 s each the fourth call is past it, so the pass bounces.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(3, true)]
    public void TheOwnTreePassStopsOnceEightSecondsAreSpent(int secondsPerCall, bool bounces)
    {
        var (rig, services) = OwnTreeRig(runner: (r, real) => new SlowGit(r, real, TimeSpan.FromSeconds(secondsPerCall), hang: false));

        var outcome = rig.Run("pretooluse-chain", BashAs(string.Empty, "git -C " + rig.Sandbox.Root + "/t/own/rv1 checkout --detach HEAD"), services: services);

        Assert.Equal(bounces, IsDenied(outcome));
    }

    [Fact]
    public void AWorktreeApprovalStillLiftsASwitchWhoseOwnTreePassTimedOut()
    {
        var (rig, services) = OwnTreeRig(runner: (r, real) => new SlowGit(r, real, TimeSpan.FromSeconds(2), hang: true));
        Approve(rig, "impl-1");

        Assert.Equal(string.Empty, Text(rig.Run("pretooluse-chain", BashAs(string.Empty, "git -C " + rig.Sandbox.Root + "/t/own/rv1 checkout --detach HEAD"), services: services)));
        Assert.Equal("impl-1", Assert.Single(SoftRows(rig, "approved")).Member("member")!.Value.AsString());
    }

    [Fact]
    public void AMembersSwitchOfItsOwnCleanTreeUnderItsTmpPassesWithNoApproval()
    {
        var (rig, services) = OwnTreeRig();
        var tree = rig.Sandbox.Root + "/t/own/rv1";

        Assert.Equal(string.Empty, Text(rig.Run("pretooluse-chain", BashAs(string.Empty, "git -C " + tree + " checkout --detach HEAD"), services: services)));
        Assert.Equal(string.Empty, Text(rig.Run("pretooluse-chain", BashAs(string.Empty, "git -C " + tree + " switch --detach HEAD"), services: services)));
        Assert.Empty(SoftRows(rig));
    }

    [Theory]
    [InlineData("dirty")]
    [InlineData("unpushed")]
    [InlineData("other-members-tmp")]
    [InlineData("forced")]
    [InlineData("no-tmp")]
    [InlineData("index-lock")]
    [InlineData("tmp-itself")]
    [InlineData("tmp-shared-spelled-differently")]
    [InlineData("tmp-is-root")]
    public void NegativeAMembersSwitchOfATreeItDoesNotOwnCleanStillBouncesWithTheSameText(string shape)
    {
        var (rig, services) = OwnTreeRig(ownTmp: shape != "no-tmp", rows: (root, own, other) =>
        {
            if (shape == "tmp-shared-spelled-differently")
            {
                other["tmp"] = root + "/t/own/";
            }
            else if (shape == "tmp-is-root")
            {
                own["tmp"] = "/";
            }
        });
        var root = rig.Sandbox.Root;
        var tree = root + "/t/own/rv1";
        var command = "git -C " + tree + " checkout --detach HEAD";
        switch (shape)
        {
            case "dirty":
                File.WriteAllText(tree + "/new.txt", "x");
                break;
            case "unpushed":
                GitIn(tree, "-c", "user.email=t@t", "-c", "user.name=t", "commit", "--allow-empty", "-q", "-m", "local");
                break;
            case "other-members-tmp":
                command = "git -C " + root + "/t/other/rv2 checkout --detach HEAD";
                break;
            case "forced":
                command = "git -C " + tree + " checkout -f --detach HEAD";
                break;
            case "index-lock":
                File.WriteAllText(root + "/src/.git/worktrees/rv1/index.lock", string.Empty);
                break;
            case "tmp-itself":
                // a clean repo of its own whose top is the tmp, so only the strictly-inside check refuses it
                GitIn(root + "/t/own", "init", "-q", "-b", "main");
                GitIn(root + "/t/own", "-c", "user.email=t@t", "-c", "user.name=t", "commit", "--allow-empty", "-q", "-m", "a");
                GitIn(root + "/t/own", "update-ref", "refs/remotes/origin/main", "HEAD");
                GitIn(root + "/t/own", "remote", "add", "origin", "https://example.invalid/x.git");
                File.WriteAllText(root + "/t/own/.gitignore", "rv1/\n");
                GitIn(root + "/t/own", "add", ".gitignore");
                GitIn(root + "/t/own", "-c", "user.email=t@t", "-c", "user.name=t", "commit", "-q", "-m", "b");
                GitIn(root + "/t/own", "update-ref", "refs/remotes/origin/main", "HEAD");
                command = "git -C " + root + "/t/own checkout --detach HEAD";
                break;
        }

        var outcome = rig.Run("pretooluse-chain", BashAs(string.Empty, command), services: services);

        Assert.True(IsDenied(outcome));
        Assert.Contains("switching this member's tree or branch is the Orchestrator's call.", Reason(outcome), StringComparison.Ordinal);
        Assert.Equal("worktree", Assert.Single(SoftRows(rig, "bounce")).Member("rule")!.Value.AsString());
    }

    /// <summary>Rewrites team <c>tm</c> with <paramref name="edit"/> applied to member <paramref name="member"/>'s row.</summary>
    private static void EditRow(Rig rig, string member, Action<JsonObject> edit)
    {
        var path = rig.Services.Roster.TeamPath(HierDir(rig), "tm");
        var doc = JsonText.Parse(File.ReadAllText(path)).AsObject().Clone();
        var members = new JsonArray();
        foreach (var row in doc.Get("members")!.Value.AsArray())
        {
            var next = row.AsObject().Clone();
            if (next.Get("name") is { IsText: true } n && n.AsString() == member)
            {
                edit(next);
            }

            members.Add(next);
        }

        doc["members"] = members;
        File.WriteAllBytes(path, JsonText.ToUtf8(doc, 0));
    }

    /// <summary>
    /// ah2-1372: a clean linked tree of <c>src</c> at <c>src/&lt;under&gt;/&lt;name&gt;</c>; with <paramref name="recordIn"/> its real path is
    /// the <c>added_trees</c> of that member's row (impl-1 is this session; impl-2 another member).
    /// </summary>
    private static string AddedTree(Rig rig, string name, string? recordIn, string under = ".claude/worktrees")
    {
        var root = rig.Sandbox.Root;
        var tree = root + "/src/" + under + "/" + name;
        GitIn(root + "/src", "worktree", "add", "-q", "--detach", tree, "HEAD");
        if (recordIn is not null)
        {
            EditRow(rig, recordIn, row => row["added_trees"] = new JsonArray { Ah.Core.Text.PathGuard.RealPath(tree, strict: true)! });
        }

        return tree;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMembersSwitchOfACleanTreeItAddedUnderClaudeWorktreesPassesAndBouncesOnceTheEntryIsGone(bool tmp)
    {
        // with no usable tmp (`none (…)`) the added tree is still the member's own: case 3 needs no tmp
        var (rig, services) = OwnTreeRig(ownTmp: tmp, rows: (_, own, _) =>
        {
            if (!tmp)
            {
                own["tmp"] = "none (no scratch)";
            }
        });
        var tree = AddedTree(rig, "x", "impl-1");
        var command = "git -C " + tree + " switch --detach HEAD";

        Assert.Equal(string.Empty, Text(rig.Run("pretooluse-chain", BashAs(string.Empty, command), services: services)));
        Assert.Empty(SoftRows(rig));

        // the assertion can fail: with the entry gone the same switch bounces with today's text
        EditRow(rig, "impl-1", row => row["added_trees"] = new JsonArray());
        var outcome = rig.Run("pretooluse-chain", BashAs(string.Empty, command), services: services);
        Assert.True(IsDenied(outcome));
        Assert.Contains("switching this member's tree or branch is the Orchestrator's call.", Reason(outcome), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("forced")]
    [InlineData("other-members-record")]
    [InlineData("recorded-outside-claude-worktrees")]
    [InlineData("malformed-record")]
    public void NegativeASwitchOfAnAddedTreeTheMemberDoesNotOwnCleanBouncesWithTheSameText(string shape)
    {
        var (rig, services) = OwnTreeRig();
        var tree = shape switch
        {
            "other-members-record" => AddedTree(rig, "y", "impl-2"),
            "recorded-outside-claude-worktrees" => AddedTree(rig, "z", "impl-1", under: "wt"),
            "malformed-record" => AddedTree(rig, "x", null),
            _ => AddedTree(rig, "x", "impl-1"),
        };
        if (shape == "malformed-record")
        {
            EditRow(rig, "impl-1", row => row["added_trees"] = new JsonArray { 7, "src/.claude/worktrees/x" });
        }

        var command = "git -C " + tree + (shape == "forced" ? " switch -f --detach HEAD" : " switch --detach HEAD");
        var outcome = rig.Run("pretooluse-chain", BashAs(string.Empty, command), services: services);

        Assert.True(IsDenied(outcome));
        Assert.Contains("switching this member's tree or branch is the Orchestrator's call.", Reason(outcome), StringComparison.Ordinal);
        Assert.Equal("worktree", Assert.Single(SoftRows(rig, "bounce")).Member("rule")!.Value.AsString());
    }

    /// <summary>
    /// ah2-1372 Part A: this session (no recorded tmp) leads lane <c>mgr-ws1</c> when <paramref name="leads"/>, by the owner process proof;
    /// manager <c>mgr</c> records <c>ws1</c>'s work tree <c>src/lane1</c> and <c>ws2</c>'s <c>src/lane2</c>, both clean.
    /// </summary>
    [Theory]
    [InlineData(true, "lane1", false)]
    [InlineData(true, "lane2", true)]
    [InlineData(false, "lane1", true)]
    public void ALaneLeadWithNoTmpSwitchesOnlyItsOwnCleanStreamTreeWithNoApproval(bool leads, string target, bool bounces)
    {
        var (rig, services) = OwnTreeRig(ownTmp: false, processTable: new AutoTrackTests.OwnerTable());
        var root = rig.Sandbox.Root;
        foreach (var lane in new[] { "lane1", "lane2" })
        {
            GitIn(root + "/src", "worktree", "add", "-q", "--detach", root + "/src/" + lane, "HEAD");
        }

        var dir = HierDir(rig);
        File.WriteAllText(
            rig.Services.Roster.TeamPath(dir, "mgr"),
            "{\"version\":1,\"orchestrator\":{\"session_id\":\"sess-mgr\"},\"members\":[],\"streams\":{\"ws1\":{\"state\":\"open\",\"worktree\":\"" + root + "/src/lane1\"},"
            + "\"ws2\":{\"state\":\"open\",\"worktree\":\"" + root + "/src/lane2\"}}}");
        File.WriteAllText(
            rig.Services.Roster.TeamPath(dir, "mgr-ws1"),
            "{\"version\":1,\"orchestrator\":{\"pid\":" + (leads ? AutoTrackTests.OwnerPid : 99) + ",\"pid_start\":\"" + AutoTrackTests.OwnerStart + "\"},\"members\":[],"
            + "\"parent\":{\"team\":\"mgr\",\"stream\":\"ws1\"}}");

        var outcome = rig.Run("pretooluse-chain", BashAs(string.Empty, "git -C " + root + "/src/" + target + " switch --detach HEAD"), services: services);

        Assert.Equal(bounces, IsDenied(outcome));
        if (!bounces)
        {
            Assert.Equal(string.Empty, Text(outcome));
        }
    }
}
