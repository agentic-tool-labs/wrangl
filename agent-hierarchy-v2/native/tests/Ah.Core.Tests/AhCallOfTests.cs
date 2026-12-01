namespace Ah.Core.Tests;

/// <summary>lane-spawn A1.1/A1.5: the label of the ah call a recorded command holds.</summary>
public sealed class AhCallOfTests
{
    [Theory]
    [InlineData("cd /wt; ah roster spawn-ad-hoc architect", "roster", "spawn-ad-hoc", false)]
    [InlineData("/abs/bin/ah roster status --cwd /wt", "roster", "status", true)]
    [InlineData("ah work record x", "work", null, false)]
    [InlineData("git status; ah msg send a@t", "msg", "send", false)]
    [InlineData("/abs/bin/ah msg fill --body-file - <<EOF\nx\nEOF", "msg", "fill", false)]
    public void TheFirstAhCallIsRead(string command, string group, string? verb, bool canonical) =>
        Assert.Equal(new Shell.AhCallReading(group, verb, canonical), CoreModule.AhCallOf(command));

    [Theory]
    [InlineData("rm -rf x")]
    [InlineData("cd /wt")]
    [InlineData("")]
    [InlineData("echo 'unterminated")]
    [InlineData("bash ship.sh")]
    [InlineData("/usr/bin/yah roster status")]
    [InlineData("ahd status")]
    public void NegativeACommandWithoutAnAhCallReadsNull(string command) => Assert.Null(CoreModule.AhCallOf(command));
}
