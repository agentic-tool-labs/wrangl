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
        Assert.Empty(LabelCalls());
        var doc = JsonText.Parse(stdout);
        Assert.False(doc.Member("partial")!.Value.AsBool());
        Assert.All(doc.Member("members")!.Value.AsArray().Where(m => m.Member("route")?.AsString() == "peer"),
            m => Assert.NotEqual("failed", m.Member("launch_status")?.AsString()));
    }

    private const string LabelledLine = "herdr core: herdr-app did not answer here, so members were labelled into this tab; the Herdr window shows them when it lists this machine (no tab names, focus or moves from this machine)";

    /// <summary>
    /// herdr-machines L-S2: <see cref="SpawnTwo"/> with the caller <c>t1</c> carrying <paramref name="callerLabels"/>; each hidden member gets its
    /// own address (<c>t7</c>, <c>t8</c>), and <c>hc label</c> on <paramref name="failLabelOn"/> exits 1.
    /// </summary>
    private (int Code, string Stdout, string Stderr) SpawnTwoFrom(string callerLabels, string? failLabelOn = null)
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"},{"role":"reviewer","model":"opus"}]""");
        _sandbox.Executable("bin/hc");
        _extraEnv["PATH"] = _sandbox.Bin;
        _extraEnv["HC_TERMINAL_ID"] = "t1";
        var next = 6;
        _runner.Exit = argv => argv.Contains("herdr-app") || argv.Contains("tmux") || (failLabelOn is not null && argv.Contains("label") && argv.Contains(failLabelOn)) ? 1 : 0;
        _runner.Output = argv =>
            argv.Contains("ls") ? "{\"hidden_finished\":0,\"terminals\":[]}"
            : argv.Contains("run") ? $"{{\"address\":\"t{Interlocked.Increment(ref next)}\",\"state\":\"live\"}}"
            : argv.Contains("get") && argv.Contains("t1") ? $"{{\"address\":\"t1\",\"state\":\"live\",\"labels\":{callerLabels}}}"
            : argv.Contains("get") ? """{"error":{"code":"agent_not_found"}}"""
            : "{}";
        return Roster("create", "--spawn", "--transport", "herdr", "--roster-level", "global", "--orchestrator-pid", Self);
    }

    private List<string[]> LabelCalls() => _runner.Calls.Where(argv => argv.Length > 1 && argv[0] == "hc" && argv[1] == "label").ToList();

    [Fact]
    public void AHiddenSpawnFromACallerWithASpaceAndTabLabelsEachMemberIntoThatTab()
    {
        var (code, stdout, stderr) = SpawnTwoFrom("""{"herdr.space":"sp1","herdr.tab":"tb1"}""");

        Assert.True(code == 0, stdout + stderr);
        var calls = LabelCalls();
        Assert.Equal(2, calls.Count);
        Assert.Equal(["t7", "t8"], calls.Select(c => c[2]).Order(StringComparer.Ordinal));
        Assert.All(calls, c => Assert.Equal(["herdr.space=sp1", "herdr.tab=tb1"], c[3..]));
        Assert.Single(Warnings(stdout), w => w == LabelledLine);
        Assert.DoesNotContain(NoAppLine, stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailingLabelLeavesTheMemberLaunchedAndNamesOnlyTheLabelledOnes()
    {
        var (code, stdout, stderr) = SpawnTwoFrom("""{"herdr.space":"sp1","herdr.tab":"tb1"}""", failLabelOn: "t8");

        Assert.True(code == 0, stdout + stderr);
        var doc = JsonText.Parse(stdout);
        var peers = doc.Member("members")!.Value.AsArray().Where(m => m.Member("route")?.AsString() == "peer").ToList();
        Assert.All(peers, m => Assert.NotEqual("failed", m.Member("launch_status")?.AsString()));
        var labelledName = peers.Single(m => m.Member("transport_id")?.AsString() == "t7").Member("name")!.Value.AsString();
        Assert.Single(Warnings(stdout), w => w == NoAppLine + "; labelled: " + labelledName);
    }

    [Fact]
    public void ACallerWithASpaceButNoTabGetsNoLabelsAndTodaysLine()
    {
        var (code, stdout, stderr) = SpawnTwoFrom("""{"herdr.space":"sp1"}""");

        Assert.True(code == 0, stdout + stderr);
        Assert.Empty(LabelCalls());
        Assert.Single(Warnings(stdout), w => w == NoAppLine);
    }

    [Fact]
    public void ACallerTabFromAnotherFrameGetsNoLabelsAndTodaysLine()
    {
        var (code, stdout, stderr) = SpawnTwoFrom("""{"herdr.space":"sp1","herdr.tab":"wsl/tb1"}""");

        Assert.True(code == 0, stdout + stderr);
        Assert.Empty(LabelCalls());
        Assert.Single(Warnings(stdout), w => w == NoAppLine);
    }

    [Fact]
    public void ACallerSpaceFromAnotherFrameWithABareTabGetsNoLabelsAndTodaysLine()
    {
        var (code, stdout, stderr) = SpawnTwoFrom("""{"herdr.space":"wsl/sp1","herdr.tab":"tb1"}""");

        Assert.True(code == 0, stdout + stderr);
        Assert.Empty(LabelCalls());
        Assert.Single(Warnings(stdout), w => w == NoAppLine);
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
        Assert.DoesNotContain(warnings, w => w.Contains("no member tmp, so it keeps the TMPDIR it inherits", StringComparison.Ordinal));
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
            Assert.DoesNotContain(said, l => l.Contains("no member tmp, so it keeps the TMPDIR it inherits", StringComparison.Ordinal));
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
        Assert.Equal(2, Warnings(stdout).Count(w => w.Contains("no member tmp, so it keeps the TMPDIR it inherits", StringComparison.Ordinal)));
    }
}
