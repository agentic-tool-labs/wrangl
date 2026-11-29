using Ah.Hooks.Plumbing;

namespace Ah.Hooks.Gates;

/// <summary>
/// Whether the session declares itself a sub-orchestrator: its payload names the sub-orchestrator agent, or the role persisted for
/// its session has the orchestrate class. A declaration only ever restricts; nothing is granted by it, so a session that claims
/// it gains nothing and one that hides it is still caught by the proof the owner verbs ask for.
/// </summary>
internal static class DeclaredSubOrchestrator
{
    internal static bool Is(GateContext c)
    {
        var s = c.Services;
        if (s.Environment.LocalName(c.Input.Text("agent_type")) == "sub-orchestrator")
        {
            return true;
        }

        return c.Input.NonEmpty("session_id") is { } sessionId
            && s.Config.ReadSessionRole(sessionId) is { IsText: true } role
            && role.AsString() != "orchestrator"
            && role.AsString() != Ah.Config.ConfigModule.DeputyChiefRole
            && s.Config.RoleClass(role.AsString(), null) == "orchestrate";
    }

    /// <summary>
    /// ah2-780: whether the session is the Deputy-Chief on duty: it declares the deputy and it owns its team, which an off-duty deputy
    /// never does (RosterCore ProvesAsDeputy, or the orchestrator@ box duty moves to it). On duty a hook treats it as the chief.
    /// </summary>
    internal static bool IsDeputyOnDuty(GateContext c) => IsDeputy(c) && Ah.Hooks.Lifecycle.OrchestratorIdentity.OwnsTeam(c, c.Cwd());

    /// <summary>Whether the session declares itself the Deputy-Chief: its payload names the deputy-chief agent, or that role is persisted for its session. It only picks the directive's audience.</summary>
    internal static bool IsDeputy(GateContext c)
    {
        var s = c.Services;
        return s.Environment.LocalName(c.Input.Text("agent_type")) == "deputy-chief"
            || (c.Input.NonEmpty("session_id") is { } sessionId && s.Config.ReadSessionRole(sessionId) is { IsText: true } role && role.AsString() == "deputy-chief");
    }
}
