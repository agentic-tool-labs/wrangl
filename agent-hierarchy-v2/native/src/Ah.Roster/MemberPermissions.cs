using Ah.Core.Json;

namespace Ah.Roster;

/// <summary>
/// What the launch-only permission rules of one member are generated from. Everything comes from the member's own row and its team,
/// never from a command or a hook payload.
/// </summary>
/// <param name="Member">The member's name.</param>
/// <param name="RoleClass">The class of the member's role (a name from the role classes).</param>
/// <param name="RoleName">The member's role, or null.</param>
/// <param name="WorkRoot">The absolute directory the member works in: its worktree, or the main checkout.</param>
/// <param name="MainCheckout">The absolute main checkout the work root belongs to.</param>
/// <param name="AhPath">The absolute path of <c>ah</c> that member directives print.</param>
/// <param name="PluginRoot">The plugin root; its <c>bin/ah</c> is allowed too.</param>
/// <param name="MemberTmp">The member's <c>TMPDIR</c>, or null.</param>
/// <param name="UserAllow">The allow rules of the user's and project's settings files, merged in last.</param>
/// <param name="UserSettingsProblems">Settings files that could not be read or parsed, for <c>permissions show</c>.</param>
/// <param name="Lane">The lane git binding of a sub-orchestrator, or null (every other member).</param>
/// <param name="LaneCause">
/// ah2-1227 F1: for a sub-orchestrator, why <paramref name="Lane"/> is null (<c>team-unread</c>, <c>no-stream-row</c>, <c>no-branch</c>,
/// <c>tree-mismatch</c>), or, when bound, why push is not allowed (<c>local-only-unknown</c>, <c>local-only</c>, <c>release-invalid</c>,
/// <c>branch-protected</c>); null otherwise.
/// </param>
public sealed record MemberPermissionsRequest(
    string Member,
    string RoleClass,
    string? RoleName,
    string WorkRoot,
    string MainCheckout,
    string AhPath,
    string PluginRoot,
    string? MemberTmp,
    IReadOnlyList<string>? UserAllow = null,
    IReadOnlyList<string>? UserSettingsProblems = null,
    LaneGitBinding? Lane = null,
    string? LaneCause = null);

/// <summary>What a sub-orchestrator's exact lane git rules are rendered from (ah2-1177).</summary>
/// <param name="Tree">The lane work tree, absolute: the sub-orchestrator's launch tree.</param>
/// <param name="Tmp">The sub-orchestrator's <c>TMPDIR</c>, or null.</param>
/// <param name="Branch">The recorded lane branch (<c>streams.&lt;ws&gt;.branch</c>).</param>
/// <param name="Base">The lane's recorded base, or null.</param>
/// <param name="PushAllowed">False when the branch is the base, the default or a release branch, or the run is local-only.</param>
/// <param name="LocalOnly">Whether the run is local-only.</param>
public sealed record LaneGitBinding(string Tree, string? Tmp, string Branch, string? Base, bool PushAllowed, bool LocalOnly);

/// <summary>The branch facts a lane binding is checked against (ah2-1177 Amendment 3). An unknown fact never adds a rule.</summary>
/// <param name="ReleaseBranch">Golden's local branch name, or null when golden is unresolved.</param>
/// <param name="ReleaseInvalid">Whether <c>ah.releaseRef</c> is set but names no commit.</param>
/// <param name="LocalOnly">Whether the run is local-only; null when the rules could not be read.</param>
public sealed record LaneFacts(string? ReleaseBranch, bool ReleaseInvalid, bool? LocalOnly);

/// <summary>The rules generated for one member.</summary>
/// <param name="Permissions">The <c>permissions</c> object of the launch settings: <c>allow</c> only.</param>
/// <param name="Notes">Things <c>permissions show</c> tells the user, such as a settings file that could not be read.</param>
/// <param name="LaneRules">For a sub-orchestrator, which lane rule groups were emitted and why any is missing; null for every other member.</param>
public sealed record MemberPermissionsResult(JsonObject Permissions, IReadOnlyList<string> Notes, LaneRuleGroups? LaneRules = null);

/// <summary>ah2-1227 F1: which lane git rule groups a sub-orchestrator's rules hold, and the first reason one is missing.</summary>
/// <param name="Commit">The <c>add -A</c> and <c>commit -F</c> lines.</param>
/// <param name="Push">The push lines.</param>
/// <param name="Rebase">The rebase lines.</param>
/// <param name="Cause">The first cause that applies, as a stable code, or <c>none</c>.</param>
public sealed record LaneRuleGroups(bool Commit, bool Push, bool Rebase, string Cause);

/// <summary>The rule that would allow one command, or the reason there is none.</summary>
public sealed record MemberRuleAnswer(string? Rule, string? Why);
