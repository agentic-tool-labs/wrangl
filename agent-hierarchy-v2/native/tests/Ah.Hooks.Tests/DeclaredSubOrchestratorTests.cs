using System.Text;
using Ah.Core.Json;
using Ah.Hooks.Gates;
using Ah.Hooks.Plumbing;

namespace Ah.Hooks.Tests;

/// <summary>ah2-780: a persisted deputy-chief role is no sub-orchestrator to the hooks (MemoryRecall, ActivityRecorder, StopOrchestratorLiveness, SessionRules); a sub-orchestrator still is.</summary>
public sealed class DeclaredSubOrchestratorTests
{
    [Theory]
    [InlineData("deputy-chief", false)]
    [InlineData("sub-orchestrator", true)]
    public void APersistedDeputyIsNoSubOrchestratorAndASubOrchestratorStillIs(string role, bool expected)
    {
        var rig = new HooksHostTests.Rig();
        Ah.TestKit.TestHomeDocs.Put(rig.Sandbox.Root + "/ah", Ah.TestKit.TestHomeDocs.SessionRoles, $"{{\"version\":1,\"sessions\":{{\"s1\":{{\"role\":\"{role}\"}}}}}}");
        var e = new JsonObject { ["hook_event_name"] = "SessionStart", ["session_id"] = "s1", ["cwd"] = rig.Sandbox.Root + "/proj" };

        var c = new GateContext(rig.Services, JsonText.Parse(Encoding.UTF8.GetBytes(JsonText.Stringify(e, 0))), "x");

        Assert.Equal(expected, DeclaredSubOrchestrator.Is(c));
    }
}
