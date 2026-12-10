using Ah.Config;
using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>ah2-1042: herdr desktop takes capital-letter member names; under the terminal herdr an unusable team name with one safe replacement is replaced.</summary>
public sealed partial class RosterTeamVerbTests
{
    private static bool NameOk(JsonObject verdict) => verdict.Get("ok") is { IsTruthy: true };

    private static string Why(JsonObject verdict) => verdict.Get("why")!.Value.AsString();

    /// <summary>The launch shape of <c>ABC-1234-implementor</c> on herdr, built with neither herdr variable set, for a team stored as <paramref name="teamJson"/>.</summary>
    private string ShapeTextWithNoHerdrEnv(string teamJson)
    {
        WriteTeam("ABC-1234", teamJson);
        var services = ComposeServices();
        var registry = services.Config.ResolveConfig(Project, new ResolveOptions(Team: "ABC-1234"));
        var member = JsonText.Parse("""{"role":"implementor","name":"ABC-1234-implementor","route":"peer","model":"opus"}""");
        var outcome = services.Launch!.Shapes.SpawnShape(member, "herdr", new Ah.Launch.LaunchContext(Project, "ABC-1234", "ABC-1234", registry));
        return JsonText.Stringify(outcome.Shape, 0) + outcome.Fail;
    }

    [Fact]
    public void UnderHerdrDesktopACapitalLetterTeamKeepsItsNameAndTheTerminalHerdrStillRefusesIt()
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"}]""");

        // a process with neither herdr variable (ahd) takes the rule of the flavour its team stores; a team that stores none keeps the terminal
        // herdr's, which since ah2-1073 is given the name lower-cased
        Assert.DoesNotContain("-name rule", ShapeTextWithNoHerdrEnv("""{"transport":"herdr","herdr_flavour":"core","members":[]}"""), StringComparison.Ordinal);
        var unflavoured = ShapeTextWithNoHerdrEnv("""{"transport":"herdr","members":[]}""");
        Assert.DoesNotContain("-name rule", unflavoured, StringComparison.Ordinal);
        Assert.Contains("herdr agent start abc-1234-implementor ", unflavoured, StringComparison.Ordinal);

        _extraEnv["HC_TERMINAL_ID"] = "t1";
        var config = ComposeServices().Config;

        Assert.True(NameOk(config.ValidateHerdrName(JsonValue.FromString("ABC-1234-implementor"), "core")));
        Assert.True(NameOk(config.ValidateHerdrName(JsonValue.FromString("ABC-1234-so-s"), "core")));
        Assert.True(NameOk(config.ValidateHerdrName(JsonValue.FromString("1097-implementor"), "core")));
        Assert.True(NameOk(config.ValidateHerdrName(JsonValue.FromString(new string('A', 32)), "core")));
        foreach (var bad in new[] { "CON.1097-implementor", "-CON-implementor", "_CON-implementor" })
        {
            Assert.False(NameOk(config.ValidateHerdrName(JsonValue.FromString(bad), "core")), bad);
        }

        var tooLong = config.ValidateHerdrName(JsonValue.FromString(new string('A', 33)), "core");
        Assert.False(NameOk(tooLong));
        Assert.Contains("(33 chars) does not match herdr desktop's member-name rule [A-Za-z0-9][A-Za-z0-9_-]{0,31} (max 32 characters) — use a shorter --team, role or --member name", Why(tooLong), StringComparison.Ordinal);

        // the nearest inputs that must not pass: the same names under the terminal herdr, by name and by no flavour
        foreach (var name in new[] { "ABC-1234-implementor", "ABC-1234-so-s" })
        {
            foreach (var flavour in new[] { "tui", null })
            {
                var refused = config.ValidateHerdrName(JsonValue.FromString(name), flavour);
                Assert.False(NameOk(refused));
                Assert.Equal(Why(config.ValidateHerdrName(JsonValue.FromString(name))), Why(refused));
                Assert.Contains("does not match Herdr's agent-name rule [a-z][a-z0-9_-]{0,31} (max 32 characters) — create the team with a shorter `--team <name>`, or use a shorter role or --member name", Why(refused), StringComparison.Ordinal);
            }
        }

        var (code, stdout, stderr) = Roster("create", "--plan", "--team", "ABC-1234", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 0, stdout + stderr);
        var plan = JsonText.Parse(stdout);
        var member = plan.Member("members")!.Value.AsArray().Single();
        Assert.Equal("ABC-1234-implementor", member.Member("name")!.Value.AsString());
        Assert.True(member.Member("spawn")!.Value.Member("refuse") is null, stdout);
        Assert.True(plan.Member("team_name_replaced") is null, stdout);
        Assert.DoesNotContain("can't be used", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void UnderTheTerminalHerdrAnUnusableTeamNameIsReplacedByItsSuggestionAndSaysSo()
    {
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"}]""");
        _extraEnv["HERDR_ENV"] = "1";

        var (code, stdout, stderr) = Roster("create", "--plan", "--team", "ABC-1234", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 0, stdout + stderr);
        var plan = JsonText.Parse(stdout);
        Assert.Equal("abc-1234-implementor", plan.Member("members")!.Value.AsArray().Single().Member("name")!.Value.AsString());
        var replaced = plan.Member("team_name_replaced")!.Value;
        Assert.Equal("ABC-1234", replaced.Member("from")!.Value.AsString());
        Assert.Equal("abc-1234", replaced.Member("to")!.Value.AsString());
        Assert.Equal("explicit", replaced.Member("source")!.Value.AsString());
        var why = replaced.Member("why")!.Value.AsString();
        Assert.Contains("does not match Herdr's agent-name rule", why, StringComparison.Ordinal);
        Assert.Contains($"ah roster: Team name \"ABC-1234\" (explicit) can't be used: {why}. Using \"abc-1234\" instead; pass --team <name> to choose another.\n", stderr, StringComparison.Ordinal);

        // the folder's own name, with no --team: the same replacement, sourced "basename"
        var folder = Path.Combine(_sandbox.Root, "ABC-1234");
        Directory.CreateDirectory(folder);
        var (derivedCode, derivedOut, derivedErr) = Roster("create", "--plan", "--roster-level", "global", "--orchestrator-pid", Self, "--cwd", folder);

        Assert.True(derivedCode == 0, derivedOut + derivedErr);
        var derived = JsonText.Parse(derivedOut).Member("team_name_replaced")!.Value;
        Assert.Equal("abc-1234", derived.Member("to")!.Value.AsString());
        Assert.Equal("basename", derived.Member("source")!.Value.AsString());

        // a folder name that fails the team-name rule itself: replaced too, not refused
        var bad = Path.Combine(_sandbox.Root, "bad name!");
        Directory.CreateDirectory(bad);
        var (badCode, badOut, badErr) = Roster("create", "--plan", "--roster-level", "global", "--orchestrator-pid", Self, "--cwd", bad);

        Assert.True(badCode == 0, badOut + badErr);
        var badReplaced = JsonText.Parse(badOut).Member("team_name_replaced")!.Value;
        Assert.Equal("basename", badReplaced.Member("source")!.Value.AsString());
        Assert.Equal("bad-name", badReplaced.Member("to")!.Value.AsString());
        Assert.Contains("Using \"bad-name\" instead; pass --team <name> to choose another.\n", badErr, StringComparison.Ordinal);
    }

    [Fact]
    public void ALongUnusableFolderNameIsReplacedTheSameByCreateAndCreatePlanWithNoTeam()
    {
        // ah2-1477: the folder name is longer than its fitted member name (my-very-long-…-implementor cut to 32), which threw startIndex
        WriteGlobalRosterMembers("""[{"role":"implementor","model":"opus"}]""");
        _extraEnv["HERDR_ENV"] = "1";
        var folder = Path.Combine(_sandbox.Root, "My-Very-Long-Repository-Name-Here");
        Directory.CreateDirectory(folder);

        var (planCode, planOut, planErr) = Roster("create", "--plan", "--roster-level", "global", "--orchestrator-pid", Self, "--cwd", folder);
        var (bareCode, bareOut, bareErr) = Roster("create", "--roster-level", "global", "--orchestrator-pid", Self, "--cwd", folder);

        Assert.True(planCode == 0, planOut + planErr);
        Assert.Equal(bareCode, planCode);
        Assert.Equal(bareOut, planOut);
        Assert.Equal(bareErr, planErr);
        var replaced = JsonText.Parse(planOut).Member("team_name_replaced")!.Value;
        Assert.Equal("basename", replaced.Member("source")!.Value.AsString());
        Assert.Equal("my-very-long-reposit", replaced.Member("to")!.Value.AsString());
    }

    [Fact]
    public void ARoleNoTeamNameCanFitIsStillRefusedWithNoReplacement()
    {
        // the nearest input that must not be replaced: no name is safe, so the refusal stands
        var role = "r" + new string('x', 30);
        var file = Path.Combine(_sandbox.Home, ".claude", "ah2", "agent-hierarchy.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"version":1,"enabled":true,"roles":{"ROLE":{"class":"implement","routes":"x","model":"opus"}},"roster":{"route":"peer","members":[{"role":"ROLE","model":"opus"}]}}""".Replace("ROLE", role, StringComparison.Ordinal));
        _extraEnv["HERDR_ENV"] = "1";

        var (code, stdout, stderr) = Roster("create", "--plan", "--team", "ABC-1234", "--roster-level", "global", "--orchestrator-pid", Self);

        Assert.True(code == 2, stdout + stderr);
        var refusal = JsonText.Parse(stdout);
        Assert.Equal("team-name-unusable", refusal.Member("refused")!.Value.AsString());
        Assert.False(refusal.Member("needs_user_choice")!.Value.AsBool());
        Assert.True(refusal.Member("team_name_replaced") is null, stdout);
        Assert.Contains("No team name can make member names valid under herdr: ", stderr, StringComparison.Ordinal);
        Assert.Contains(". Tell the user; the fix is a shorter or renamed role or --member name. Do not retry with a name of your own.", stderr, StringComparison.Ordinal);
    }

    /// <summary>The herdr launch shape of <c>&lt;team&gt;-architect-1</c> in the existing team <paramref name="team"/>.</summary>
    private (string Shape, string? Fail) CapitalTeamShape(string team = "MyRepo")
    {
        WriteTeam(team, """{"transport":"herdr","members":[]}""");
        var services = ComposeServices();
        var registry = services.Config.ResolveConfig(Project, new ResolveOptions(Team: team));
        var member = JsonText.Parse($$"""{"role":"architect","name":"{{team}}-architect-1","route":"peer","model":"opus"}""");
        var outcome = services.Launch!.Shapes.SpawnShape(member, "herdr", new Ah.Launch.LaunchContext(Project, team, team, registry));
        return (JsonText.Stringify(outcome.Shape, 0), outcome.Fail);
    }

    [Fact]
    public void UnderTheTerminalHerdrACapitalLetterTeamSpawnsWithTheLowerCasedAgentNameAndKeepsItsStoredName()
    {
        // ah2-1073: the terminal herdr is given the member name lower-cased; ah's name stays as stored
        _extraEnv["HERDR_ENV"] = "1";
        var (tui, tuiFail) = CapitalTeamShape();
        Assert.Null(tuiFail);
        Assert.Contains("herdr agent start myrepo-architect-1 ", tui, StringComparison.Ordinal);
        Assert.DoesNotContain("herdr agent start MyRepo-architect-1", tui, StringComparison.Ordinal);
        Assert.Contains("--name MyRepo-architect-1 ", tui, StringComparison.Ordinal);
        Assert.Contains("""\"AH_MEMBER_NAME\":\"MyRepo-architect-1\"}""", tui, StringComparison.Ordinal);

        // the nearest input folding cannot fix: a leading digit is still refused with today's text
        var (digit, _) = CapitalTeamShape("1097");
        Assert.Contains("member 1097-architect-1: derived name", digit, StringComparison.Ordinal);
        Assert.Contains("does not match Herdr's agent-name rule", digit, StringComparison.Ordinal);
        Assert.DoesNotContain("herdr agent start", digit, StringComparison.Ordinal);

        // the nearest input that must not fold: herdr desktop takes the stored name as is
        _extraEnv.Remove("HERDR_ENV");
        _extraEnv["HC_TERMINAL_ID"] = "t1";
        var (core, coreFail) = CapitalTeamShape();
        Assert.Null(coreFail);
        Assert.Contains("herdr agent start MyRepo-architect-1 ", core, StringComparison.Ordinal);
        Assert.DoesNotContain("myrepo-architect-1", core, StringComparison.Ordinal);
    }
}
