using System.Globalization;
using System.Text;
using Ah.Core.Json;
using Ah.Hooks.Activity;
using Ah.Hooks.Lifecycle;
using Ah.Hooks.Plumbing;

namespace Ah.Hooks.Tests;

/// <summary>The Stop rule for a member that owns an open background job and no waiter.</summary>
public sealed class StopMemberLivenessTests
{
    private static GateContext Ctx(HooksHostTests.Rig rig, string phase, string? command = null)
    {
        var evt = new JsonObject { ["hook_event_name"] = phase, ["session_id"] = "s-a", ["cwd"] = rig.Sandbox.Root + "/proj" };
        if (command is not null)
        {
            evt["tool_name"] = "Bash";
            evt["tool_use_id"] = "toolu_bg";
            evt["tool_input"] = new JsonObject { ["command"] = command, ["run_in_background"] = true };
        }

        var services = rig.Services with { Advisory = StopOrchestratorLivenessTests.Advisory(rig, []) };
        return new GateContext(services, JsonText.Parse(Encoding.UTF8.GetBytes(JsonText.Stringify(evt, 0))), phase == "Stop" ? "stop-member-liveness" : "job-track");
    }

    // ah2-1428: the deputy-chief's chained wait is a job, yet it is never nudged; an implementor in the same state still is.
    [Theory]
    [InlineData("deputy-chief", false)]
    [InlineData("implementor", true)]
    public void ADeputyChiefsBackgroundWaitIsSilentAndAnImplementorsIsNudged(string role, bool nudged)
    {
        var rig = new HooksHostTests.Rig(new Dictionary<string, string> { ["HERDR_PANE_ID"] = "p1" });
        AutoTrackTests.WriteTeam(rig, new JsonObject
        {
            ["orchestrator"] = new JsonObject { ["session_id"] = "orch" },
            ["members"] = new JsonArray { new JsonObject { ["name"] = "tm-" + role, ["role"] = role, ["transport_id"] = "p1" } },
        });
        rig.Writer.Executing = rig.Services.Hierarchy.StateDomains.Where(d => d.Name == "jobs").ToList();
        var run = Path.Combine(rig.Services.Environment.AhHome, "run");
        _ = Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "ahd.json"), $"{{\"pid\":{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}}}");
        _ = JobTrack.Run(Ctx(rig, "PreToolUse", "sleep 300; ah roster wake"));

        var outcome = StopMemberLiveness.Run(Ctx(rig, "Stop"));

        Assert.Equal(nudged, outcome != HookEmit.Silent);
        Assert.Equal(nudged, rig.Writer.Arguments.Any(a => a.Contains("member-job-nudge", StringComparison.Ordinal)));
    }
}
