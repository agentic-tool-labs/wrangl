using Ah.Core.Json;
using Ah.Platform;
using Ah.Roster;

namespace Ah.Cli.Tests;

/// <summary>ah2-1227 F4, ah2-1237: a sub-orchestrator spawned through the real spawn path launches with its lane's commit rules.</summary>
public sealed partial class RosterTeamVerbTests
{
    private (int Code, string Stdout, string Stderr, string Tree) SpawnIntoStreamS1(string role)
    {
        var tree = MakeWorkTree("s1");
        WriteTeam("proj", TeamWithStream(tree).Replace("\"transport\":\"terminal\"", "\"transport\":\"tmux\"", StringComparison.Ordinal)
            .Replace("\"base\":\"main\"", "\"base\":\"run2\"", StringComparison.Ordinal));
        _extraEnv["TMUX"] = "/tmp/tmux-1/default,1,0";
        _extraEnv["TMUX_PANE"] = "%0";
        _runner.Output = argv => argv.Contains("new-window") ? "%7\n" : string.Empty;
        ConsentToMemberRules(Hierarchy);
        var model = role == "sub-orchestrator" ? "inherit" : "sonnet";
        var (code, stdout, stderr) = Roster("spawn-ad-hoc", role, "--model", model, "--team", "proj", "--orchestrator-pid", Self, "--stream", "s1");
        return (code, stdout, stderr, tree);
    }

    private string OnlyLaunchFile() => Assert.Single(Directory.GetFiles(Path.Combine(Hierarchy, "launch"), "*.settings.json"));

    [Fact]
    public void ASpawnedSubOrchestratorLaunchesWithItsLaneCommitRules()
    {
        var (code, stdout, stderr, tree) = SpawnIntoStreamS1("sub-orchestrator");

        Assert.True(code == 0, stdout + stderr);
        Assert.EndsWith("proj-so-s1.settings.json", OnlyLaunchFile(), StringComparison.Ordinal);
        Assert.Contains($"Bash(git -C {tree} add -A)", File.ReadAllText(OnlyLaunchFile()), StringComparison.Ordinal);
        var meta = JsonText.Parse(File.ReadAllText(Path.Combine(Hierarchy, "launch", "proj-so-s1.meta.json")));
        Assert.True(meta.Member("lane_rules")!.Value.Member("commit")!.Value.AsBool(), meta.ToString());
        var (showCode, shown, showErr) = Roster("permissions", "show", "proj-so-s1", "--team", "proj");
        Assert.True(showCode == 0, shown + showErr);
        Assert.Matches(@"\nlane rules: commit yes, push (yes|no), rebase (yes|no)( \([a-z-]+\))?\n$", shown);
        Assert.DoesNotContain("(none)", shown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("none", "\nlane rules: commit yes, push yes, rebase yes\n")]
    [InlineData("no-remote", "\nlane rules: commit yes, push no, rebase yes (no-remote)\n")]
    public void ShowNamesTheLaneRulesCauseOnlyWhenThereIsOne(string cause, string line)
    {
        var (code, stdout, stderr, _) = SpawnIntoStreamS1("sub-orchestrator");
        Assert.True(code == 0, stdout + stderr);
        var push = cause == "none" ? "true" : "false";
        File.WriteAllText(Path.Combine(Hierarchy, "launch", "proj-so-s1.meta.json"),
            $"{{\"surface_version\":1,\"lane_rules\":{{\"commit\":true,\"push\":{push},\"rebase\":true,\"cause\":\"{cause}\"}}}}\n");

        var (showCode, shown, showErr) = Roster("permissions", "show", "proj-so-s1", "--team", "proj");

        Assert.True(showCode == 0, shown + showErr);
        Assert.EndsWith(line, shown, StringComparison.Ordinal);
    }

    [Fact]
    public void ShowSaysALaneLeadLaunchedBeforeTheRecordHasUnknownLaneRules()
    {
        var (code, stdout, stderr, _) = SpawnIntoStreamS1("sub-orchestrator");
        Assert.True(code == 0, stdout + stderr);
        File.WriteAllText(Path.Combine(Hierarchy, "launch", "proj-so-s1.meta.json"), "{\"surface_version\":1}\n");

        var (showCode, shown, showErr) = Roster("permissions", "show", "proj-so-s1", "--team", "proj");

        Assert.True(showCode == 0, shown + showErr);
        Assert.EndsWith("\nlane rules: unknown (launched before 2.0.102)\n", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void AnImplementorSpawnedIntoTheSameLaneLaunchesWithNoLaneRules()
    {
        var (code, stdout, stderr, tree) = SpawnIntoStreamS1("implementor");

        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain($"git -C {tree}", File.ReadAllText(OnlyLaunchFile()), StringComparison.Ordinal);
        var name = Path.GetFileName(OnlyLaunchFile())[..^".settings.json".Length];
        var (showCode, shown, showErr) = Roster("permissions", "show", name, "--team", "proj");
        Assert.True(showCode == 0, shown + showErr);
        Assert.DoesNotContain("lane rules:", shown, StringComparison.Ordinal);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void APlannedLaneBindsOnlyAStreamRowWithNoOtherLead()
    {
        static LaneGitBinding? Lane(string so, (string, string)? planned) => RosterModule.BuildMemberPermissionsRequest(
            PlatformModule.CreateIo(null).Files, "/nonexistent-home", "/nonexistent-tree/T", "/nonexistent-tree", "/plugin", "/opt/ah/bin/ah",
            "proj-so-s1", "sub-orchestrator", "/nonexistent-tree/T", "/nonexistent-tmp/M",
            JsonText.Parse("{\"streams\":{\"s1\":{" + so + "\"branch\":\"feat/s1\",\"base\":\"run2\"}}}"), null, planned).Lane;

        Assert.NotNull(Lane(string.Empty, ("s1", "proj-so-s1")));
        Assert.NotNull(Lane("\"sub_orchestrator\":null,", ("s1", "proj-so-s1")));

        // nearest non-matches: another lead on the row, a plan for another stream or another member, no plan
        Assert.Null(Lane("\"sub_orchestrator\":\"proj-so-other\",", ("s1", "proj-so-s1")));
        Assert.Null(Lane(string.Empty, ("s2", "proj-so-s1")));
        Assert.Null(Lane(string.Empty, ("s1", "proj-so-x")));
        Assert.Null(Lane(string.Empty, null));
    }
}
