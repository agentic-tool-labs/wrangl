using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>Issue 98 (WSL + Herdr): what <c>create --spawn</c> says about a pane-less launch and a non-git folder, and the effort it reports.</summary>
public sealed partial class RosterTeamVerbTests
{
    private const string NoAppLine = "herdr core: herdr-app did not answer, so members start with no pane (hc ls shows them; ah roster move <member> --new-tab gives one a pane)";

    private const string NotGitLine = "this folder is not a git repository: members get no work tree or temp folder (set TMPDIR to give them one)";

    private static List<string> Warnings(string stdout) =>
        JsonText.Parse(stdout).Member("warnings") is { IsArray: true } w ? w.AsArray().Select(x => x.AsString()).ToList() : [];

    private (int Code, string Stdout, string Stderr) SpawnTwo(bool core, string members = """[{"role":"implementor","model":"opus"},{"role":"reviewer","model":"opus"}]""")
    {
        WriteGlobalRosterMembers(members);
        _sandbox.Executable("bin/hc");
        _extraEnv["PATH"] = _sandbox.Bin;
        if (core)
        {
            _extraEnv["HC_TERMINAL_ID"] = "t1";
        }

        // no herdr-app: under core the members run as hidden terminals; off core, no tmux either, so the transport is terminal
        _runner.Exit = argv => argv.Contains("herdr-app") || argv.Contains("tmux") ? 1 : 0;
        _runner.Output = argv =>
            argv.Contains("ls") ? "{\"hidden_finished\":0,\"terminals\":[]}"
            : argv.Contains("run") ? "{\"address\":\"t7\",\"state\":\"live\"}"
            : argv.Contains("get") ? """{"error":{"code":"agent_not_found"}}"""
            : "{}";
        return Roster("create", "--spawn", "--transport", core ? "herdr" : "terminal", "--roster-level", "global", "--orchestrator-pid", Self);
    }

    [Fact]
    public void AHiddenSpawnUnderCoreWarnsOnceAndChangesNoStatus()
    {
        var (code, stdout, stderr) = SpawnTwo(core: true);

        Assert.True(code == 0, stdout + stderr);
        Assert.Single(Warnings(stdout), w => w == NoAppLine);
        Assert.Contains("ah roster: warning — " + NoAppLine, stderr, StringComparison.Ordinal);
        var doc = JsonText.Parse(stdout);
        Assert.False(doc.Member("partial")!.Value.AsBool());
        Assert.All(doc.Member("members")!.Value.AsArray().Where(m => m.Member("route")?.AsString() == "peer"),
            m => Assert.NotEqual("failed", m.Member("launch_status")?.AsString()));
    }

    [Fact]
    public void ASpawnOffHerdrCoreGivesNoNoAppWarning()
    {
        var (code, stdout, stderr) = SpawnTwo(core: false);

        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain(NoAppLine, stdout + stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void MembersCarryTheEffortTheirRowSets()
    {
        var (code, stdout, stderr) = SpawnTwo(core: false, """[{"role":"implementor","model":"opus","effort":"high"},{"role":"reviewer","model":"opus"}]""");

        Assert.True(code == 0, stdout + stderr);
        var members = JsonText.Parse(stdout).Member("members")!.Value.AsArray();
        Assert.Equal("high", members.Single(m => m.Member("role")?.AsString() == "implementor").Member("effort")?.AsString());
        Assert.Null(members.Single(m => m.Member("role")?.AsString() == "reviewer").Member("effort"));
    }

    [Fact]
    public void ANonGitFolderIsSaidOnceNotOncePerMember()
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"},{"role":"reviewer","model":"opus"}]""");
        _runner.Exit = argv => argv.Contains("--git-dir") ? 128 : argv.Contains("tmux") ? 1 : 0;

        var (code, stdout, stderr) = Roster("create", "--spawn", "--transport", "terminal", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 0, stdout + stderr);
        var warnings = Warnings(stdout);
        Assert.Single(warnings, w => w == NotGitLine);
        Assert.DoesNotContain(warnings, w => w.Contains("no member tmp and TMPDIR is not set", StringComparison.Ordinal));
        Assert.Single(stderr.Split('\n'), l => l == "ah roster: warning — " + NotGitLine);
    }

    [Fact]
    public void ASpawnAdHocUnderCoreWithNoAppCarriesTheNoAppLine()
    {
        var (code, stdout, stderr) = CoreSpawnInto(LiveTeamJson("herdr", string.Empty));

        Assert.True(code == 0, stdout + stderr);
        Assert.Single(Warnings(stdout), w => w == NoAppLine);
        Assert.Contains("ah roster: warning — " + NoAppLine, stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNoAppLineAndTheMemberTmpLinesSurviveTogether()
    {
        _extraEnv["TMPDIR"] = "/tmp";
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"},{"role":"reviewer","model":"opus"}]""");
        _sandbox.Executable("bin/hc");
        _extraEnv["PATH"] = _sandbox.Bin;
        _extraEnv["HC_TERMINAL_ID"] = "t1";
        _runner.Exit = argv => argv.Contains("--git-dir") ? 128 : argv.Contains("herdr-app") || argv.Contains("tmux") ? 1 : 0;
        _runner.Output = argv =>
            argv.Contains("ls") ? "{\"hidden_finished\":0,\"terminals\":[]}"
            : argv.Contains("run") ? "{\"address\":\"t7\",\"state\":\"live\"}"
            : argv.Contains("get") ? """{"error":{"code":"agent_not_found"}}"""
            : "{}";

        var (code, stdout, stderr) = Roster("create", "--spawn", "--transport", "herdr", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 0, stdout + stderr);
        var warnings = Warnings(stdout);
        Assert.Contains(NoAppLine, warnings);
        Assert.Equal(2, warnings.Count(w => w.Contains("no member tmp", StringComparison.Ordinal)));
    }

    [Fact]
    public void CreateYesInANonGitFolderSaysTheLineOnce()
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"},{"role":"reviewer","model":"opus"}]""");
        _runner.Exit = argv => argv.Contains("--git-dir") ? 128 : argv.Contains("tmux") ? 1 : 0;

        var (code, stdout, stderr) = Roster("create", "--yes", "--transport", "terminal", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 0, stdout + stderr);
        var doc = JsonText.Parse(stdout);
        foreach (var part in new[] { "spawn", "commit" })
        {
            var said = doc.Member(part)?.Member("warnings") is { IsArray: true } w ? w.AsArray().Select(x => x.AsString()).ToList() : [];
            Assert.True(said.Count(l => l == NotGitLine) == 1, $"{part}: {stdout}");
            Assert.DoesNotContain(said, l => l.Contains("no member tmp and TMPDIR is not set", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ANonGitFolderWithTmpdirSetKeepsTheOldPerMemberLines()
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"},{"role":"reviewer","model":"opus"}]""");
        _runner.Exit = argv => argv.Contains("--git-dir") ? 128 : argv.Contains("tmux") ? 1 : 0;
        _extraEnv["TMPDIR"] = "/tmp";

        var (code, stdout, stderr) = Roster("create", "--spawn", "--transport", "terminal", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain(NotGitLine, stdout + stderr, StringComparison.Ordinal);
        Assert.Equal(2, Warnings(stdout).Count(w => w.Contains("no member tmp and TMPDIR is not set", StringComparison.Ordinal)));
    }
}
