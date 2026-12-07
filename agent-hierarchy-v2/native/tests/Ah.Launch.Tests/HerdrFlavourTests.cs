using Ah.Core.Json;
using Ah.Core.Mux;
using Ah.TestKit;

namespace Ah.Launch.Tests;

/// <summary>herdr desktop P1: the flavour from the env and the team record, the guard, and the layout rule without positions.</summary>
public sealed class HerdrFlavourTests
{
    private sealed class Runner(bool tmuxUp) : IMuxRunner
    {
        public MuxResult Run(string binary, IReadOnlyList<string> args, double timeoutMs, int outputCapBytes = 1 << 20, string? workingDirectory = null, IReadOnlyDictionary<string, string?>? environment = null) =>
            new(tmuxUp, string.Empty, string.Empty, tmuxUp ? 0 : 1, false, tmuxUp ? null : "no server");
    }

    private static MuxTransports Transports(bool tmuxUp, params (string Name, string Value)[] vars) =>
        new(new FakeEnvironment(vars.ToDictionary(v => v.Name, v => v.Value)), new Runner(tmuxUp));

    [Theory]
    [InlineData("1", "t7", "herdr", HerdrFlavour.Tui)] // a TUI run inside a core terminal
    [InlineData("0", "t7", "herdr", HerdrFlavour.Core)]
    [InlineData("", "t7", "herdr", HerdrFlavour.Core)]
    [InlineData(null, "t7", "herdr", HerdrFlavour.Core)]
    [InlineData(null, "", "tmux", null)] // an empty HC_TERMINAL_ID is not core
    [InlineData(null, null, "tmux", null)]
    public void DetectionTable(string? herdrEnv, string? terminalId, string transport, string? flavour)
    {
        var vars = new List<(string, string)>();
        if (herdrEnv is not null)
        {
            vars.Add(("HERDR_ENV", herdrEnv));
        }

        if (terminalId is not null)
        {
            vars.Add(("HC_TERMINAL_ID", terminalId));
        }

        var t = Transports(true, [.. vars]);
        Assert.Equal(transport, t.Detect());
        Assert.Equal(flavour, t.Flavour());
    }

    [Fact]
    public void NeitherSetAndNoTmuxIsTerminal() => Assert.Equal("terminal", Transports(false).Detect());

    [Fact]
    public void TheStoredFlavourWinsAndAMissingFieldIsTui()
    {
        Assert.Equal(HerdrFlavour.Core, HerdrFlavour.OfTeam(new JsonObject { ["transport"] = "herdr", ["herdr_flavour"] = "core" }));
        Assert.Equal(HerdrFlavour.Tui, HerdrFlavour.OfTeam(new JsonObject { ["transport"] = "herdr" }));
        Assert.Equal(HerdrFlavour.Tui, HerdrFlavour.OfTeam(new JsonObject { ["herdr_flavour"] = "Core" }));
        Assert.Equal(HerdrFlavour.Tui, HerdrFlavour.OfTeam(null));
    }

    [Fact]
    public void TheGuardCoversTheCoreBinaries()
    {
        var guard = new MuxGuard(new FakeEnvironment(new Dictionary<string, string>()), null!, null!, 1);
        Assert.Contains("hc", guard.GuardedBinaries);
        Assert.Contains("herdr-app", guard.GuardedBinaries);
        Assert.DoesNotContain("hcx", guard.GuardedBinaries);
    }

    private static JsonArray OnePane(double width, double height) =>
        [new JsonObject { ["pane_id"] = "t1", ["rect"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = width, ["height"] = height } }];

    [Fact]
    public void WithoutPositionsTheAspectRuleDecides()
    {
        // 100x40 in a 100x40 tab, grid: the band rule says down (40*2*2 > 40*3); the aspect rule says right (100 > 80).
        var rules = new LayoutRules();
        Assert.Equal(new SplitDecision("t1", "right"), rules.NextSplit("grid", 3, "t1", [], OnePane(100, 40), positions: false));
        Assert.Equal(new SplitDecision("t1", "down"), rules.NextSplit("grid", 3, "t1", [], OnePane(100, 40)));
        Assert.Equal(new SplitDecision("t1", "down"), rules.NextSplit("grid", 3, "t1", [], OnePane(100, 40), positions: true));
    }

    /// <summary>
    /// ah2-1300 slice A: a TUI herdr launch records the launcher's absolute <c>HERDR_SOCKET_PATH</c> on the member; an unset or
    /// relative socket, or a core launch, records nothing and clears a value already on the member.
    /// </summary>
    [Theory]
    [InlineData("/tmp/x/herdr.sock", HerdrFlavour.Tui, "/tmp/x/herdr.sock")]
    [InlineData(null, HerdrFlavour.Tui, null)]
    [InlineData("", HerdrFlavour.Tui, null)]
    [InlineData("tmp/x/herdr.sock", HerdrFlavour.Tui, null)]
    [InlineData("/tmp/x/herdr.sock", HerdrFlavour.Core, null)]
    public void ATuiLaunchRecordsItsAbsoluteSocket(string? socket, string flavour, string? expected)
    {
        var rig = ScenarioRig.Create(env =>
        {
            if (socket is not null)
            {
                env["HERDR_SOCKET_PATH"] = socket;
            }
        });
        foreach (var bin in new[] { "claude", "hc" })
        {
            var path = rig.Sandbox.Root + "/bin/" + bin;
            File.WriteAllText(path, "#!/bin/sh\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        rig.Mux.Override = request => request.Argv is ["herdr", ..] or ["hc", ..] or ["herdr-app", ..] ? FakeMux.Exit(1) : null;
        var member = new JsonObject { ["role"] = "implementor", ["name"] = "alpha-implementor" };
        var outcome = rig.Shapes.SpawnShape(member.Clone(), "herdr", rig.Context);
        Assert.Null(outcome.Fail);
        member["spawn"] = outcome.Shape;
        member[HerdrEnvironment.SocketField] = "/stale/herdr.sock";
        var launcher = rig.Launcher with { Herdr = rig.Herdr.ForFlavour(flavour) };

        _ = launcher.LayoutAndLaunch(rig.Cwd, [member], "herdr", "split", rig.Cwd, "spawn-one", rig.Context, new LayoutOptions(Anchor: new PlacementAnchor("1-2", null), DeferRegistration: true));

        Assert.Equal(flavour, member.Get(HerdrFlavour.Field)?.AsString());
        Assert.Equal(expected, member.Get(HerdrEnvironment.SocketField)?.AsString());
    }

    [Fact]
    public void WithoutPositionsColumnsStillGoRight() =>
        Assert.Equal("right", new LayoutRules().NextSplit("auto", 2, "t1", [], OnePane(40, 100), positions: false).Direction);
}
