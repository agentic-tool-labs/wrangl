namespace Ah.Cli.Tests;

/// <summary>ah2-1129: the <c>herdr-app</c> doctor row under herdr core; warn only.</summary>
public sealed partial class RosterDoctorVerbTests
{
    private static readonly Dictionary<string, string?> CoreTerminal = new() { ["HC_TERMINAL_ID"] = "t1" };

    private List<Ah.Core.Json.JsonValue> HerdrAppRows(Dictionary<string, string?>? extra, bool answers, string ls = "{\"spaces\":[]}")
    {
        _runner = new FakeRunner
        {
            Exit = argv => argv.Contains("herdr-app") && !answers ? 1 : 0,
            Output = argv => !argv.Contains("herdr-app") ? string.Empty : argv.Contains("ls") ? ls : "{\"space\":\"sp1\"}",
        };
        return Parse(Roster(extra, "doctor").Stdout)["rows"].AsArray().Where(r => r.Member("name")!.Value.AsString() == "herdr-app").ToList();
    }

    [Fact]
    public void UnderCoreAnAnsweringAppIsOkAndNamesTheBinary()
    {
        var row = Assert.Single(HerdrAppRows(CoreTerminal, answers: true));

        Assert.Equal("ok", row.Member("status")!.Value.AsString());
        Assert.Equal("herdr-app answers", row.Member("detail")!.Value.AsString());
    }

    [Fact]
    public void UnderCoreASilentAppWarnsThatMembersArePlacedByLabels()
    {
        var row = Assert.Single(HerdrAppRows(CoreTerminal, answers: false));

        Assert.Equal("warn", row.Member("status")!.Value.AsString());
        Assert.Equal("herdr-app runs only where the Herdr window runs; from this machine ah places members by hc labels (new tabs and splits; no tab names, focus or moves)", row.Member("detail")!.Value.AsString());
    }
    [Fact]
    public void PrefixedIdsWithNoneLearntWarn()
    {
        var mixed = "{\"spaces\":[{\"id\":\"wsl/sp1\",\"tabs\":[{\"id\":\"wsl/tb1\",\"terminals\":[{\"terminal\":\"wsl/t4\"}]}]},{\"id\":\"sp2\",\"tabs\":[]}]}";

        var row = Assert.Single(HerdrAppRows(CoreTerminal, answers: true, mixed));

        Assert.Equal("warn", row.Member("status")!.Value.AsString());
        Assert.Equal("herdr-app ids carry a machine prefix ah could not match to HC_TERMINAL_ID; spawns into tabs will fail", row.Member("detail")!.Value.AsString());
    }

    [Fact]
    public void ALearntPrefixIsNamedInTheOkRow()
    {
        var own = "{\"spaces\":[{\"id\":\"wsl/sp1\",\"tabs\":[{\"id\":\"wsl/tb1\",\"terminals\":[{\"terminal\":\"wsl/t1\"}]}]}]}";

        var row = Assert.Single(HerdrAppRows(CoreTerminal, answers: true, own));

        Assert.Equal("ok", row.Member("status")!.Value.AsString());
        Assert.Equal("herdr-app answers; ids from herdr-app carry \"wsl/\"; ah translates them", row.Member("detail")!.Value.AsString());
    }

    [Fact]
    public void OutsideHerdrCoreThereIsNoHerdrAppRow()
    {
        Assert.Empty(HerdrAppRows(null, answers: false));
    }
}
