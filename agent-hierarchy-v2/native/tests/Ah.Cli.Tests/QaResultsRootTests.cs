using Ah.Cli.Composition;

namespace Ah.Cli.Tests;

/// <summary>Which <c>AH_RESULTS_DIR</c> the daemon reads stored QA results from: a test sandbox under either spelling of the temp directory, else the default root.</summary>
public sealed class QaResultsRootTests
{
    private const string Root = "/home/u/.claude/ah2/qa-results";

    private static string Resolve(string? configured) => DaemonServices.QaResultsRoot("/home/u", configured, p => p);

    [Theory]
    [InlineData("/tmp/ahprobe.Ab12Cd/results")]
    [InlineData("/private/tmp/ahprobe.Ab12Cd/results")]
    [InlineData("/tmp/ahprobe.Ab12Cd")]
    [InlineData(Root + "/sub")]
    public void ASandboxOrTheDefaultRootIsKept(string configured) => Assert.Equal(configured, Resolve(configured));

    [Theory]
    [InlineData("/tmp/ahprobe./results")]
    [InlineData("/tmp/ahprobeAb12Cd/results")]
    [InlineData("/var/tmp/ahprobe.Ab12Cd/results")]
    [InlineData("/private/tmp/ahprobe.a-b/x")]
    [InlineData("/tmp/other.Ab12Cd/results")]
    [InlineData(null)]
    public void AnythingElseFallsBackToTheDefaultRoot(string? configured) => Assert.Equal(Root, Resolve(configured));
}
