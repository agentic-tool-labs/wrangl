namespace Ah.Cli.Tests;

/// <summary><c>roster approve &lt;member&gt; &lt;rule&gt;</c>: one soft-gate approve row for a member of a team, nothing for a stranger.</summary>
public sealed partial class RosterTeamVerbTests
{
    [Fact]
    public void ApproveAppendsOneApproveRowForATeamMember()
    {
        WriteTeam("proj", LiveTeamJson("tmux", OneImplementor));

        var (code, stdout, _) = Roster("approve", Impl, "worktree");

        Assert.Equal(0, code);
        Assert.Contains("\"approved\"", stdout, StringComparison.Ordinal);
        Assert.Contains("with no time limit, until that call is made", stdout, StringComparison.Ordinal);
        var row = Assert.Single(Ah.TestKit.TestGates.Text(_sandbox.AhHome, Hierarchy).Split('\n'), l => l.Contains("\"outcome\":\"approve\"", StringComparison.Ordinal));
        Assert.Contains($"\"member\":\"{Impl}\"", row, StringComparison.Ordinal);
        Assert.Contains("\"rule\":\"worktree\"", row, StringComparison.Ordinal);
    }

    /// <summary>
    /// ah2-881 A3 and Amendment 1 A3a: <c>--cwd</c> is checkout proj, the member is recorded in tree treeb. The row lands under treeb's
    /// hierarchy dir, and under proj's too: a member that moved to proj since it was recorded bounces there, and its gate reads proj's
    /// rows. The output names the recorded dir and lists both. Negatives: recorded in proj itself, a root that no longer exists, and
    /// no root at all give exactly one row, under proj.
    /// </summary>
    [Theory]
    [InlineData("treeb", "treeb", true)]
    [InlineData("proj", "proj", false)]
    [InlineData("gone", "proj", false)]
    [InlineData(null, "proj", false)]
    public void ApproveRecordsUnderTheHierarchyDirOfTheMembersOwnTreeAndSaysWhere(string? rootedIn, string landsIn, bool alsoUnderCwd)
    {
        // no hierarchy-dir override: each checkout derives its own
        _extraEnv["WRANGL_HIERARCHY_DIR"] = string.Empty;
        var treeB = Path.Combine(_sandbox.Root, "treeb");
        foreach (var checkout in new[] { Project, treeB })
        {
            Directory.CreateDirectory(Path.Combine(checkout, ".git"));
            Directory.CreateDirectory(Path.Combine(checkout, ".claude", "ah2"));
        }

        var root = rootedIn is null ? string.Empty : $",\"expected_root\":\"{Path.Combine(_sandbox.Root, rootedIn)}\"";
        var team = LiveTeamJson("tmux", $"{{\"role\":\"implementor\",\"name\":\"{Impl}\",\"route\":\"peer\",\"transport_id\":\"%1\",\"model\":\"sonnet\"{root}}}")
            .Replace($",\"expected_root\":\"{Project}\",\"roster\"", ",\"roster\"", StringComparison.Ordinal);
        _sandbox.PlantTeam(Path.Combine(Project, ".claude", "ah2", "teams", "proj.json"), team);

        var (code, stdout, stderr) = Roster("approve", Impl, "worktree", "--cwd", Project);

        Assert.True(code == 0, stderr);
        var into = Path.Combine(_sandbox.Root, landsIn, ".claude", "ah2");
        var other = Path.Combine(_sandbox.Root, landsIn == "proj" ? "treeb" : "proj", ".claude", "ah2");
        static int Approvals(string text) => text.Split('\n').Count(l => l.Contains("\"outcome\":\"approve\"", StringComparison.Ordinal));
        var output = Ah.Core.Json.JsonText.Parse(stdout);
        Assert.Equal(into, output.Member("dir")?.NonEmptyText);
        Assert.Equal(alsoUnderCwd ? [into, other] : [into], output.Member("dirs")!.Value.AsArray().Select(d => d.AsString()).ToArray());
        Assert.Equal(1, Approvals(Ah.TestKit.TestGates.Text(_sandbox.AhHome, into)));
        // A3a: the row the member's gate reads in the --cwd tree (proj), when that is not the recorded one
        Assert.Equal(alsoUnderCwd ? 1 : 0, Approvals(Ah.TestKit.TestGates.Text(_sandbox.AhHome, other)));
        // ah2-910: two rows name each other in `twin`; a single row carries none
        Assert.Equal(alsoUnderCwd, Ah.TestKit.TestGates.Text(_sandbox.AhHome, into).Contains($"\"twin\":\"{other}\"", StringComparison.Ordinal));
        Assert.Equal(alsoUnderCwd, Ah.TestKit.TestGates.Text(_sandbox.AhHome, other).Contains($"\"twin\":\"{into}\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ApproveRefusesAMemberOfNoTeamAndWritesNothing()
    {
        WriteTeam("proj", LiveTeamJson("tmux", OneImplementor));

        var (code, _, _) = Roster("approve", "nobody", "worktree");

        Assert.Equal(2, code);
        Assert.DoesNotContain("approve", Ah.TestKit.TestGates.Text(_sandbox.AhHome, Hierarchy), StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeApproveRefusesARuleNoGateConsultsAndWritesNothing()
    {
        WriteTeam("proj", LiveTeamJson("tmux", OneImplementor));

        var (code, _, stderr) = Roster("approve", Impl, "self-care");

        Assert.Equal(1, code);
        Assert.Contains("worktree", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("approve", Ah.TestKit.TestGates.Text(_sandbox.AhHome, Hierarchy), StringComparison.Ordinal);
    }
}
