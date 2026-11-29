using System.Runtime.Versioning;
using Ah.Config;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Roster.Tests;

/// <summary>The checked team listing tells a teams/ that cannot be listed from one that is absent; the plain listing is unchanged.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class TeamListingTests
{
    [Fact]
    public void ATeamsDirectoryThatCannotBeListedIsNullWhileAnAbsentOneIsEmpty()
    {
        var sandbox = UnitSandbox.Create();
        var dir = Path.Combine(sandbox.Root, ".claude", "ah2");
        Directory.CreateDirectory(dir);
        var env = new FakeEnvironment(new Dictionary<string, string> { ["HOME"] = sandbox.Home });
        var io = PlatformModule.CreateIo(null);
        IRosterCore roster = null!;
        var config = ConfigModule.CreateCore(io.Files, env, () => roster, new ProcessFacts(sandbox.Root, 1));
        roster = RosterModule.CreateCore(io.Files, env, config, io.Processes);

        Assert.Equal([], roster.ListTeamNamesChecked(dir)!);

        var teams = Directory.CreateDirectory(Path.Combine(dir, "teams")).FullName;
        File.WriteAllText(Path.Combine(teams, "tm.json"), """{"members":[]}""");
        Assert.Equal(["tm"], roster.ListTeamNamesChecked(dir)!);

        File.SetUnixFileMode(teams, UnixFileMode.None);
        try
        {
            Assert.Null(roster.ListTeamNamesChecked(dir));
            Assert.Empty(roster.ListTeamNames(dir));
        }
        finally
        {
            File.SetUnixFileMode(teams, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
