using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>herdr desktop: a herdr team created from a core terminal stores <c>herdr_flavour: "core"</c>; any other team stores nothing.</summary>
public sealed partial class RosterTeamVerbTests
{
    private JsonValue? CommittedFlavour(string transport)
    {
        var (code, stdout, stderr) = Roster(
            "create", "--commit", "--verified",
            "[{\"role\":\"implementor\",\"name\":\"proj-implementor\",\"route\":\"peer\",\"expected_root\":\"" + Project + "\"}]",
            "--transport", transport, "--roster-level", "repo", "--orchestrator-pid", Self);
        Assert.True(code == 0, stdout + stderr);
        return JsonText.Parse(_sandbox.TeamText(TeamPath("proj"))).Member("herdr_flavour");
    }

    [Fact]
    public void AHerdrTeamCreatedUnderCoreStoresTheFlavour()
    {
        _extraEnv["HC_TERMINAL_ID"] = "t7";

        Assert.Equal("core", CommittedFlavour("herdr")?.AsString());
    }

    [Fact]
    public void AHerdrTeamCreatedUnderTheTuiStoresNoFlavour()
    {
        _extraEnv["HERDR_ENV"] = "1";
        _extraEnv["HC_TERMINAL_ID"] = "t7";

        Assert.Null(CommittedFlavour("herdr"));
    }

    /// <summary>ah2-1300: <c>create --yes</c> under the TUI records the herdr socket the member was launched on, like a spawn does.</summary>
    [Theory]
    [InlineData("/tmp/x/herdr.sock", "/tmp/x/herdr.sock")]
    [InlineData(null, null)]
    public void CreateYesUnderTheTuiRecordsTheHerdrSocket(string? socket, string? expected)
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"}]""");
        var herdr = new HerdrFake();
        PutHerdrOnPath();
        _extraEnv["HERDR_ENV"] = "1";
        _extraEnv["HERDR_PANE_ID"] = "pOrch";
        _extraEnv["HERDR_TAB_ID"] = "tCaller";
        if (socket is not null)
        {
            _extraEnv["HERDR_SOCKET_PATH"] = socket;
        }

        herdr.Panes.Add(("pOrch", "tCaller"));
        _runner.Output = herdr.Answer;
        _runner.Exit = herdr.Exit;

        var (code, stdout, stderr) = Roster("create", "--yes", "--transport", "herdr", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 0, stdout + stderr);
        var row = JsonText.Parse(_sandbox.TeamText(TeamPath("proj"))).Member("members")!.Value.AsArray()
            .Single(m => m.Member("role")?.AsString() == "implementor");
        Assert.Equal(expected, row.Member(Ah.Core.Mux.HerdrEnvironment.SocketField)?.AsString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateSpawnUnderCoreOutputsTheNonceItLaunchedWith(bool core)
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"}]""");
        _sandbox.Executable("bin/hc");
        _extraEnv["PATH"] = _sandbox.Bin;
        if (core)
        {
            _extraEnv["HC_TERMINAL_ID"] = "t1";
        }

        // no herdr-app: the members run as hidden terminals
        _runner.Exit = argv => argv.Contains("herdr-app") ? 1 : 0;
        _runner.Output = argv =>
            argv.Contains("ls") ? "{\"hidden_finished\":0,\"terminals\":[]}"
            : argv.Contains("run") ? "{\"address\":\"t7\",\"state\":\"live\"}"
            : argv.Contains("get") ? """{"error":{"code":"agent_not_found"}}"""
            : "{}";

        var (code, stdout, stderr) = Roster("create", "--spawn", "--transport", core ? "herdr" : "terminal", "--roster-level", "global", "--orchestrator-pid", Self);

        var calls = string.Join(" | ", _runner.Calls.Select(c => string.Join(' ', c)));
        Assert.True(code == 0, $"exit {code}: {stdout}{stderr} :: {calls}");
        var member = JsonText.Parse(stdout).Member("members")?.AsArray().FirstOrDefault(m => m.Member("role")?.AsString() == "implementor");
        Assert.True(member is not null, stdout);
        if (core)
        {
            var nonce = member!.Value.Member("spawn_nonce")?.AsString();
            Assert.Matches("^[0-9a-f]{16}$", nonce);
            Assert.Contains("ah.spawn=" + nonce, calls, StringComparison.Ordinal);
        }
        else
        {
            Assert.True(member!.Value.Member("spawn_nonce") is null, stdout);
        }
    }

    [Theory]
    [InlineData("core")]
    [InlineData("tui")]
    [InlineData("terminal")]
    public void ACreatePlanNamesTheHerdrItIsFor(string where)
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"}]""");
        _sandbox.Executable("bin/hc");
        PutHerdrOnPath();
        switch (where)
        {
            case "core":
                _extraEnv["HC_TERMINAL_ID"] = "t1";
                break;
            case "tui":
                _extraEnv["HERDR_ENV"] = "1";
                break;
            default:
                _runner.Exit = argv => argv.Contains("list-sessions") ? 1 : 0;
                break;
        }

        var (code, stdout, stderr) = Roster("create", "--plan", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        var plan = JsonText.Parse(stdout).AsObject();
        var layout = plan.Get("layout_plan");
        var note = plan.Get("transport_note")?.AsString();
        var launch = plan["members"].AsArray()[0].Member("spawn")?.Member("launch")?.AsArray()[0].AsString();
        if (where == "terminal")
        {
            Assert.Equal("terminal", plan["transport"].AsString());
            Assert.True(plan.Get("herdr_flavour") is null, stdout);
            Assert.Contains("neither HERDR_ENV=1 (terminal herdr) nor HC_TERMINAL_ID (herdr desktop) is set, so members launch through terminal.", note, StringComparison.Ordinal);
            return;
        }

        Assert.Equal("herdr", plan["transport"].AsString());
        Assert.Equal(where, plan["herdr_flavour"].AsString());
        Assert.StartsWith("herdr agent start ", launch, StringComparison.Ordinal);
        Assert.Equal("ah roster layout-splits", layout?.Member("computed_by")?.AsString());
        if (where == "core")
        {
            Assert.StartsWith("herdr desktop (HC_TERMINAL_ID is set): ah launches members through `hc` itself.", note, StringComparison.Ordinal);
            Assert.True(layout?.Member("inspect_command") is null && layout?.Member("split_command") is null, stdout);
        }
        else
        {
            Assert.Null(note);
            Assert.Equal("herdr pane layout --current", layout?.Member("inspect_command")?.AsString());
            Assert.StartsWith("herdr pane split --pane <SPLIT_TARGET>", layout?.Member("split_command")?.AsString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DisbandCloseClosesTheMembersOfAnImplicitTeamThatNamesNoTransport()
    {
        // ah2-75: an implicit team keeps "transport": null; each row carries its own herdr_flavour and transport_id
        var members = "{\"role\":\"implementor\",\"name\":\"proj-implementor\",\"route\":\"peer\",\"transport_id\":\"w1:pA\",\"herdr_flavour\":\"tui\",\"model\":\"sonnet\"},"
            + "{\"role\":\"reviewer\",\"name\":\"proj-reviewer\",\"route\":\"peer\",\"transport_id\":\"w1:pB\",\"herdr_flavour\":\"tui\",\"model\":\"sonnet\"}";
        var herdr = new HerdrFake();
        PutHerdrOnPath();
        _extraEnv["HERDR_ENV"] = "1";
        _extraEnv["HERDR_PANE_ID"] = "pOrch";
        _extraEnv["HERDR_TAB_ID"] = "tCaller";
        _runner.Output = herdr.Answer;
        _runner.Exit = herdr.Exit;
        WriteTeam("proj", LiveTeamJson("x", members).Replace("\"transport\":\"x\"", "\"transport\":null,\"implicit\":true", StringComparison.Ordinal));
        herdr.Tabs.Add(("tS", "s"));
        herdr.Panes.Add(("w1:pA", "tS"));
        herdr.Panes.Add(("w1:pB", "tS"));
        herdr.Agents["w1:pA"] = "proj-implementor";
        herdr.Agents["w1:pB"] = "proj-reviewer";
        Watch(herdr);

        var result = DisbandClosing();

        var text = JsonText.Stringify(result, 0);
        var rows = result.Get("results")!.Value.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(r.Member("closed") is { IsTruthy: true }, text));
        Assert.DoesNotContain("has no addressable pane", text, StringComparison.Ordinal);
        Assert.DoesNotContain(herdr.Panes, p => p.Pane is "w1:pA" or "w1:pB");
    }

    [Fact]
    public void ANonHerdrTeamStoresNoFlavourEvenInACoreTerminal()
    {
        _extraEnv["HC_TERMINAL_ID"] = "t7";

        Assert.Null(CommittedFlavour("terminal"));
    }
}
