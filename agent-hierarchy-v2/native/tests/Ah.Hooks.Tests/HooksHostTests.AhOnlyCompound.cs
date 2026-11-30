namespace Ah.Hooks.Tests;

/// <summary>lane-spawn slice 1: the ah-cli unit allows a bare <c>ah</c> (R1) and an ah-only compound (R2); every neighbour stays silent.</summary>
public sealed partial class HooksHostTests
{
    /// <summary>A rig whose PATH is <paramref name="path"/> with <c>{root}</c> and <c>{other}</c> filled in; both roots' <c>bin/ah</c> are executable.</summary>
    private static (Rig Rig, string Root) AhPathRig(string path)
    {
        var root = MakePluginRoot();
        var other = MakePluginRoot();
        foreach (var r in new[] { root, other })
        {
            File.SetUnixFileMode($"{r}/bin/ah", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var env = new Dictionary<string, string> { ["AH_TEST"] = "0", ["PATH"] = path.Replace("{root}", root, StringComparison.Ordinal).Replace("{other}", other, StringComparison.Ordinal) };
        return (new Rig(env, root), root);
    }

    [Theory]
    [InlineData("{root}/bin/ah roster spawn-ad-hoc architect --cwd /wt", "{root}/bin", "allow")]
    [InlineData("ah roster spawn-ad-hoc architect --cwd /wt", "/usr/bin:{root}/bin", "allow")]
    [InlineData("cd /wt; ah roster stream-report --stream s | tail -5; ah roster spawn-ad-hoc architect", "{root}/bin", "allow")]
    [InlineData("cd /not/there; ah roster status", "{root}/bin", "allow")]
    [InlineData("ah roster a; ah roster b", "{root}/bin", "allow")]
    [InlineData("ah msg x && ah msg y 2>&1 | grep -in word", "{root}/bin", "allow")]
    [InlineData("{root}/bin/ah roster x | grep -i word", "{root}/bin", "allow")]
    [InlineData("{root}/bin/ah roster x | tail -5", "{root}/bin:.", "silent")]
    [InlineData("{root}/bin/ah roster x | wc -l", "{root}/bin::/usr/bin", "silent")]
    [InlineData("ah roster spawn-ad-hoc architect", "{other}/bin:{root}/bin", "silent")]
    [InlineData("ah roster status", ".:{root}/bin", "silent")]
    [InlineData("ah roster status", ":{root}/bin", "silent")]
    [InlineData("cd /wt; ah roster x; rm -rf y", "{root}/bin", "silent")]
    [InlineData("ah roster x | sh", "{root}/bin", "silent")]
    [InlineData("ah roster x | tail -5 f", "{root}/bin", "silent")]
    [InlineData("ah roster x | grep -r x .", "{root}/bin", "silent")]
    [InlineData("ah roster x | grep -i *", "{root}/bin", "silent")]
    [InlineData("ah roster x | grep -i {a,/etc/hosts}", "{root}/bin", "silent")]
    [InlineData("ah work record x; ah roster y", "{root}/bin", "silent")]
    [InlineData("cd /wt; cd /other; ah roster x", "{root}/bin", "silent")]
    [InlineData("ah roster x; cd /wt", "{root}/bin", "silent")]
    [InlineData("FOO=1 ah roster x", "{root}/bin", "silent")]
    [InlineData("ah roster x > out.txt", "{root}/bin", "silent")]
    public void TheAhCliUnitAllowsOnlyAhCallsInTheirNonCanonicalForms(string command, string path, string expected)
    {
        var (rig, root) = AhPathRig(path);

        var outcome = rig.Run("pretooluse-ah-cli", BashAs("wrangl:sub-orchestrator", command.Replace("{root}", root, StringComparison.Ordinal)));

        Assert.Equal(expected, DecisionOf(outcome) ?? "silent");
        if (expected == "allow")
        {
            Assert.DoesNotContain("updatedInput", System.Text.Encoding.UTF8.GetString(outcome.Stdout.Span), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ACdThenMsgSendWritesTheSameDispatchRowAsTheSingleCall()
    {
        var (rig, root) = AhPathRig("{root}/bin");
        var path = Brief(rig);

        Assert.Equal("allow", DecisionOf(rig.Run("pretooluse-ah-cli", BashAs(string.Empty, $"{root}/bin/ah msg send m@team --ref {path}"))));
        Assert.Equal("allow", DecisionOf(rig.Run("pretooluse-ah-cli", BashAs(string.Empty, $"cd {BriefDir(rig)} && {root}/bin/ah msg send m@team --ref {Path.GetFileName(path)}"))));

        var rows = DispatchRowsWritten(rig);
        Assert.Equal(2, rows.Count);
        foreach (var key in new[] { "request_id", "path", "to_addr", "to", "session_id" })
        {
            Assert.Equal(rows[0].Member(key)!.Value.AsString(), rows[1].Member(key)!.Value.AsString());
        }

        Assert.Equal(path, rows[1].Member("path")!.Value.AsString());
    }
}
