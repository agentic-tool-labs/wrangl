using System.Text;
using Ah.Core.Json;

namespace Ah.Hooks.Tests;

/// <summary>The housekeeping due line (spec housekeeping P5): once per episode, Orchestrator sessions only, nothing from a file that does not read.</summary>
public sealed class HousekeepingDueLineTests
{
    private const string Line = "ah: housekeeping due (";

    private sealed class NoTeamIntent : Ah.Config.ITeamIntent
    {
        public IReadOnlyList<string> Phrases() => [];

        public string? MatchedPhrase(string prompt) => null;
    }

    private readonly HooksHostTests.Rig _rig = new();

    private string Cwd => _rig.Sandbox.Root + "/proj";

    private string DueFile => Path.Combine(_rig.Services.Roster.TeamHome(_rig.Services.Config.HierarchyDir(Cwd)), "housekeeping-due.json");

    public HousekeepingDueLineTests() =>
        _rig.Writer.Executing = [.. _rig.Services.Hierarchy.StateDomains.Where(d => d.Name == "peer-records")];

    private void Due(string text)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(DueFile)!);
        File.WriteAllText(DueFile, text);
    }

    private static string DueSince(long since) =>
        "{\"due_since\":" + since + ",\"worktrees\":[{\"repo\":\"/r\",\"would_remove\":3,\"plan_at\":" + since + ",\"due_since\":" + since + "}],"
        + "\"scratch\":{\"would_remove\":2,\"bytes\":3221225472,\"plan_at\":" + since + ",\"due_since\":" + since + "},\"errors\":[]}";

    private string Prompt(string session, string? agentType = null)
    {
        var services = _rig.Services with { Advisory = StopOrchestratorLivenessTests.Advisory(_rig, []) with { TeamIntent = new NoTeamIntent() } };
        var e = new JsonObject { ["hook_event_name"] = "UserPromptSubmit", ["session_id"] = session, ["cwd"] = Cwd, ["prompt"] = "go" };
        if (agentType is not null)
        {
            e["agent_type"] = agentType;
        }

        return Encoding.UTF8.GetString(_rig.Run("userpromptsubmit-peer-tracking", JsonText.Stringify(e, 0), services: () => services).Stdout.Span);
    }

    [Fact]
    public void TheLineIsSaidOncePerEpisodeAndAgainForANewOne()
    {
        Due(DueSince(1000));
        var first = Prompt("orch-1");
        Assert.Contains("ah: housekeeping due (3 work trees in 1 repos, 2 scratch dirs, 3.0 GB). Dispatch housekeeper (Agent, subagent_type wrangl:housekeeper)", first, StringComparison.Ordinal);
        Assert.DoesNotContain("done streams", first, StringComparison.Ordinal); // a part whose count is 0 is left out
        Assert.DoesNotContain(Line, Prompt("orch-1"), StringComparison.Ordinal); // same episode
        Due(DueSince(2000));
        Assert.Contains(Line, Prompt("orch-1"), StringComparison.Ordinal); // a new due_since is a new episode
    }

    [Fact]
    public void OnlyStreamsDueNamesOnlyTheStreams()
    {
        Due("{\"due_since\":5,\"streams\":[{\"repo\":\"/r\",\"stream\":\"s1\",\"plan_at\":5}],\"streams_due_since\":5,\"worktrees\":[{\"repo\":\"/r\",\"would_remove\":0,\"plan_at\":5,\"due_since\":null}],\"errors\":[]}");
        Assert.Contains("ah: housekeeping due (1 done streams). Dispatch housekeeper", Prompt("orch-3"), StringComparison.Ordinal);
    }

    [Fact]
    public void AllThreeDueNamesAllThreeInOrder()
    {
        Due("{\"due_since\":5,\"streams\":[{\"repo\":\"/r\",\"stream\":\"s1\",\"plan_at\":5},{\"repo\":\"/r\",\"stream\":\"s2\",\"plan_at\":5}],\"streams_due_since\":5,"
            + "\"worktrees\":[{\"repo\":\"/r\",\"would_remove\":3,\"plan_at\":5,\"due_since\":5}],\"scratch\":{\"would_remove\":4,\"bytes\":10485760,\"plan_at\":5,\"due_since\":5},\"errors\":[]}");
        Assert.Contains("ah: housekeeping due (2 done streams, 3 work trees in 1 repos, 4 scratch dirs, 10 MB). Dispatch housekeeper", Prompt("orch-4"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{not json")]
    [InlineData("{\"due_since\":null,\"worktrees\":[]}")]
    [InlineData("{\"due_since\":5,\"worktrees\":[{\"repo\":\"/r\",\"would_remove\":0,\"plan_at\":5,\"due_since\":5}],\"streams\":[]}")] // every count 0
    public void AMissingCorruptOrNotDueFileSaysNothingAndTheHookSucceeds(string? text)
    {
        if (text is not null)
        {
            Due(text);
        }

        Assert.DoesNotContain(Line, Prompt("orch-2"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("wrangl:implementor")]
    [InlineData("wrangl:reviewer")]
    public void AMemberSessionNeverGetsTheLine(string agentType)
    {
        Due(DueSince(1000));
        Assert.DoesNotContain(Line, Prompt("member-1", agentType), StringComparison.Ordinal);
    }
}
