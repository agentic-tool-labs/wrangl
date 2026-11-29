using System.Text;
using Ah.Core.Json;
using Ah.Hooks.Plumbing;

namespace Ah.Hooks.Tests;

/// <summary>
/// hk-fix §3, answered by test: the PreToolUse chain lets the housekeeper, a subagent of the Orchestrator, run a stream-done re-run, a
/// checklist add and a checklist set to waiting-user.
/// </summary>
public sealed class HousekeeperSubagentTests
{
    [Theory]
    [InlineData("ah roster stream-done s1")]
    [InlineData("ah roster checklist add \"scratch over 1 GB\"")]
    [InlineData("ah roster checklist set p1 --state waiting-user --class eventually --note \"/x, 1G, idle\" --option \"Remove\" --option \"Keep\"")]
    public void TheChainLetsTheHousekeeperSubagentRunIt(string command)
    {
        var f = new OrchestrateCommandTests.Fixture();
        f.Start("startup", "s1", tweak: e => e["agent_type"] = "wrangl:orchestrator");
        var e = new JsonObject
        {
            ["hook_event_name"] = "PreToolUse",
            ["session_id"] = "s1",
            ["cwd"] = f.Rig.Sandbox.Root + "/proj",
            ["agent_id"] = "a1",
            ["agent_type"] = "wrangl:housekeeper",
            ["tool_name"] = "Bash",
            ["tool_use_id"] = "t1",
            ["tool_input"] = new JsonObject { ["command"] = command },
        };
        var services = f.Services();

        var stdout = Encoding.UTF8.GetString(f.Rig.Run(HookHost.ChainName, JsonText.Stringify(e, 0), gate: true, services: () => services).Stdout.Span);

        Assert.DoesNotContain("\"permissionDecision\":\"deny\"", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\"decision\":\"block\"", stdout, StringComparison.Ordinal);
    }
}
