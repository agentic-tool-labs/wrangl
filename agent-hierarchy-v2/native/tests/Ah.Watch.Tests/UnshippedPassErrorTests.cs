using Ah.Abstractions;
using Ah.Core.Json;

namespace Ah.Watch.Tests;

/// <summary>ah2-1208 review: a failed unshipped pass is journalled, never thrown into the sweep or the housekeeping plan that ran it.</summary>
public sealed class UnshippedPassErrorTests
{
    private sealed class Runner(Func<ProcessResult> run) : IProcessRunner
    {
        public ProcessResult Run(ProcessRequest request) => run();
    }

    private static List<JsonObject> PassWith(Func<ProcessResult> git)
    {
        var host = new UnshippedFakeHost(new Runner(git));
        string? text = null;
        var episodes = WatchModule.CreateAlarmEpisodes(() => text, t => text = t, () => DateTimeOffset.UtcNow);
        WatchModule.CheckUnshipped(host, episodes, () => DateTimeOffset.UtcNow, [new StallTeam("tm", "/nowhere/.claude/ah2", "/nowhere", "orchestrator@tm", "sess")]);
        return host.Journalled;
    }

    [Fact]
    public void AThrowingPassIsJournalledAndNegativeAGitFailureIsNot()
    {
        var thrown = PassWith(static () => throw new InvalidOperationException("boom"));
        Assert.Equal("unshipped-error", Assert.Single(thrown).Get("kind")!.Value.AsString());

        Assert.Empty(PassWith(static () => new ProcessResult(128, null, false, false, default, "fatal: not a git repository"u8.ToArray())));
    }
}
