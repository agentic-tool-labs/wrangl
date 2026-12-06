using Ah.Abstractions;
using Ah.Config;
using Ah.Core.Json;

namespace Ah.Roster;

/// <summary>Builds a <see cref="MemberPermissionsRequest"/> from a member's own row and the files that describe its checkout.</summary>
internal static class MemberPermissionsInputs
{
    /// <summary>
    /// The request for <paramref name="member"/>. <paramref name="workRoot"/> is the member's own work root, never a path from a command.
    /// The settings files read for the user's allow rules are the project's local and shared settings under <paramref name="launchCwd"/> and the
    /// user's; a file that cannot be read or parsed counts as no rules and is named in the request's problems.
    /// </summary>
    internal static MemberPermissionsRequest Build(
        IFileReader files,
        string home,
        string launchCwd,
        string mainCheckout,
        string pluginRoot,
        string ahPath,
        string member,
        string role,
        string workRoot,
        string? memberTmp,
        JsonValue? team = null,
        LaneFacts? facts = null,
        (string Stream, string Member)? plannedLane = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        var roleClass = ConfigModule.BuiltinRoleClass(role) ?? throw new InvalidOperationException($"role {role} has no built-in class");
        var allow = new List<string>();
        var problems = new List<string>();
        foreach (var path in new[]
        {
            launchCwd.TrimEnd('/') + "/.claude/settings.local.json",
            launchCwd.TrimEnd('/') + "/.claude/settings.json",
            home.TrimEnd('/') + "/.claude/settings.json",
        })
        {
            try
            {
                if (files.Exists(path))
                {
                    allow.AddRange(TextsOf(JsonText.Parse(files.ReadText(path)).Member("permissions")?.Member("allow")));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonParseException or InvalidOperationException)
            {
                problems.Add($"{path}: {e.Message}");
            }
        }

        var (lane, laneCause) = LaneOf(files, team, member, role, launchCwd, memberTmp, facts, plannedLane);
        return new MemberPermissionsRequest(
            member, roleClass, role, workRoot, mainCheckout, ahPath, pluginRoot, memberTmp, allow, problems, lane, laneCause);
    }

    /// <summary>
    /// ah2-1177: the lane binding of a sub-orchestrator that <paramref name="team"/>'s <c>streams.&lt;ws&gt;.sub_orchestrator</c> names,
    /// or null. Push is allowed only on known facts: a known non-local-only run, a valid or unresolved golden, and a branch that is not
    /// the base, <c>main</c>, <c>master</c> or golden's branch. ah2-1237: a row whose <c>sub_orchestrator</c> is absent or null also
    /// binds when <paramref name="plannedLane"/> names its stream and this member (a first spawn, planned before its row is written).
    /// ah2-1227 F1: with it, for a sub-orchestrator, the reason it binds nothing or, when bound, the reason push is not allowed.
    /// </summary>
    internal static (LaneGitBinding? Lane, string? Cause) LaneOf(IFileReader files, JsonValue? team, string member, string role, string tree, string? tmp, LaneFacts? facts, (string Stream, string Member)? plannedLane = null)
    {
        if (role != "sub-orchestrator")
        {
            return (null, null);
        }

        if (team is not { IsMap: true } record)
        {
            return (null, "team-unread");
        }

        if (record.Member("streams") is not { IsMap: true } streams)
        {
            return (null, "no-stream-row");
        }

        string? cause = null;
        foreach (var key in streams.AsObject().Keys)
        {
            if (streams.Member(key) is not { } row || !Leads(row.Member("sub_orchestrator"), key))
            {
                continue;
            }

            if (row.Member("branch") is not { IsText: true } b || b.AsString() is not { Length: > 0 } branch)
            {
                cause = "no-branch";
                continue;
            }

            // A4.2: a recorded work tree must be the launch tree, by canonical path; one that cannot be resolved binds nothing
            if (row.Member("worktree") is { IsText: true } w && w.AsString().Length > 0
                && (Ah.Core.Text.CanonicalPath.Resolve(files, w.AsString()) is not { } recorded
                    || Ah.Core.Text.CanonicalPath.Resolve(files, tree) is not { } launched
                    || recorded.TrimEnd('/') != launched.TrimEnd('/')))
            {
                return (null, "tree-mismatch");
            }

            var laneBase = LaneRecord.Base(record, key);
            var push = facts is { ReleaseInvalid: false, LocalOnly: false }
                && branch != laneBase && branch is not ("main" or "master") && branch != facts.ReleaseBranch;
            var pushCause = push ? null
                : facts?.LocalOnly is not { } localOnly ? "local-only-unknown"
                : localOnly ? "local-only"
                : facts.ReleaseInvalid ? "release-invalid"
                : "branch-protected";
            return (new LaneGitBinding(tree, tmp, branch, laneBase, push, facts?.LocalOnly == true), pushCause);
        }

        return (null, cause ?? "no-stream-row");

        bool Leads(JsonValue? so, string stream) =>
            so is { IsText: true } named ? named.AsString() == member
            : (so is null || so.Value.IsNull) && plannedLane is { } planned && planned.Stream == stream && planned.Member == member;
    }

    /// <summary>The managed-settings paths whose presence alone makes the compound-allow gate silent (S6.8 G4.2).</summary>
    internal static readonly string[] ManagedSettingsPaths =
    [
        "/Library/Application Support/ClaudeCode/managed-settings.json",
        "/Library/Application Support/ClaudeCode/managed-settings.d",
        "/etc/claude-code/managed-settings.json",
        "/etc/claude-code/managed-settings.d",
    ];

    /// <summary>
    /// The one reader of a settings file's <c>permissions.deny</c>, <c>permissions.ask</c>, <c>sandbox.enabled</c> and
    /// <c>sandbox.excludedCommands</c>. A file that is missing reads as no rules; one that cannot be read or parsed carries its error.
    /// </summary>
    internal static SettingsScope ReadScope(IFileReader files, string path)
    {
        try
        {
            if (!files.Exists(path))
            {
                return new SettingsScope(path, false, null, null, [], [], []);
            }

            var doc = JsonText.Parse(files.ReadText(path));
            bool? sandbox = doc.Member("sandbox")?.Member("enabled") is { IsBool: true } on ? on.AsBool() : null;
            return new SettingsScope(
                path, true, null, sandbox, TextsOf(doc.Member("permissions")?.Member("deny")), TextsOf(doc.Member("permissions")?.Member("ask")), TextsOf(doc.Member("sandbox")?.Member("excludedCommands")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonParseException or InvalidOperationException)
        {
            return new SettingsScope(path, true, e.Message, null, [], [], []);
        }
    }

    private static IReadOnlyList<string> TextsOf(JsonValue? array) =>
        array is { IsArray: true } a ? [.. a.AsArray().Where(r => r.IsText).Select(r => r.AsString())] : [];

    /// <summary>
    /// The scopes that merge into a member session's settings (the launch file, the work tree's shared and local settings, the user's), read
    /// by <see cref="ReadScope"/>, and whether any managed-settings path exists.
    /// </summary>
    internal static SessionSettings ReadSession(IFileReader files, string home, string launchFile, string workRoot)
    {
        var root = workRoot.TrimEnd('/');
        return new SessionSettings(
            [
                ReadScope(files, launchFile),
                ReadScope(files, root + "/.claude/settings.json"),
                ReadScope(files, root + "/.claude/settings.local.json"),
                ReadScope(files, home.TrimEnd('/') + "/.claude/settings.json"),
            ],
            ManagedSettingsPaths.Any(files.Exists));
    }
}
