using Ah.Core.Json;
using Ah.Platform;

namespace Ah.Roster.Tests;

/// <summary>ah2-1177 Amendment 3: the builder binds a sub-orchestrator to its lane row, and only on known facts allows push.</summary>
public sealed class LaneBindingTests
{
    private static readonly JsonValue Team = JsonText.Parse(
        """{"streams":{"lane-x":{"sub_orchestrator":"so","branch":"lane-x","base":"dev"}},"members":[{"name":"so","role":"sub-orchestrator"},{"name":"i1","role":"implementor"}]}""");

    private static LaneGitBinding? Lane(string member, string role, LaneFacts? facts, JsonValue? team = null) =>
        RosterModule.BuildMemberPermissionsRequest(
            PlatformModule.CreateIo(null).Files, "/nonexistent-home", "/nonexistent-tree/T", "/nonexistent-tree", "/plugin", "/opt/ah/bin/ah",
            member, role, "/nonexistent-tree/T", "/nonexistent-tmp/M", team ?? Team, facts).Lane;

    [Fact]
    public void ARecordedWorkTreeThatIsNotTheLaunchTreeBindsNothing()
    {
        static JsonValue WithTree(string tree) => JsonText.Parse(
            "{\"streams\":{\"lane-x\":{\"sub_orchestrator\":\"so\",\"branch\":\"lane-x\",\"base\":\"dev\",\"worktree\":\"" + tree + "\"}}}");

        var known = new LaneFacts("main", ReleaseInvalid: false, LocalOnly: false);
        Assert.Null(Lane("so", "sub-orchestrator", known, WithTree("/nonexistent-tree/other")));

        // nearest non-matches: the launch tree itself, and the same tree spelled with a trailing slash
        Assert.NotNull(Lane("so", "sub-orchestrator", known, WithTree("/nonexistent-tree/T")));
        Assert.NotNull(Lane("so", "sub-orchestrator", known, WithTree("/nonexistent-tree/T/")));
    }

    [Fact]
    public void TheBuilderBindsOnlyTheLanesSubOrchestratorAndAllowsPushOnlyOnKnownFacts()
    {
        var known = new LaneFacts("main", ReleaseInvalid: false, LocalOnly: false);
        Assert.Equal(new LaneGitBinding("/nonexistent-tree/T", "/nonexistent-tmp/M", "lane-x", "dev", PushAllowed: true, LocalOnly: false), Lane("so", "sub-orchestrator", known));

        // nearest non-matches: another role in the same team; the same member with no facts, or with each fact that must refuse push
        Assert.Null(Lane("i1", "implementor", known));
        Assert.Null(Lane("i1", "sub-orchestrator", known));
        Assert.False(Lane("so", "sub-orchestrator", null)!.PushAllowed);
        Assert.False(Lane("so", "sub-orchestrator", known with { LocalOnly = null })!.PushAllowed);
        Assert.False(Lane("so", "sub-orchestrator", known with { ReleaseInvalid = true })!.PushAllowed);
        Assert.False(Lane("so", "sub-orchestrator", known with { ReleaseBranch = "lane-x" })!.PushAllowed);
        Assert.True(Lane("so", "sub-orchestrator", known with { LocalOnly = true })!.LocalOnly);
        Assert.True(Lane("so", "sub-orchestrator", known with { ReleaseBranch = null })!.PushAllowed);
    }
}
