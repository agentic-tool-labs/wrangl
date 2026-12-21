using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>The clean-close token of <c>dismiss</c>: minted only for a clean member of a run the user handed over, re-derived at the close.</summary>
public sealed partial class RosterTeamVerbTests
{
    private const string OrchSession = "sess-orch";

    private void CloseAnchor(string id) =>
        Ah.TestKit.TestMsgStore.Plant(
            _sandbox.AhHome,
            Path.Combine(Hierarchy, "msgs", id + "--orchestrator--pipeline-run-anchor--response.md"),
            $"---\nid: {id}\ntype: response\nto: orchestrator\nfrom: orchestrator\nslug: pipeline-run-anchor\nteam: proj\ncreated: {DateTimeOffset.UtcNow:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}\n---\n\n## [1] status\n- done\n");

    private const string CleanAnchorId = "20261016-020000-anch";

    private string _origin = string.Empty;

    private static string StampNow(int minutesAgo) =>
        DateTimeOffset.UtcNow.AddMinutes(-minutesAgo).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>An open run anchor of team proj with the given <c>authority:</c> line; <paramref name="answered"/> records the user's surrogate answer.</summary>
    private void CleanAnchor(string authority = "surrogate", bool answered = true, string id = CleanAnchorId)
    {
        var msgs = Path.Combine(Hierarchy, "msgs");
        Directory.CreateDirectory(msgs);
        _ = Ah.TestKit.TestMsgStore.Plant(
            _sandbox.AhHome,
            Path.Combine(msgs, id + "--orchestrator--pipeline-run-anchor--request.md"),
            $"---\nid: {id}\ntype: request\nto: orchestrator\nfrom: orchestrator\nslug: pipeline-run-anchor\nteam: proj\ncreated: {StampNow(3)}\n---\n\n## constraints\n   authority: {authority}\n");
        if (answered)
        {
            var question = "Who decides during this run?";
            var row = JsonText.Stringify(
                new JsonObject
                {
                    ["at"] = StampNow(5),
                    ["session_id"] = OrchSession,
                    ["questions"] = new JsonArray { new JsonObject { ["header"] = "Authority", ["question"] = question } },
                    ["response"] = new JsonObject { ["answers"] = new JsonObject { [question] = "Orchestrator acts for me (this run)" } },
                },
                0);
            Directory.CreateDirectory(Hierarchy);
            File.AppendAllText(Path.Combine(Hierarchy, "asks.jsonl"), row + "\n");
        }
    }

    private string CleanMember(string name, string pane, string? stream) =>
        Member("implementor", name, pane).TrimEnd('}') + (stream is null ? string.Empty : $",\"stream\":\"{stream}\"") + "}";

    private void WriteCleanTeam(string members, string streamState = "done", string extra = "") =>
        WriteTeam(
            "proj",
            LiveTeamJson("tmux", members).Replace("\"session_id\":null", $"\"session_id\":\"{OrchSession}\"", StringComparison.Ordinal).TrimEnd('}')
            + ",\"streams\":{\"s1\":{\"state\":\"" + streamState + "\"}}" + extra + "}");

    /// <summary>A real repository at the project with an <c>origin</c> remote, whose HEAD is pushed to <paramref name="pushedTo"/> (nothing pushed when null).</summary>
    private string ArrangeCleanRepo(string? pushedTo = "refs/heads/main", bool withOrigin = true)
    {
        Directory.CreateDirectory(Project);
        if (Directory.Exists(Path.Combine(Project, ".git")))
        {
            Directory.Delete(Path.Combine(Project, ".git"), recursive: true);
        }

        RealGit("init", "-q");
        File.WriteAllText(Path.Combine(Project, "a.txt"), "a");
        RealGit("add", "a.txt");
        RealGit("commit", "-q", "-m", "one");
        if (withOrigin)
        {
            _origin = Path.Combine(_sandbox.Root, "origin.git");
            RealGit("init", "-q", "--bare", _origin);
            RealGit("remote", "add", "origin", _origin);
            if (pushedTo is not null)
            {
                RealGit("push", "-q", "origin", "HEAD:" + pushedTo);
            }
        }

        _runner.GitPassthrough = RealRunner();
        return RealGit("rev-parse", "HEAD");
    }

    /// <summary>One live implementor of stream s1 that answered ready at the repository's HEAD, in a run whose anchor says <paramref name="authority"/>.</summary>
    private void ArrangeCleanImplementor(string streamState = "done", string authority = "surrogate", bool answered = true, string? pushedTo = "refs/heads/main", bool withOrigin = true)
    {
        WriteCleanTeam(CleanMember(Impl, "%1", "s1"), streamState);
        PeerUp(Impl, "%1");
        var head = ArrangeCleanRepo(pushedTo, withOrigin);
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine(head)));
        CleanAnchor(authority, answered);
    }

    private (int Code, JsonValue Out, string Stderr) PlanOne(string name = Impl)
    {
        var (code, stdout, stderr) = Roster(["dismiss", name, "--plan", "--team", "proj"]);
        return (code, stdout.Length > 0 ? JsonText.Parse(stdout) : JsonValue.Null, stderr);
    }

    private (int Code, string Stdout, string Stderr) CloseOne(string token, string name = Impl, params string[] extra) =>
        Roster(["dismiss", name, "--close", "--confirm", "--plan-token", token, .. extra, "--team", "proj"]);

    private static string CleanReasons(JsonValue plan) =>
        string.Join(" | ", plan.Member("clean_close")!.Value.Member("reasons")!.Value.AsArray().Select(r => r.AsString()));

    private static bool Minted(JsonValue plan) => plan.Member("clean_close")!.Value.Member("minted")!.Value.AsBool();

    [Fact]
    public void CT1AReleasedIdleUnqueuedDoneAndShippedMemberOfASurrogateRunGetsACleanTokenThatCloses()
    {
        ArrangeCleanImplementor();

        var (code, plan, stderr) = PlanOne();
        var token = TokenOf(plan);
        var (closeCode, stdout, closeErr) = CloseOne(token);

        Assert.True(code == 0, stderr);
        Assert.True(Minted(plan), CleanReasons(plan));
        Assert.Matches("^cc1-[0-9a-f]{16}$", token);
        Assert.Contains("--plan-token " + token, plan.Member("next")!.Value.AsString(), StringComparison.Ordinal);
        Assert.True(closeCode == 0, closeErr + stdout);
        Assert.True(Killed("%1"));
    }

    [Fact]
    public void CT2AnAnchorThatSaysUserStillGetsACleanTokenThatCloses()
    {
        ArrangeCleanImplementor(authority: "user");

        var (_, plan, _) = PlanOne();
        var token = TokenOf(plan);
        var (code, _, stderr) = CloseOne(token);

        Assert.True(Minted(plan), CleanReasons(plan));
        Assert.Matches("^cc1-[0-9a-f]{16}$", token);
        Assert.True(code == 0, stderr);
        Assert.True(Killed("%1"));
    }

    [Fact]
    public void CT3NoAnchorStillGetsACleanToken()
    {
        ArrangeCleanImplementor();
        CloseAnchor(CleanAnchorId);

        var (_, none, _) = PlanOne();

        Assert.True(Minted(none), CleanReasons(none));
        Assert.Matches("^cc1-[0-9a-f]{16}$", TokenOf(none));
    }

    [Fact]
    public void CT3NegativeAnUnfinishedStreamUnderUserAuthorityGetsAnOrdinaryToken()
    {
        ArrangeCleanImplementor(streamState: "open", authority: "user");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Matches("^[0-9a-f]{16}$", TokenOf(plan));
    }

    [Fact]
    public void CT5AMemberThatBecameBusyAfterThePlanIsHeldAndNothingCloses()
    {
        ArrangeCleanImplementor();
        var token = TokenOf(PlanOne().Out);
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);

        var (code, _, _) = CloseOne(token);

        Assert.NotEqual(0, code);
        Assert.False(Killed("%1"));
    }

    [Fact]
    public void CT6AStreamThatIsNotDoneGivesAnOrdinaryTokenNamingIt()
    {
        ArrangeCleanImplementor(streamState: "open");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Matches("^[0-9a-f]{16}$", TokenOf(plan));
        Assert.Contains($"{Impl}: stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    /// <summary>
    /// ah2-755: team proj as lane s1's child team of manager mgr, whose lane branch is <c>lane-s1</c>: one live implementor that answered
    /// ready at HEAD, its stream still open, nothing on origin. <paramref name="laneAtHead"/> puts the lane branch at HEAD, else one commit behind it.
    /// </summary>
    private void ArrangeLaneChildImplementor(bool laneAtHead, string? laneTree = null, bool withOrigin = true)
    {
        WriteCleanTeam(CleanMember(Impl, "%1", "s1"), "open", ",\"parent\":{\"team\":\"mgr\",\"stream\":\"s1\"}");
        var recordedTree = laneTree is null ? string.Empty : $",\"worktree\":\"{laneTree}\"";
        WriteTeam("mgr", LiveTeamJson("tmux", string.Empty).TrimEnd('}') + ",\"streams\":{\"s1\":{\"state\":\"open\",\"branch\":\"lane-s1\",\"sub_orchestrator\":\"mgr-so-s1\"" + recordedTree + "}}}");
        PeerUp(Impl, "%1");
        ArrangeCleanRepo(pushedTo: null, withOrigin);
        RealGit("branch", "lane-s1");
        if (!laneAtHead)
        {
            File.WriteAllText(Path.Combine(Project, "b.txt"), "b");
            RealGit("add", "b.txt");
            RealGit("commit", "-q", "-m", "two");
        }

        var head = RealGit("rev-parse", "HEAD");
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine(head)));
        CleanAnchor();
    }

    [Fact]
    public void CT6LaneAChildMemberWhoseWorkIsOnTheLaneBranchIsCleanThoughItsStreamIsOpen()
    {
        ArrangeLaneChildImplementor(laneAtHead: true);

        var (code, plan, stderr) = PlanOne();

        Assert.True(code == 0, stderr);
        Assert.True(Minted(plan), CleanReasons(plan));
    }

    [Fact]
    public void CT6LaneNegativeAChildMemberWithACommitOffTheLaneBranchIsNotClean()
    {
        ArrangeLaneChildImplementor(laneAtHead: false);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("unmerged commits (1 not on the lane branch lane-s1 or origin)", CleanReasons(plan), StringComparison.Ordinal);
    }

    private string LaneCheckout => Path.Combine(_sandbox.Root, "lane-tree");

    /// <summary>ah2-887 B1: the lane moved to a second branch; the member's commit is not on the recorded lane branch but is on the lane tree's HEAD.</summary>
    [Fact]
    public void CT6LaneAChildMemberWhoseWorkIsOnTheLaneTreesHeadAfterTheLaneChangedBranchIsClean()
    {
        ArrangeLaneChildImplementor(laneAtHead: false, laneTree: LaneCheckout);
        RealGit("worktree", "add", "-q", "-b", "second", LaneCheckout, "HEAD");

        var (code, plan, stderr) = PlanOne();

        Assert.True(code == 0, stderr);
        Assert.True(Minted(plan), CleanReasons(plan));
    }

    [Fact]
    public void CT6LaneNegativeACommitTheLaneTreesHeadDoesNotReachIsNotCleanAndTheTextNamesWhatWasChecked()
    {
        ArrangeLaneChildImplementor(laneAtHead: false, laneTree: LaneCheckout);
        RealGit("worktree", "add", "-q", "-b", "second", LaneCheckout, "lane-s1");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("unmerged commits (1 not on the lane branch lane-s1, the lane tree, or origin)", CleanReasons(plan), StringComparison.Ordinal);
    }

    /// <summary>B1: a commit on an origin ref that is no backup is merged; one only on <c>origin/ah/wip/*</c> is not.</summary>
    [Theory]
    [InlineData("refs/heads/feature", true)]
    [InlineData("refs/heads/ah/wip/impl", false)]
    public void CT6LaneAChildMembersCommitPushedToOriginIsCleanUnlessOnlyABackupRefHoldsIt(string pushedTo, bool clean)
    {
        ArrangeLaneChildImplementor(laneAtHead: false);
        RealGit("push", "-q", "origin", "HEAD:" + pushedTo);
        RealGit("fetch", "-q", "origin");

        var (_, plan, _) = PlanOne();

        Assert.Equal(clean, Minted(plan));
    }

    /// <summary>B1: with no origin remote and a lane tree that is missing, or is another repository, those refs are skipped and the lane branch decides.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void CT6LaneWithNoOriginAndNoReadableLaneTreeTheLaneBranchAloneDecides(bool laneAtHead, bool foreignLaneTree)
    {
        ArrangeLaneChildImplementor(laneAtHead, laneTree: LaneCheckout, withOrigin: false);
        if (foreignLaneTree)
        {
            Directory.CreateDirectory(LaneCheckout);
            RealGit("-C", LaneCheckout, "init", "-q");
            File.WriteAllText(Path.Combine(LaneCheckout, "x.txt"), "x");
            RealGit("-C", LaneCheckout, "add", "x.txt");
            RealGit("-C", LaneCheckout, "commit", "-q", "-m", "elsewhere");
        }

        var (_, plan, _) = PlanOne();

        Assert.Equal(laneAtHead, Minted(plan));
        if (!laneAtHead)
        {
            Assert.Contains("unmerged commits (1 not on the lane branch lane-s1 or origin)", CleanReasons(plan), StringComparison.Ordinal);
            Assert.DoesNotContain("cannot tell", CleanReasons(plan), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CT6LaneNegativeAChildMemberWithAnUncommittedChangeIsNotClean()
    {
        ArrangeLaneChildImplementor(laneAtHead: true);
        File.WriteAllText(Path.Combine(Project, "a.txt"), "changed");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("dirty", CleanReasons(plan), StringComparison.Ordinal);
    }

    /// <summary>The release status of a member whose own work tree holds one commit past the run's branch, pushed to <paramref name="pushedTo"/>.</summary>
    private string StatusOfACommitPushedTo(string? pushedTo, string? releaseRef = null, bool empty = false)
    {
        ArrangeCleanImplementor();
        var tree = Path.Combine(_sandbox.Root, "member-tree");
        RealGit("worktree", "add", "-q", "-b", "member-branch", tree);
        if (!empty)
        {
            File.WriteAllText(Path.Combine(tree, "member.txt"), "work");
            RealGit("-C", tree, "add", "member.txt");
        }

        RealGit("-C", tree, "commit", "-q", "--allow-empty", "-m", "member work");
        if (pushedTo is not null)
        {
            RealGit("-C", tree, "push", "-q", "origin", "HEAD:" + pushedTo);
        }

        if (releaseRef is not null)
        {
            RealGit("config", "ah.releaseRef", releaseRef);
        }

        WriteCleanTeam(CleanMember(Impl, "%1", "s1").TrimEnd('}') + $",\"expected_root\":\"{tree}\"}}");
        var (_, plan, _) = PlanOne();
        return plan.Member("release")!.Value.Member("statuses")!.Value.AsArray().Single(s => s.Member("member")!.Value.AsString() == Impl).Member("status")!.Value.AsString();
    }

    [Fact]
    public void ACommitOnAReleaseBranchIsNotAheadThoughTheDefaultBranchLacksIt() =>
        Assert.NotEqual("ahead", StatusOfACommitPushedTo("refs/heads/ah/release-2.5.0"));

    [Fact]
    public void B372AnEmptyWipResumeCommitIsNotAhead() =>
        Assert.NotEqual("ahead", StatusOfACommitPushedTo(null, empty: true));

    [Fact]
    public void NegativeACommitOnAnotherBranchIsStillAhead() =>
        Assert.Equal("ahead", StatusOfACommitPushedTo("refs/heads/ah/releases"));

    [Fact]
    public void NegativeWithAReleaseRefSetAReleaseBranchDoesNotCount() =>
        Assert.Equal("ahead", StatusOfACommitPushedTo("refs/heads/ah/release-2.5.0", "origin/main"));

    /// <summary>
    /// ah2-968: the release row of a member of stream s1 whose branch holds one commit. The branch was cut from <c>run</c>, which is checked
    /// out in a second work tree; dismiss runs from the main checkout, a third directory, which never gets the commit. With
    /// <paramref name="merged"/> the branch is merged --no-ff into <c>run</c> from that second work tree. The stream records its base as the
    /// branch name, or as the sha of the run tip with <paramref name="shaBase"/>.
    /// </summary>
    private (string Status, string Detail, string Main) ReleaseOfAStreamCommit(bool merged, bool shaBase = false, bool baseIsCallersBranch = false)
    {
        ArrangeCleanImplementor();
        var runTree = Path.Combine(_sandbox.Root, "run-tree");
        var tree = Path.Combine(_sandbox.Root, "member-tree");
        RealGit("worktree", "add", "-q", "-b", "run", runTree);
        RealGit("worktree", "add", "-q", "-b", "member-branch", tree, "run");
        File.WriteAllText(Path.Combine(tree, "member.txt"), "work");
        RealGit("-C", tree, "add", "member.txt");
        RealGit("-C", tree, "commit", "-q", "-m", "member work");
        if (merged)
        {
            RealGit("-C", runTree, "merge", "-q", "--no-ff", "-m", "Merge stream s1", "member-branch");
        }

        var recorded = shaBase ? RealGit("rev-parse", "run") : baseIsCallersBranch ? RealGit("rev-parse", "--abbrev-ref", "HEAD") : "run";
        var member = CleanMember(Impl, "%1", "s1").TrimEnd('}') + $",\"expected_root\":\"{tree}\"}}";
        WriteTeam(
            "proj",
            LiveTeamJson("tmux", member).Replace("\"session_id\":null", $"\"session_id\":\"{OrchSession}\"", StringComparison.Ordinal).TrimEnd('}')
            + ",\"streams\":{\"s1\":{\"state\":\"done\",\"base\":\"" + recorded + "\"}}}");
        var row = PlanOne().Out.Member("release")!.Value.Member("statuses")!.Value.AsArray().Single(s => s.Member("member")!.Value.AsString() == Impl);
        return (row.Member("status")!.Value.AsString(), row.Member("detail")!.Value.AsString(), RealGit("rev-parse", "--abbrev-ref", "HEAD"));
    }

    [Fact]
    public void AStreamBranchMergedNoFfIntoItsBaseFromAnotherWorkTreeIsNotAheadWhenDismissRunsFromAThirdDirectory()
    {
        var (status, detail, _) = ReleaseOfAStreamCommit(merged: true);

        Assert.NotEqual("ahead", status);
        Assert.DoesNotContain("commit(s)", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeAStreamBranchWithOneCommitNotMergedIntoItsBaseIsAheadByOneAndTheTextNamesTheRefsCompared()
    {
        var (status, detail, main) = ReleaseOfAStreamCommit(merged: false);

        Assert.Equal("ahead", status);
        Assert.StartsWith("1 commit(s) in ", detail, StringComparison.Ordinal);
        Assert.Contains($" not on run, {main} or the release: member-branch at ", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AStreamBaseThatIsTheBranchAtTheCallersDirectoryIsNamedOnce()
    {
        var (status, detail, main) = ReleaseOfAStreamCommit(merged: false, baseIsCallersBranch: true);

        Assert.Equal("ahead", status);
        Assert.Contains($" not on {main} or the release: member-branch at ", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeAStreamWhoseBaseIsRecordedOnlyAsAShaCountsAsBeforeThoughTheBranchWasMerged()
    {
        var (status, detail, main) = ReleaseOfAStreamCommit(merged: true, shaBase: true);

        Assert.Equal("ahead", status);
        Assert.StartsWith("1 commit(s) in ", detail, StringComparison.Ordinal);
        Assert.Contains($" not on {main} or the release: member-branch at ", detail, StringComparison.Ordinal);
    }

    /// <summary>The plan for a live member whose own branch holds one commit, merged --no-ff into a pushed train when <paramref name="merged"/>.</summary>
    private JsonValue PlanOfAMemberCommit(bool merged)
    {
        ArrangeCleanImplementor();
        var tree = Path.Combine(_sandbox.Root, "member-tree");
        RealGit("worktree", "add", "-q", "-b", "member-branch", tree);
        File.WriteAllText(Path.Combine(tree, "member.txt"), "work");
        RealGit("-C", tree, "add", "member.txt");
        RealGit("-C", tree, "commit", "-q", "-m", "member work");
        if (merged)
        {
            RealGit("checkout", "-q", "-b", "train");
            RealGit("merge", "-q", "--no-ff", "-m", "ship: merge member-branch", "member-branch");
            RealGit("push", "-q", "origin", "HEAD:refs/heads/ah/train-4d");
            RealGit("checkout", "-q", "-");
        }

        WriteCleanTeam(CleanMember(Impl, "%1", "s1").TrimEnd('}') + $",\"expected_root\":\"{tree}\"}}");
        return PlanOne().Out;
    }

    [Fact]
    public void B450AMemberBranchShippedByANoFfMergeIntoThePushedTrainGetsACleanToken()
    {
        var plan = PlanOfAMemberCommit(merged: true);

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    [Fact]
    public void B450NegativeAnUnmergedMemberCommitIsStillUnshipped()
    {
        var plan = PlanOfAMemberCommit(merged: false);

        Assert.False(Minted(plan));
        Assert.Contains("unshipped commits (1 not on origin)", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void InALocalOnlyRunAnUnmergedMemberCommitIsANoteAndTheTokenIsMinted()
    {
        _localOnly = true;

        var plan = PlanOfAMemberCommit(merged: false);

        Assert.True(Minted(plan), CleanReasons(plan));
        var notes = plan.Member("clean_close")!.Value.Member("notes")!.Value.AsArray().Select(n => n.AsString()).ToList();
        Assert.Contains(notes, n => n.Contains("unshipped commits (1 not on origin), kept: the run is local-only", StringComparison.Ordinal));
    }

    [Fact]
    public void NegativeInALocalOnlyRunATreeThatCannotBeToldShippedStillHolds()
    {
        _localOnly = true;
        ArrangeCleanImplementor(withOrigin: false);
        var main = RealGit("rev-parse", "--abbrev-ref", "HEAD");
        RealGit("checkout", "-q", "--detach");
        RealGit("branch", "-q", "-D", main);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("no origin remote and no local main line: cannot tell if shipped", CleanReasons(plan), StringComparison.Ordinal);
        Assert.Null(plan.Member("clean_close")!.Value.Member("notes"));
    }

    [Fact]
    public void CT6ACommitNotOnOriginGivesAnOrdinaryTokenNamingTheUnshippedCommits()
    {
        ArrangeCleanImplementor();
        File.WriteAllText(Path.Combine(Project, "b.txt"), "b");
        RealGit("add", "b.txt");
        RealGit("commit", "-q", "-m", "two");
        var head = RealGit("rev-parse", "HEAD");
        AskRelease("20261016-040000-cccc");
        Answer("20261016-040000-cccc", StatusSection(ReadyLine(head)));

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("unshipped commits (1 not on origin)", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void ALiveMemberTheReleaseCheckHoldsIsReportedAsHeldNotAsNothingToClose()
    {
        ArrangeCleanImplementor();
        AskRelease("20261016-040000-dddd");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: release ", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberWithNoPaneStillHasNothingToClose()
    {
        WriteCleanTeam(CleanMember(Impl, "%1", "s1").Replace("\"transport_id\":\"%1\",", string.Empty, StringComparison.Ordinal));
        ArrangeCleanRepo();

        var (_, plan, _) = PlanOne();

        Assert.Equal("nothing to close", CleanReasons(plan));
    }

    [Fact]
    public void CT6ADirtyTreeIsHeldByTheReleaseCheckAndGetsNoCleanToken()
    {
        ArrangeCleanImplementor();
        File.WriteAllText(Path.Combine(Project, "new.cs"), "class X {}");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.DoesNotMatch("^cc1-", TokenOf(plan));
    }

    [Fact]
    public void CT9TheAuthorityAnswerIsNotConsultedForACleanToken()
    {
        ArrangeCleanImplementor(answered: false);

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
        Assert.Matches("^cc1-[0-9a-f]{16}$", TokenOf(plan));
    }

    [Fact]
    public void CT11NegativeOnlyAMemberTheOverrideActuallyCarriesLosesTheCleanToken()
    {
        ArrangeCleanImplementor(authority: "user");
        var bare = JsonText.Parse(Roster(["dismiss", Impl, "--plan", "--ignore-release", "--team", "proj"]).Stdout);
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);
        var named = JsonText.Parse(Roster(["dismiss", Impl, "--plan", "--ignore-release", Impl, "--team", "proj"]).Stdout);
        var token = TokenOf(named);

        var (code, _, stderr) = CloseOne(token, Impl, "--ignore-release", Impl);

        Assert.StartsWith("cc1-", TokenOf(bare), StringComparison.Ordinal);
        Assert.False(Minted(named));
        Assert.True(code == 0, stderr);
        Assert.True(Killed("%1"));
    }

    [Fact]
    public void CT13EveryMemberHeldGivesNoCleanTokenAndTheCloseReachesNothingMayClose()
    {
        ArrangeCleanImplementor();
        Activity("sess-impl.json", "working", DateTimeOffset.UtcNow);

        var (_, plan, _) = PlanOne();
        var (code, stdout, _) = CloseOne(TokenOf(plan));

        Assert.False(Minted(plan));
        Assert.Equal(3, code);
        Assert.False(JsonText.Parse(stdout).Member("closed")!.Value.AsBool());
        Assert.Null(JsonText.Parse(stdout).Member("cleanup"));
        Assert.False(Killed("%1"));
    }

    private (int Code, JsonValue Out, string Stderr) PlanDisband()
    {
        var (code, stdout, stderr) = Roster(["disband", "--team", "proj"]);
        return (code, stdout.Length > 0 ? JsonText.Parse(stdout) : JsonValue.Null, stderr);
    }

    [Theory]
    [InlineData("surrogate")]
    [InlineData("user")]
    public void CT21AReleaseCleanTeamDisbandGetsACleanTokenThatCloses(string authority)
    {
        ArrangeCleanImplementor(authority: authority);

        var (_, plan, planErr) = PlanDisband();
        var token = TokenOf(plan);
        var (code, _, stderr) = Roster(["disband", "--close", "--confirm", "--plan-token", token, "--team", "proj"]);

        Assert.True(Minted(plan), CleanReasons(plan) + planErr);
        Assert.Matches("^cc1-[0-9a-f]{16}$", token);
        Assert.True(code == 0, stderr);
        Assert.True(Killed("%1"));
    }

    /// <summary>ah2-54 D10: the plan carries the retro text naming the team; the close does not.</summary>
    [Fact]
    public void ADisbandPlanCarriesTheRetroAndTheCloseDoesNot()
    {
        ArrangeCleanImplementor();

        var (_, plan, _) = PlanDisband();
        Assert.Contains("ah lessons list --team proj", plan.Member("retro")!.Value.AsString(), StringComparison.Ordinal);
        Assert.StartsWith("Retro, optional and never blocking", plan.Member("retro")!.Value.AsString(), StringComparison.Ordinal);

        var (_, stdout, _) = Roster(["disband", "--close", "--confirm", "--plan-token", TokenOf(plan), "--team", "proj"]);
        Assert.DoesNotContain("retro", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ah lessons", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void CT21NegativeADisbandWhoseMemberHasAStreamNotDoneGetsAnOrdinaryToken()
    {
        ArrangeCleanImplementor(streamState: "open");

        var (_, plan, _) = PlanDisband();

        Assert.False(Minted(plan));
        Assert.Matches("^[0-9a-f]{16}$", TokenOf(plan));
        Assert.Contains("stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void CT15OneUncleanMemberOfSeveralGivesOneOrdinaryTokenNamingIt()
    {
        var names = new[] { "proj-a", "proj-b", "proj-c" };
        WriteCleanTeam(string.Join(",", names.Select((n, i) => CleanMember(n, $"%{i + 1}", n == "proj-b" ? "s2" : "s1"))));
        ArrangeCleanRepo();
        CleanAnchor();

        var (code, plan, stderr) = PlanMany(names);

        Assert.True(code == 0, stderr);
        Assert.False(Minted(plan));
        Assert.Matches("^[0-9a-f]{16}$", TokenOf(plan));
        Assert.Contains("proj-b: stream s2 is not done", CleanReasons(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("proj-a:", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void CT15AllCleanMembersOfSeveralGetOneCleanTokenThatClosesThem()
    {
        var names = new[] { "proj-a", "proj-b" };
        WriteCleanTeam(string.Join(",", names.Select((n, i) => CleanMember(n, $"%{i + 1}", "s1"))));
        ArrangeCleanRepo();
        CleanAnchor();

        var (_, plan, _) = PlanMany(names);
        var (code, _, stderr) = CloseMany(TokenOf(plan), names);

        Assert.True(Minted(plan), CleanReasons(plan));
        Assert.Matches("^cc1-[0-9a-f]{16}$", TokenOf(plan));
        Assert.True(code == 0, stderr);
        Assert.True(Killed("%1"));
        Assert.True(Killed("%2"));
    }

    [Theory]
    [InlineData("refs/heads/ah/wip/x")]
    [InlineData("refs/heads/ah/wip/t/m/abc123def456")]
    public void CT17CommitsOnlyOnAWipBackupRefAreNotShipped(string backupRef)
    {
        ArrangeCleanImplementor(pushedTo: backupRef);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("unshipped commits", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void CT17NegativeACommitOnANonWipRefThatSharesTheWipPrefixWordsIsShipped()
    {
        ArrangeCleanImplementor(pushedTo: "refs/heads/ah/wipe/t/m/abc123def456");

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    [Fact]
    public void B1ARepeatedPlanTokenIsRefusedAndClosesNothing()
    {
        ArrangeCleanImplementor();
        var token = TokenOf(PlanOne().Out);

        var (code, _, stderr) = Roster(["dismiss", Impl, "--close", "--confirm", "--plan-token", "cc1-0000000000000000", "--plan-token", token, "--team", "proj"]);
        var (sameCode, _, _) = Roster(["dismiss", Impl, "--close", "--confirm", "--plan-token", token, "--plan-token", token, "--team", "proj"]);

        Assert.NotEqual(0, code);
        Assert.Contains("give --plan-token once", stderr, StringComparison.Ordinal);
        Assert.NotEqual(0, sameCode);
        Assert.False(Killed("%1"));
    }

    [Fact]
    public void R2ARepeatedFlagIsRefusedByDismissAndDisbandAndClosesNothing()
    {
        ArrangeCleanImplementor();
        var token = TokenOf(PlanOne().Out);

        var repeatedClose = Roster(["dismiss", Impl, "--close", "--close", "--confirm", "--plan-token", token, "--team", "proj"]);
        var repeatedConfirm = Roster(["dismiss", Impl, "--close", "--confirm", "--confirm", "--plan-token", token, "--team", "proj"]);
        var repeatedTeam = Roster(["dismiss", Impl, "--team", "proj", "--team", "proj"]);
        var disband = Roster(["disband", "--close", "--close", "--confirm", "--plan-token", token, "--team", "proj"]);

        Assert.NotEqual(0, repeatedClose.Code);
        Assert.Contains("give --close once", repeatedClose.Stderr, StringComparison.Ordinal);
        Assert.Contains("give --confirm once", repeatedConfirm.Stderr, StringComparison.Ordinal);
        Assert.Contains("give --team once", repeatedTeam.Stderr, StringComparison.Ordinal);
        Assert.Contains("give --close once", disband.Stderr, StringComparison.Ordinal);
        Assert.False(Killed("%1"));
    }

    [Fact]
    public void R2NegativeIgnoreReleaseStillRepeatsOncePerMemberItNames()
    {
        ArrangeCleanImplementor();

        var (code, _, stderr) = Roster(["dismiss", Impl, "--plan", "--ignore-release", "a", "--ignore-release", "b", "--team", "proj"]);

        Assert.True(code == 0, stderr);
    }

    [Fact]
    public void B1NegativeASingleTokenStillCloses()
    {
        ArrangeCleanImplementor();

        var (code, _, stderr) = CloseOne(TokenOf(PlanOne().Out));

        Assert.True(code == 0, stderr);
    }

    [Fact]
    public void S2AnOpenRequestToTheMembersRoleWithNoNameCountsAsQueued()
    {
        ArrangeCleanImplementor();
        var id = "20261016-030000-dddd";
        var path = MsgPath(id, "implementor", "brief", "request");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _ = Ah.TestKit.TestMsgStore.Plant(_sandbox.AhHome, path, $"---\nid: {id}\ntype: request\nto:implementor\nfrom: orchestrator\nslug: brief\nparent: null\nreason: null\neta: null\nto_name: null\nfrom_name: null\nteam: proj\ncreated: 2026-10-16T01:00:00-04:00\n---\n\n## [0] tldr\nWork.\n");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: open request {id}", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void S2NegativeAnOpenRequestToAnotherRoleWithNoNameIsNotQueuedForTheMember()
    {
        ArrangeCleanImplementor();
        var id = "20261016-030000-eeee";
        var path = MsgPath(id, "reviewer", "brief", "request");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _ = Ah.TestKit.TestMsgStore.Plant(_sandbox.AhHome, path, $"---\nid: {id}\ntype: request\nto:reviewer\nfrom: orchestrator\nslug: brief\nparent: null\nreason: null\neta: null\nto_name: null\nfrom_name: null\nteam: proj\ncreated: 2026-10-16T01:00:00-04:00\n---\n\n## [0] tldr\nReview.\n");

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    /// <summary>
    /// A request to the member answered by a <c>--part</c> report (the exchange stays open); <paramref name="acked"/> records its sender's ack
    /// now, and <paramref name="laterPart"/> adds a second part filed after that ack.
    /// </summary>
    private string PartReportedRequest(bool acked, bool laterPart = false)
    {
        var id = "20261016-030000-ffff";
        var request = MsgPath(id, "implementor", "brief", "request");
        Directory.CreateDirectory(Path.GetDirectoryName(request)!);
        _ = Ah.TestKit.TestMsgStore.Plant(_sandbox.AhHome, request, $"---\nid: {id}\ntype: request\nto: implementor\nfrom: orchestrator\nslug: brief\nparent: null\nreason: null\neta: null\nto_name: {Impl}\nfrom_name: null\nteam: proj\ncreated: 2026-10-16T01:00:00-04:00\n---\n\n## [0] tldr\nWork.\n");
        _ = Ah.TestKit.TestMsgStore.Plant(_sandbox.AhHome, MsgPath(id, "orchestrator", "brief", "response"), $"---\nid: {id}\ntype: response\nto: orchestrator\nfrom: implementor\nslug: brief\npartial: true\nparts: {(laterPart ? 2 : 1)}\nteam: proj\ncreated: 2026-10-16T01:10:00-04:00\n---\n\n## part 1 · 2026-10-16T01:10:00-04:00\n- sha abc1234\n"
            + (laterPart ? $"\n## part 2 · {StampNow(-5)}\n- still working\n" : string.Empty));
        if (acked)
        {
            _seedGraph = graph => graph.Hierarchy.Peers.AppendOrchestratorAck(JsonValue.FromString(OrchSession), JsonValue.FromString(id), "proj");
        }

        return id;
    }

    /// <summary>E1 (c): two <c>--part</c> reports then a plain final fill (<c>parts: 2</c>, no <c>partial</c>, a <c>## final ·</c> section) close the request for dismiss.</summary>
    [Fact]
    public void ARequestWhosePartsWereFollowedByAFinalFillIsNotAnOpenRequest()
    {
        ArrangeCleanImplementor();
        var id = "20261016-030000-ffff";
        var request = MsgPath(id, "implementor", "brief", "request");
        Directory.CreateDirectory(Path.GetDirectoryName(request)!);
        _ = Ah.TestKit.TestMsgStore.Plant(_sandbox.AhHome, request, $"---\nid: {id}\ntype: request\nto: implementor\nfrom: orchestrator\nslug: brief\nparent: null\nreason: null\neta: null\nto_name: {Impl}\nfrom_name: null\nteam: proj\ncreated: 2026-10-16T01:00:00-04:00\n---\n\n## [0] tldr\nWork.\n");
        _ = Ah.TestKit.TestMsgStore.Plant(_sandbox.AhHome, MsgPath(id, "orchestrator", "brief", "response"), $"---\nid: {id}\ntype: response\nto: orchestrator\nfrom: implementor\nslug: brief\nparts: 2\nteam: proj\ncreated: 2026-10-16T01:10:00-04:00\n---\n\n## part 1 · 2026-10-16T01:10:00-04:00\n- sha abc1234\n\n## part 2 · 2026-10-16T01:20:00-04:00\n- sha def5678\n\n## final · 2026-10-16T01:30:00-04:00\n- status: done\n");

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    [Fact]
    public void B430ARequestWithAReportItsSenderAckedIsNotQueued()
    {
        ArrangeCleanImplementor();
        _ = PartReportedRequest(acked: true);

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    [Fact]
    public void B430NegativeAPartFiledAfterTheAckKeepsTheRequestOpen()
    {
        ArrangeCleanImplementor();
        var id = PartReportedRequest(acked: true, laterPart: true);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: open request {id}", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B430NegativeAnUnackedPartReportStillCountsAsAnOpenRequest()
    {
        ArrangeCleanImplementor();
        var id = PartReportedRequest(acked: false);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: open request {id}", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void CT18WithNoOriginAHeadOnTheLocalMainLineIsClean()
    {
        ArrangeCleanImplementor(withOrigin: false);

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    [Fact]
    public void CT18NegativeWithNoOriginACommitOffTheLocalMainLineIsUnshipped()
    {
        ArrangeCleanImplementor(withOrigin: false);
        var main = RealGit("rev-parse", "--abbrev-ref", "HEAD");
        RealGit("checkout", "-q", "-b", "ah/feature-x");
        File.WriteAllText(Path.Combine(Project, "b.txt"), "b");
        RealGit("add", "b.txt");
        RealGit("commit", "-q", "-m", "two");
        RealGit("checkout", "-q", main);
        var tree = Path.Combine(_sandbox.Root, "feature-tree");
        RealGit("worktree", "add", "-q", tree, "ah/feature-x");
        WriteCleanTeam(CleanMember(Impl, "%1", "s1").Replace($"\"expected_root\":\"{Project}\"", $"\"expected_root\":\"{tree}\"", StringComparison.Ordinal));

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"unshipped commits (1 not on {main})", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void CT19AMemberTreeWhoseHeadWasShippedOntoTheShippedBranchIsClean()
    {
        WriteCleanTeam(CleanMember(Impl, "%1", "s1"));
        PeerUp(Impl, "%1");
        ArrangeCleanRepo();
        RealGit("checkout", "-q", "-b", "ah/ship/x");
        File.WriteAllText(Path.Combine(Project, "b.txt"), "b");
        RealGit("add", "b.txt");
        RealGit("commit", "-q", "-m", "two");
        RealGit("push", "-q", "origin", "ah/ship/x:main");
        var head = RealGit("rev-parse", "HEAD");
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine(head)));
        CleanAnchor();

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    /// <summary>
    /// lane-run3 §4 (ah2-1247): one live implementor of stream s1 of team proj, whose row records branch <c>lane-s1</c>, base
    /// <paramref name="baseName"/> (default <c>base-x</c>) and base sha the first commit. <paramref name="work"/> adds one commit on lane-s1;
    /// <paramref name="landed"/> <c>--no-ff</c>-merges lane-s1 into base-x; <paramref name="unmerged"/> adds a lane commit after the merge.
    /// Nothing is pushed. <paramref name="detach"/> checks the tree out at base-x's tip. The release answer names the tree's HEAD.
    /// <paramref name="verdict"/> is the row's recorded stream-done verdict, if any.
    /// </summary>
    private void ArrangeLandedStream(
        string streamState = "open", bool work = true, bool landed = true, bool unmerged = false, bool detach = false, string? baseName = null, string? verdict = null)
    {
        var baseSha = ArrangeCleanRepo(pushedTo: null);
        RealGit("checkout", "-q", "-B", "lane-s1");
        if (work)
        {
            File.WriteAllText(Path.Combine(Project, "c.txt"), "c");
            RealGit("add", "c.txt");
            RealGit("commit", "-q", "-m", "lane work");
        }

        RealGit("branch", "-f", "base-x", baseSha);
        if (landed && work)
        {
            var merge = RealGit("commit-tree", "lane-s1^{tree}", "-p", "base-x", "-p", "lane-s1", "-m", "merge lane-s1");
            RealGit("update-ref", "refs/heads/base-x", merge);
        }

        if (unmerged)
        {
            File.WriteAllText(Path.Combine(Project, "d.txt"), "d");
            RealGit("add", "d.txt");
            RealGit("commit", "-q", "-m", "late lane work");
        }

        if (detach)
        {
            RealGit("checkout", "-q", "--detach", "base-x");
        }

        var row = $"{{\"state\":\"{streamState}\",\"branch\":\"lane-s1\",\"base\":\"{baseName ?? "base-x"}\",\"base_sha\":\"{baseSha}\"{(verdict is null ? string.Empty : $",\"verdict\":\"{verdict}\"")}}}";
        WriteTeam(
            "proj",
            LiveTeamJson("tmux", CleanMember(Impl, "%1", "s1")).Replace("\"session_id\":null", $"\"session_id\":\"{OrchSession}\"", StringComparison.Ordinal).TrimEnd('}')
            + ",\"streams\":{\"s1\":" + row + "}}");
        PeerUp(Impl, "%1");
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine(RealGit("rev-parse", "HEAD"))));
        CleanAnchor();
    }

    /// <summary>The lane child team proj-s1 of stream s1, with one member row when <paramref name="withMember"/>.</summary>
    private void LaneChildOfS1(bool withMember) =>
        WriteTeam("proj-s1", LiveTeamJson("tmux", withMember ? Member("implementor", "proj-s1-impl", "%9") : string.Empty).TrimEnd('}') + ",\"parent\":{\"team\":\"proj\",\"stream\":\"s1\"}}");

    [Fact]
    public void B1247AnOpenStreamWhoseBranchLandedInItsBaseIsCleanAndABareDismissClosesIt()
    {
        ArrangeLandedStream();
        LaneChildOfS1(withMember: false);

        var (_, plan, _) = PlanOne();
        Assert.True(Minted(plan), CleanReasons(plan));

        var (code, stdout, stderr) = Roster(["dismiss", Impl, "--team", "proj"]);
        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
    }

    [Fact]
    public void B1247NegativeAnOpenStreamWithNoWorkIsStillNotDone()
    {
        ArrangeLandedStream(work: false);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1247NegativeAnUnmergedLaneCommitIsNotDoneAndTheRefusalNamesStreamDoneMergedInto()
    {
        ArrangeLandedStream(unmerged: true);

        var run = Roster(["dismiss", Impl, "--team", "proj"]);

        _ = AssertRefusedNotCleanWithToken(run, Impl, "proj", "%1");
        var message = JsonText.Parse(run.Stdout).Member("message")!.Value.AsString();
        Assert.Contains("stream s1 is not done", message, StringComparison.Ordinal);
        Assert.Contains("or, once its branch is merged into base-x, run stream-done s1 --merged-into base-x first", message, StringComparison.Ordinal);
    }

    [Fact]
    public void B1247NegativeASquashMergedBranchIsNotLanded()
    {
        ArrangeLandedStream(landed: false);
        var squash = RealGit("commit-tree", "lane-s1^{tree}", "-p", "base-x", "-m", "squash lane-s1");
        RealGit("update-ref", "refs/heads/base-x", squash);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1247NegativeADirtyTreeOfALandedStreamIsDirty()
    {
        ArrangeLandedStream();
        File.WriteAllText(Path.Combine(Project, "a.txt"), "changed");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: release dirty", CleanReasons(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1247NegativeATreeNotAtTheLaneBranchIsNotDone()
    {
        ArrangeLandedStream(detach: true);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1247NegativeALaneChildTeamWithMemberRowsIsNotDone()
    {
        ArrangeLandedStream();
        LaneChildOfS1(withMember: true);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1247NegativeAQueuedRequestStillHoldsALandedMember()
    {
        ArrangeLandedStream();
        var id = "20261016-030000-eeee";
        var path = MsgPath(id, "implementor", "brief", "request");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _ = Ah.TestKit.TestMsgStore.Plant(_sandbox.AhHome, path, $"---\nid: {id}\ntype: request\nto: implementor\nfrom: orchestrator\nslug: brief\nparent: null\nreason: null\neta: null\nto_name: {Impl}\nfrom_name: null\nteam: proj\ncreated: 2026-10-16T01:00:00-04:00\n---\n\n## [0] tldr\nWork.\n");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: release open-request (request {id}", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1247ADoneStreamThatLandedWithNoOriginCopyIsClean()
    {
        ArrangeLandedStream(streamState: "done");

        var (_, plan, _) = PlanOne();

        Assert.True(Minted(plan), CleanReasons(plan));
    }

    /// <summary>b673: the base lacks the work, the verdict's branch holds it; the verdict counts only while the stream is done.</summary>
    [Fact]
    public void B1247ADoneStreamMergedIntoABranchOtherThanItsBaseIsCleanAndAnOpenOneIsNot()
    {
        ArrangeLandedStream(streamState: "done", baseName: "old-base", verdict: "merged-into:base-x");
        RealGit("branch", "old-base", "lane-s1~1");

        var (_, plan, _) = PlanOne();
        Assert.True(Minted(plan), CleanReasons(plan));

        WriteTeam("proj", _sandbox.TeamText(TeamPath("proj")).Replace("{\"state\":\"done\",\"branch\":\"lane-s1\"", "{\"state\":\"open\",\"branch\":\"lane-s1\"", StringComparison.Ordinal));
        (_, plan, _) = PlanOne();
        Assert.False(Minted(plan));
        Assert.Contains("stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1247NegativeADoneStreamNotLandedAndNotOnOriginIsStillUnshipped()
    {
        ArrangeLandedStream(streamState: "done", landed: false);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: unshipped commits (2 not on origin)", CleanReasons(plan), StringComparison.Ordinal);
    }

    /// <summary>AM4.1: the member's tree is a standalone clone whose own base-x holds the merge; the team's repository is the project.</summary>
    [Fact]
    public void B1247NegativeAStandaloneCloneWhoseOwnBaseHoldsTheWorkIsNotLanded()
    {
        ArrangeLandedStream();
        var clone = Path.Combine(_sandbox.Root, "clone");
        RealGit("clone", "-q", Project, clone);
        RealGit("-C", clone, "branch", "base-x", "origin/base-x");

        // the project's first branch (the release the gate falls back to) as a local branch of the clone too, as a full clone would hold it
        var first = RealGit("for-each-ref", "--format=%(refname:short)", "refs/heads/").Split('\n').First(b => b.Trim() is not ("lane-s1" or "base-x")).Trim();
        RealGit("-C", clone, "branch", first, "origin/" + first);
        var team = _sandbox.TeamText(TeamPath("proj"));
        var own = $"\"expected_root\":\"{Project}\"";
        var at = team.IndexOf(own, StringComparison.Ordinal);
        WriteTeam("proj", team[..at] + $"\"expected_root\":{JsonText.Stringify(JsonValue.FromString(clone), 0)}" + team[(at + own.Length)..]);

        var run = Roster(["dismiss", Impl, "--team", "proj"]);

        _ = AssertRefusedNotCleanWithToken(run, Impl, "proj", "%1");
        var message = JsonText.Parse(run.Stdout).Member("message")!.Value.AsString();
        Assert.True(message.Contains("stream s1 is not done", StringComparison.Ordinal), message);
    }

    [Fact]
    public void B1247NegativeABaseThatIsNoLocalBranchLeavesTheRuleOut()
    {
        ArrangeLandedStream(baseName: "origin/base-x");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains("stream s1 is not done", CleanReasons(plan), StringComparison.Ordinal);
    }

    /// <summary>
    /// ah2-1342: no origin; <c>main</c> holds 4 commits branch <c>B</c> lacks; the main checkout is on B; the implementor of done stream s1
    /// (row base <paramref name="baseName"/>, no base text when null) works in a tree at main's tip, plus <paramref name="laneCommits"/>
    /// commits of its own on branch <c>lane</c>.
    /// </summary>
    private void ArrangeStreamOffMainCheckout(string? baseName, int laneCommits = 0)
    {
        ArrangeCleanRepo(pushedTo: null, withOrigin: false);
        RealGit("branch", "-M", "main");
        RealGit("branch", "B");
        for (var i = 0; i < 4; i++)
        {
            File.WriteAllText(Path.Combine(Project, $"m{i}.txt"), "m");
            RealGit("add", $"m{i}.txt");
            RealGit("commit", "-q", "-m", $"main {i}");
        }

        RealGit("checkout", "-q", "B");
        var tree = Path.Combine(_sandbox.Root, "lane-tree");
        RealGit("worktree", "add", "-q", "-b", "lane", tree, "main");
        for (var i = 0; i < laneCommits; i++)
        {
            File.WriteAllText(Path.Combine(tree, $"l{i}.txt"), "l");
            RealGit("-C", tree, "add", $"l{i}.txt");
            RealGit("-C", tree, "commit", "-q", "-m", $"lane {i}");
        }

        var row = baseName is null ? "{\"state\":\"done\"}" : $"{{\"state\":\"done\",\"base\":\"{baseName}\"}}";
        WriteTeam(
            "proj",
            LiveTeamJson("tmux", CleanMember(Impl, "%1", "s1").Replace($"\"expected_root\":\"{Project}\"", $"\"expected_root\":\"{tree}\"", StringComparison.Ordinal))
                .Replace("\"session_id\":null", $"\"session_id\":\"{OrchSession}\"", StringComparison.Ordinal).TrimEnd('}')
            + ",\"streams\":{\"s1\":" + row + "}}");
        PeerUp(Impl, "%1");
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine(RealGit("-C", tree, "rev-parse", "HEAD"))));
        CleanAnchor();
    }

    [Fact]
    public void B1342AStreamMemberAtItsBaseTipIsCleanWhenTheMainCheckoutIsOnAnotherBranch()
    {
        ArrangeStreamOffMainCheckout("main");

        var (_, plan, _) = PlanOne();
        Assert.True(Minted(plan), CleanReasons(plan));

        var (code, stdout, stderr) = Roster(["dismiss", Impl, "--team", "proj"]);
        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
    }

    [Fact]
    public void B1342NegativeAStreamMemberWithCommitsNotOnItsBaseIsStillUnshipped()
    {
        ArrangeStreamOffMainCheckout("main", laneCommits: 1);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: unshipped commits (1 not on main)", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1342NegativeAStreamRowWithNoBaseKeepsTheMainLine()
    {
        ArrangeStreamOffMainCheckout(null);

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: unshipped commits (4 not on B)", CleanReasons(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void B1342NegativeABaseThatNoLongerExistsLocallyKeepsTheMainLine()
    {
        ArrangeStreamOffMainCheckout("gone");

        var (_, plan, _) = PlanOne();

        Assert.False(Minted(plan));
        Assert.Contains($"{Impl}: unshipped commits (4 not on B)", CleanReasons(plan), StringComparison.Ordinal);
    }
}
