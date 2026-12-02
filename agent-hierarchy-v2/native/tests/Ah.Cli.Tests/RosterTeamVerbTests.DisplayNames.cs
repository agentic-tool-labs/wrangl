using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>
/// ah2-856 S2: a member's display name through every builder that makes a member row from a whitelist (spawn, replace, ad hoc, create,
/// snapshot and resume, team history), the spawn flag and the roster row's default. A dropped name is the defect these tests exist for.
/// </summary>
public sealed partial class RosterTeamVerbTests
{
    private string _namedTree = string.Empty;

    private string _namedHome = string.Empty;

    /// <summary>A global roster with one implementor whose row holds <paramref name="displayName"/> (JSON text), and a team home to spawn into.</summary>
    private void ArrangeNamedRoster(string? displayName = "\"Ada\"")
    {
        var file = Path.Combine(_sandbox.Home, ".claude", "ah2", "agent-hierarchy.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var key = displayName is null ? string.Empty : ",\"display_name\":" + displayName;
        File.WriteAllText(file, "{\"version\":1,\"enabled\":true,\"roster\":{\"route\":\"peer\",\"members\":[{\"role\":\"implementor\",\"model\":\"sonnet\"" + key + "}]}}");
        _namedHome = SpawnTeamHome();
        WriteHomeDocument(_namedHome);
        _namedTree = MakeWorkTree("t1");
    }

    private (int Code, JsonObject Out, string Err) SpawnNamed(string verb, params string[] extra)
    {
        AgeSpawnedRows();
        string[] head = verb == "spawn-one" ? ["spawn-one", "implementor"] : ["spawn-ad-hoc", "implementor", "--model", "sonnet"];
        var (code, stdout, stderr) = Roster([.. head, "--team", "proj", "--orchestrator-pid", Self, "--cwd", _namedTree, .. extra]);
        return (code, stdout.Length > 0 ? JsonText.Parse(stdout).AsObject() : new JsonObject(), stdout + stderr);
    }

    private List<JsonValue> NamedRows() =>
        [.. JsonText.Parse(_sandbox.TeamText(Path.Combine(_namedHome, "teams", "proj.json"))).Member("members")!.Value.AsArray()];

    private static string? Shown(JsonValue row) => row.Member("display_name") is { IsText: true } v ? v.AsString() : null;

    // ---- nothing set (Amendment 3): no flag, no roster default, no row key. Every builder writes the row it wrote in 2.0.82.

    /// <summary>Spawn, respawn and ad hoc spawn with nothing set: no <c>display_name</c> on the row, and none anywhere in the output.</summary>
    [Theory]
    [InlineData("spawn-one", false)]
    [InlineData("spawn-one", true)]
    [InlineData("spawn-ad-hoc", false)]
    public void WithNoDisplayNameSetASpawnedRowAndItsOutputCarryNoNewKey(string verb, bool respawn)
    {
        ArrangeNamedRoster(null);

        var (code, _, text) = SpawnNamed(verb);
        if (respawn)
        {
            (code, _, text) = SpawnNamed(verb, "--replace-live");
        }

        Assert.True(code == 0, text);
        Assert.DoesNotContain("display_name", text, StringComparison.Ordinal);
        Assert.DoesNotContain("display_name", _sandbox.TeamText(Path.Combine(_namedHome, "teams", "proj.json")), StringComparison.Ordinal);
        _ = Assert.Single(NamedRows());
    }

    /// <summary>Create with nothing set: the plan, the launch result, the commit and the stored team carry no <c>display_name</c>.</summary>
    [Fact]
    public void WithNoDisplayNameSetACreatedTeamAndItsOutputCarryNoNewKey()
    {
        ArrangeNamedRoster(null);
        _sandbox.Executable("bin/hc");
        _extraEnv["PATH"] = _sandbox.Bin;
        _runner.Exit = argv => argv.Contains("herdr-app") ? 1 : 0;

        var (code, stdout, stderr) = Roster("create", "--yes", "--transport", "terminal", "--roster-level", "global", "--team", "made", "--orchestrator-pid", Self, "--cwd", _namedTree);

        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("display_name", stdout + stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("display_name", _sandbox.TeamText(Path.Combine(_namedHome, "teams", "made.json")), StringComparison.Ordinal);
    }

    /// <summary>Snapshot and resume with nothing set: the snapshot answer, the resume answer and the restored row carry no <c>display_name</c>.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithNoDisplayNameSetAResumedRowAndItsOutputCarryNoNewKey(bool rowStillThere)
    {
        var home = ResumeHome();
        _sandbox.PlantTeam(Path.Combine(home, "teams", "proj.json"), LiveTeamJson("tmux", RowWith(",\"model\":\"opus\"")));
        WriteHomeGrants(home, "log", "{\"proj-implementor\":{\"work_root\":\"" + FamilyWorkTree("rf") + "\",\"stream\":null,\"role\":\"implementor\",\"extra\":[]}}");
        var (snapshotCode, snapshotOut, snapshotErr) = Roster("snapshot", "--team", "proj", "--cwd", Project);
        Assert.True(snapshotCode == 0, snapshotOut + snapshotErr);
        DismissEverything(home);
        if (rowStillThere)
        {
            _sandbox.PlantTeam(Path.Combine(home, "teams", "proj.json"), LiveTeamJson("tmux", RowWith(",\"model\":\"opus\"")));
        }

        var (code, _, text) = ResumeYes(JsonText.Parse(snapshotOut).Member("snapshot")!.Value.AsString());

        Assert.True(code == 0, text);
        Assert.DoesNotContain("display_name", snapshotOut + text, StringComparison.Ordinal);
        Assert.DoesNotContain("display_name", _sandbox.TeamText(Path.Combine(home, "teams", "proj.json")), StringComparison.Ordinal);
    }

    /// <summary>The slice's smoke check: the flag wins over the roster default, and a respawn of the same member with no flag keeps the old row's name, not the default.</summary>
    [Fact]
    public void ASpawnedRowTakesTheFlagOverTheRosterDefaultAndARespawnKeepsTheOldRowsName()
    {
        ArrangeNamedRoster();

        var (code, spawned, err) = SpawnNamed("spawn-one", "--display-name", "  Winston ");
        var first = Assert.Single(NamedRows());
        var (again, _, againErr) = SpawnNamed("spawn-one", "--replace-live");

        Assert.True(code == 0, err);
        Assert.Equal("Winston", Shown(first));
        Assert.Equal("Winston", Shown(spawned["member"]));
        Assert.Null(spawned.Get("display_name_note"));
        Assert.True(again == 0, againErr);
        var row = Assert.Single(NamedRows());
        Assert.Equal((first.Member("name")!.Value.AsString(), "Winston"), (row.Member("name")!.Value.AsString(), Shown(row)));
    }

    [Fact]
    public void ANewRowTakesTheRosterDefaultAndEveryInstanceOfTheRoleSharesIt()
    {
        ArrangeNamedRoster();

        var (code, _, err) = SpawnNamed("spawn-one");

        Assert.True(code == 0, err);
        Assert.Equal("Ada", Shown(Assert.Single(NamedRows())));
    }

    /// <summary>Negative for the default: a row that had its name cleared stays cleared across a respawn; the roster default does not come back.</summary>
    [Fact]
    public void NegativeAClearedNameStaysClearedAcrossARespawnAlthoughTheRosterHasADefault()
    {
        ArrangeNamedRoster();
        Assert.Equal(0, SpawnNamed("spawn-one").Code);
        var name = Assert.Single(NamedRows()).Member("name")!.Value.AsString();
        var (cleared, clearOut, clearErr) = Roster("rename", "--member", name, "--clear", "--team", "proj", "--cwd", _namedTree);
        Assert.True(cleared == 0, clearOut + clearErr);

        var (code, _, err) = SpawnNamed("spawn-one", "--replace-live");

        Assert.True(code == 0, err);
        var row = Assert.Single(NamedRows());
        Assert.Equal(name, row.Member("name")!.Value.AsString());
        Assert.Null(row.Member("display_name"));
    }

    [Fact]
    public void NegativeAnEmptyFlagMeansNoDisplayNameAlthoughTheRosterHasADefault()
    {
        ArrangeNamedRoster();

        var (code, spawned, err) = SpawnNamed("spawn-one", "--display-name", "");

        Assert.True(code == 0, err);
        Assert.Null(Assert.Single(NamedRows()).Member("display_name"));
        Assert.Null(spawned.Get("display_name_note"));
    }

    /// <summary>Negative: text that breaks the rule never stops a spawn. The member launches with no display name (the flag still wins over the default) and the output says why.</summary>
    [Theory]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890", "61 characters; at most 60")]
    [InlineData("a\nb", "control character or a line break")]
    [InlineData("   ", "empty after trimming")]
    public void NegativeABadFlagSpawnsTheMemberWithNoDisplayNameAndANote(string text, string why)
    {
        ArrangeNamedRoster();

        var (code, spawned, err) = SpawnNamed("spawn-one", "--display-name", text);

        Assert.True(code == 0, err);
        Assert.True(spawned["spawned"].AsBool());
        Assert.Null(Assert.Single(NamedRows()).Member("display_name"));
        Assert.Contains(why, spawned["display_name_note"].AsString(), StringComparison.Ordinal);
    }

    /// <summary>Negative: a hand-edited roster default that breaks the rule is none, noted, and the spawn goes ahead.</summary>
    [Theory]
    [InlineData("7", "not text")]
    [InlineData("\"0123456789012345678901234567890123456789012345678901234567890\"", "61 characters; at most 60")]
    public void NegativeABadRosterDefaultSpawnsTheMemberWithNoDisplayNameAndANote(string stored, string why)
    {
        ArrangeNamedRoster(stored);

        var (code, spawned, err) = SpawnNamed("spawn-one");

        Assert.True(code == 0, err);
        Assert.Null(Assert.Single(NamedRows()).Member("display_name"));
        Assert.Contains(why, spawned["display_name_note"].AsString(), StringComparison.Ordinal);
    }

    /// <summary>Negative for the widened flag lists: a flag one letter off is still refused by both spawn verbs.</summary>
    [Theory]
    [InlineData("spawn-one")]
    [InlineData("spawn-ad-hoc")]
    public void NegativeAFlagThatIsNotDisplayNameIsStillRefused(string verb)
    {
        ArrangeNamedRoster();

        var (code, _, err) = SpawnNamed(verb, "--display-nam", "Winston");

        Assert.Equal(2, code);
        Assert.Contains("unrecognized flag --display-nam", err, StringComparison.Ordinal);
        Assert.Empty(NamedRows());
    }

    /// <summary>The ad hoc row builder: the flag lands on the row; with no flag there is none, whatever the roster says for that role.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAdHocRowTakesTheFlagAndNeverTheRosterDefault(bool flag)
    {
        ArrangeNamedRoster();

        var (code, _, err) = SpawnNamed("spawn-ad-hoc", flag ? ["--display-name", "Winston"] : []);

        Assert.True(code == 0, err);
        Assert.Equal(flag ? "Winston" : null, Shown(Assert.Single(NamedRows())));
    }

    /// <summary>The team-create builders (plan entry, launch result, commit keys, commit): the created row carries the roster row's display name.</summary>
    [Theory]
    [InlineData("\"Ada\"", "Ada", false)]
    [InlineData("\" Ada \"", "Ada", false)]
    [InlineData(null, null, false)]
    [InlineData("\"a\\nb\"", null, true)]
    public void ACreatedRowTakesTheRosterRowsDisplayNameAndABadOneIsDroppedAndNoted(string? stored, string? expected, bool noted)
    {
        ArrangeNamedRoster(stored);
        _sandbox.Executable("bin/hc");
        _extraEnv["PATH"] = _sandbox.Bin;
        _runner.Exit = argv => argv.Contains("herdr-app") ? 1 : 0;

        var (code, stdout, stderr) = Roster("create", "--yes", "--transport", "terminal", "--roster-level", "global", "--team", "made", "--orchestrator-pid", Self, "--cwd", _namedTree);

        Assert.True(code == 0, stdout + stderr);
        var made = JsonText.Parse(_sandbox.TeamText(Path.Combine(_namedHome, "teams", "made.json"))).Member("members")!.Value.AsArray();
        Assert.Equal(expected, Shown(Assert.Single(made)));
        Assert.Equal(noted, JsonText.Parse(stdout).Member("commit")!.Value.Member("display_name_note") is not null);
    }

    /// <summary>
    /// The snapshot and resume builders. A row that is gone from the team file comes back with the snapshot's display name; a row still
    /// there keeps its own, so one cleared after the snapshot stays cleared (negative).
    /// </summary>
    [Theory]
    [InlineData(null, "Winston")]
    [InlineData("", null)]
    [InlineData(",\"display_name\":\"Ada\"", "Ada")]
    public void AResumedRowKeepsItsDisplayNameFromTheTeamFileElseFromTheSnapshot(string? rowAtResume, string? expected)
    {
        var home = ResumeHome();
        _sandbox.PlantTeam(Path.Combine(home, "teams", "proj.json"), LiveTeamJson("tmux", RowWith(",\"model\":\"opus\",\"display_name\":\"Winston\"")));
        WriteHomeGrants(home, "log", "{\"proj-implementor\":{\"work_root\":\"" + FamilyWorkTree("rf") + "\",\"stream\":null,\"role\":\"implementor\",\"extra\":[]}}");
        var (snapshotCode, snapshotOut, snapshotErr) = Roster("snapshot", "--team", "proj", "--cwd", Project);
        Assert.True(snapshotCode == 0, snapshotOut + snapshotErr);
        var snapshot = JsonText.Parse(snapshotOut).Member("snapshot")!.Value.AsString();
        DismissEverything(home);
        if (rowAtResume is not null)
        {
            _sandbox.PlantTeam(Path.Combine(home, "teams", "proj.json"), LiveTeamJson("tmux", RowWith(",\"model\":\"opus\"" + rowAtResume)));
        }

        var (code, _, text) = ResumeYes(snapshot);

        Assert.True(code == 0, text);
        var row = Assert.Single(JsonText.Parse(_sandbox.TeamText(Path.Combine(home, "teams", "proj.json"))).Member("members")!.Value.AsArray());
        Assert.Equal(("proj-implementor", expected), (row.Member("name")!.Value.AsString(), Shown(row)));
    }

    /// <summary>The roster row: add and edit store the trimmed text, edit with empty text removes it, and text that breaks the rule is refused with the file untouched (negative).</summary>
    [Fact]
    public void AddAndEditSetTheRosterRowsDisplayNameAndBadTextLeavesTheFileAlone()
    {
        ArrangeNamedRoster(null);
        var file = Path.Combine(_sandbox.Home, ".claude", "ah2", "agent-hierarchy.json");
        JsonValue Rows() => JsonText.Parse(File.ReadAllText(file)).Member("roster")!.Value.Member("members")!.Value;

        var (add, addOut, addErr) = Roster("add", "--role", "reviewer", "--model", "sonnet", "--display-name", " Grace ", "--level", "global", "--allow-roster-edit", "--cwd", _namedTree);
        Assert.True(add == 0, addOut + addErr);
        var reviewer = Rows().AsArray().Single(m => m.Member("role")!.Value.AsString() == "reviewer");
        Assert.Equal("Grace", Shown(reviewer));
        var member = JsonText.Parse(addOut).Member("member")!.Value.Member("name")!.Value.AsString();

        var before = File.ReadAllText(file);
        var (bad, _, badErr) = Roster("edit", "--member", member, "--display-name", "a\nb", "--level", "global", "--allow-roster-edit", "--cwd", _namedTree);
        var (badAdd, _, badAddErr) = Roster("add", "--role", "architect", "--model", "opus", "--display-name", new string('x', 61), "--level", "global", "--allow-roster-edit", "--cwd", _namedTree);
        Assert.Equal((2, 2), (bad, badAdd));
        Assert.Contains("control character or a line break", badErr, StringComparison.Ordinal);
        Assert.Contains("61 characters; at most 60", badAddErr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(file));

        var (edit, _, editErr) = Roster("edit", "--member", member, "--display-name", "Hopper", "--level", "global", "--allow-roster-edit", "--cwd", _namedTree);
        Assert.True(edit == 0, editErr);
        Assert.Equal("Hopper", Shown(Rows().AsArray().Single(m => m.Member("role")!.Value.AsString() == "reviewer")));

        var (clear, _, clearErr) = Roster("edit", "--member", member, "--display-name", "", "--level", "global", "--allow-roster-edit", "--cwd", _namedTree);
        Assert.True(clear == 0, clearErr);
        Assert.Null(Rows().AsArray().Single(m => m.Member("role")!.Value.AsString() == "reviewer").Member("display_name"));
    }
}
