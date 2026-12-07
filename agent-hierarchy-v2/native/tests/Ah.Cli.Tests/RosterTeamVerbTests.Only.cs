using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary><c>create --only &lt;roles&gt;</c> (b531): plan only the roster members with the named roles; an unknown role or an empty selection is a warning, never a refusal.</summary>
public sealed partial class RosterTeamVerbTests
{
    private const string OnlyMembers =
        """[{"role":"architect","model":"opus"},{"role":"implementor","model":"opus"},{"role":"implementor","model":"opus"},{"role":"reviewer","model":"opus"}]""";

    private static readonly string[] ArchitectAndReviewer = ["architect", "reviewer"];

    /// <summary>A global roster of architect, implementor, implementor, reviewer.</summary>
    private void WriteOnlyRoster()
    {
        var file = Path.Combine(_sandbox.Home, ".claude", "ah2", "agent-hierarchy.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $$$"""{"version":1,"enabled":true,"roster":{"route":"peer","members":{{{OnlyMembers}}}}}""");
    }

    private (int Code, JsonObject Plan, string Stderr) OnlyPlan(params string[] extra)
    {
        var (code, stdout, stderr) = Roster(["create", "--plan", .. extra]);
        Assert.True(code == 0, stdout + stderr);
        return (code, JsonText.Parse(stdout).AsObject(), stderr);
    }

    private static List<string> PlannedNames(JsonObject plan) =>
        plan["members"].AsArray().Select(m => m.Member("name")!.Value.AsString()).ToList();

    private static List<string> OnlyWarningLines(JsonObject plan) =>
        plan.Get("warnings") is { IsArray: true } w ? w.AsArray().Select(x => x.AsString()).Where(x => x.StartsWith("--only", StringComparison.Ordinal)).ToList() : [];

    /// <summary>Case 1: whole roles kept in roster order, each named as a full create names it; the filter runs before naming.</summary>
    [Fact]
    public void CreatePlanOnlyKeepsTheNamedRolesInRosterOrderWithTheirFullCreateNames()
    {
        WriteOnlyRoster();
        var full = PlannedNames(OnlyPlan().Plan);

        var (_, plan, _) = OnlyPlan("--only", "implementor,architect");

        var names = PlannedNames(plan);
        Assert.Equal(3, names.Count);
        Assert.Equal(full.Take(3), names);
        Assert.EndsWith("-implementor-2", names[2], StringComparison.Ordinal);
        Assert.DoesNotContain(plan["members"].AsArray(), m => m.Member("role")!.Value.AsString() == "reviewer");
        Assert.Empty(OnlyWarningLines(plan));
    }

    /// <summary>Case 2: an unknown role is a warning naming it and listing the roster's roles; the known one is kept.</summary>
    [Fact]
    public void CreatePlanOnlyWithAnUnknownRoleWarnsAndKeepsTheKnownOne()
    {
        WriteOnlyRoster();

        var (_, plan, stderr) = OnlyPlan("--only", "architect", "--only", "nope");

        var member = Assert.Single(plan["members"].AsArray());
        Assert.Equal("architect", member.Member("role")!.Value.AsString());
        var line = Assert.Single(OnlyWarningLines(plan));
        Assert.Equal("--only names role nope, which the roster has no member for; it was ignored. Roles in this roster: architect, implementor, reviewer", line);
        Assert.Contains("ah roster: warning — --only names role nope", stderr, StringComparison.Ordinal);
    }

    /// <summary>Case 3 (regression guard): no --only plans all four members and adds no --only warning.</summary>
    [Fact]
    public void CreatePlanWithoutOnlyPlansEveryMember()
    {
        WriteOnlyRoster();

        var (_, plan, _) = OnlyPlan();

        Assert.Equal(4, plan["members"].AsArray().Count);
        Assert.Empty(OnlyWarningLines(plan));
    }

    /// <summary>A valueless --only is a warning and is ignored: the full roster is planned, exit 0 (no new refusal).</summary>
    [Fact]
    public void CreatePlanOnlyWithNoValueWarnsAndPlansEveryMember()
    {
        WriteOnlyRoster();

        var (_, plan, stderr) = OnlyPlan("--only");

        Assert.Equal(4, plan["members"].AsArray().Count);
        Assert.Equal("--only given with no roles; ignored", Assert.Single(OnlyWarningLines(plan)));
        Assert.Contains("ah roster: warning — --only given with no roles; ignored", stderr, StringComparison.Ordinal);
    }

    /// <summary>Case 4: every role unknown is an empty team with both warnings, exit 0.</summary>
    [Fact]
    public void CreatePlanOnlyWithNoKnownRolePlansNoMemberAndWarnsTwice()
    {
        WriteOnlyRoster();

        var (_, plan, _) = OnlyPlan("--only", "nope");

        Assert.Empty(plan["members"].AsArray());
        var lines = OnlyWarningLines(plan);
        Assert.Equal(2, lines.Count);
        Assert.StartsWith("--only names role nope", lines[0], StringComparison.Ordinal);
        Assert.Equal("--only selected no member: the team has no members; add them with ah roster spawn-one", lines[1]);
    }

    /// <summary>Negative: role match is ordinal (a case difference is unknown); pieces are trimmed; a repeated role counts once.</summary>
    [Fact]
    public void CreatePlanOnlyMatchesRolesOrdinallyAfterTrimming()
    {
        WriteOnlyRoster();

        var (_, cased, _) = OnlyPlan("--only", "Architect");
        Assert.Empty(cased["members"].AsArray());
        Assert.StartsWith("--only names role Architect", OnlyWarningLines(cased)[0], StringComparison.Ordinal);

        var (_, trimmed, _) = OnlyPlan("--only", " architect , reviewer ", "--only", "architect");
        Assert.Equal(ArchitectAndReviewer, trimmed["members"].AsArray().Select(m => m.Member("role")!.Value.AsString()));
        Assert.Empty(OnlyWarningLines(trimmed));
    }

    /// <summary>Case 5: --from filters the history entry's members after validating the whole entry.</summary>
    [Fact]
    public void CreatePlanFromAHistoryEntryWithOnlyKeepsThatRole()
    {
        WriteOnlyRoster();
        File.WriteAllText(
            Path.Combine(Hierarchy, "team-history.json"),
            $$$"""{"version":1,"teams":[{"id":"h1","fingerprint":"f1","alias":"proj","members":{{{OnlyMembers}}}}]}""");

        var (_, plan, _) = OnlyPlan("--from", "h1", "--only", "reviewer");

        var member = Assert.Single(plan["members"].AsArray());
        Assert.Equal("reviewer", member.Member("role")!.Value.AsString());
        Assert.Empty(OnlyWarningLines(plan));
    }
}
