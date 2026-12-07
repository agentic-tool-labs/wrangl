using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Hooks.Plumbing;

namespace Ah.Hooks.Gates;

/// <summary>
/// The soft-gate rule rows: each a trigger of a few lines and its bounce through <see cref="SoftGate.Bounce"/>. A rule answers null when
/// its trigger did not fire; the first rule that fires decides. Any error is a silent pass.
/// </summary>
[HookIdentity(HookIdentityKind.RestrictOnly)]
internal static partial class SoftRules
{
    // Conduit must stay first: the unit's StaysHard (ConduitFires) assumes a soft-rules deny of a conduit call is conduit's.
    internal static readonly Func<GateContext, HookOutcome?>[] Rows = [Conduit, MsgsFiles, ReviewerWrite, SelfCare, RosterSkill, HerdrName, UltraAdvisor, Worktree, TeamCommands.FirstUse];

    public static HookOutcome Run(GateContext c)
    {
        try
        {
            foreach (var rule in Rows)
            {
                if (rule(c) is { } outcome)
                {
                    return outcome;
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            c.LogError(e);
        }

        return HookEmit.Silent;
    }

    private static string? Role(GateContext c) => c.Services.Config.ResolveHierarchyRole(c.Input).Role;

    private static bool IsMember(GateContext c) => c.Services.Config.IsMemberSession || Role(c) is not null;

    /// <summary>
    /// Whether conduit's trigger fires: one of the four user-facing tools, called by anyone but the lead. Conduit is the first rule, so
    /// a soft-rules deny of such a call is conduit's; the unit's <c>StaysHard</c>, so the chain of command is never advisory. The
    /// deputy on duty is the lead (adr-58): off duty it is a member again and is denied.
    /// </summary>
    internal static bool ConduitFires(GateContext c) =>
        c.ToolName() is "AskUserQuestion" or "ExitPlanMode" or "SendUserFile" or "PushNotification"
        && (c.Services.Config.IsSubagent(c.Input) || (IsMember(c) && !DeclaredSubOrchestrator.IsDeputyOnDuty(c)));

    private static HookOutcome? Conduit(GateContext c)
    {
        if (!ConduitFires(c))
        {
            return null;
        }

        return SoftGate.Bounce(
            c,
            "conduit",
            "You never reach the user.",
            "Send this to your parent: a `note <request id>: …` with your default, or `open_questions` in your report. Take the default and keep working. Do not retry this tool.",
            retryPasses: false,
            noGiveup: true);
    }

    /// <summary>A file tool on a path in a pool's message directory, when messages live in the store: what is there is no message, so the tool is told the command.</summary>
    private static HookOutcome? MsgsFiles(GateContext c)
    {
        if (c.ToolName() is not ("Read" or "Write" or "Edit" or "MultiEdit" or "NotebookEdit")
            || (c.ToolInput().Get("file_path") ?? c.ToolInput().Get("notebook_path")) is not { IsText: true } path
            || !InPoolMsgs(c, path.AsString()))
        {
            return null;
        }

        var id = c.Services.Hierarchy.Core.ParseMsgFilename(Path.GetFileName(path.AsString()))?.Id ?? "<id>";
        var msg = c.Services.Config.CliCommand(Ah.Config.CliTool.Msg);
        var cwd = Ah.Core.CoreModule.QuoteShellWord(c.Cwd());
        return SoftGate.Bounce(
            c,
            "msgs-files",
            "messages live in ahd, not in files.",
            $"read with `{msg} show {id} [response] --cwd {cwd}`; write with `{msg} fill --id {id} --from <role> --body-file - --cwd {cwd}`.",
            retryPasses: false,
            noGiveup: true);
    }

    /// <summary>Whether <paramref name="path"/> is directly in <c>msgs/</c> or <c>msgs/archive/</c> of a hierarchy directory: a <c>.claude/ah2</c> one, or the session's own.</summary>
    private static bool InPoolMsgs(GateContext c, string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path, c.Cwd()));
        if (dir is not null && Path.GetFileName(dir) == "archive")
        {
            dir = Path.GetDirectoryName(dir);
        }

        if (dir is null || Path.GetFileName(dir) != "msgs" || Path.GetDirectoryName(dir) is not { } pool)
        {
            return false;
        }

        return pool.EndsWith("/.claude/ah2", StringComparison.Ordinal) || pool == c.Services.Config.HierarchyDir(c.Cwd());
    }

    private static HookOutcome? ReviewerWrite(GateContext c)
    {
        if (c.ToolName() is not ("Write" or "Edit" or "MultiEdit" or "NotebookEdit")
            || (c.ToolInput().Get("file_path") ?? c.ToolInput().Get("notebook_path")) is not { IsText: true } path
            || Role(c) is not { } role)
        {
            return null;
        }

        // ah2-562: the built-in reviewer writes nothing; a custom review-class role may write where its row's `writes` globs say.
        JsonValue? writes = null;
        if (role != "reviewer")
        {
            if (c.Services.Config.IsBuiltinRole(role))
            {
                return null;
            }

            var resolved = c.Services.Config.ResolveConfig(c.Cwd());
            if (c.Services.Config.RoleClass(role, resolved) != "review")
            {
                return null;
            }

            writes = resolved?.Get("roles")?.Member(role)?.Member("writes");
            if (writes is { } w && InWriteFolders(c, path.AsString(), w))
            {
                return null;
            }
        }

        // ah2-567 V12-V14: every review-class member, the built-in reviewer included, writes inside its own scratch directory.
        var scratch = ScratchOfSession(c);
        if (scratch is not null && Ah.Core.Text.PathGuard.Within(scratch, Path.IsPathRooted(path.AsString()) ? path.AsString() : Path.Join(c.Cwd(), path.AsString())))
        {
            return null;
        }

        string[] folders = [
            .. writes is { IsArray: true } list && c.Services.Config.WritesError(list) is null ? list.AsArray().Select(g => g.AsString()) : [],
            .. scratch is null ? Array.Empty<string>() : [$"its scratch directory {scratch}"],
        ];
        return SoftGate.Bounce(
            c,
            "reviewer-write",
            $"the {(role == "reviewer" ? "Reviewer" : role)} writes only its own response{(folders.Length > 0 ? " and: " + string.Join(", ", folders) : string.Empty)}.",
            $"write your findings with `{c.Services.Config.CliCommand(Ah.Config.CliTool.Msg)} fill --id <id> --from {role} --body-file - --cwd {Ah.Core.CoreModule.QuoteShellWord(c.Cwd())}`.",
            retryPasses: false);
    }

    /// <summary>
    /// ah2-562: whether <paramref name="path"/>, made absolute against the cwd and resolved part by part (links followed, then <c>..</c>,
    /// as the kernel does; <see cref="Ah.Core.Text.PathGuard.RealPath"/> strict), lies inside the member's OWN work tree and its path
    /// relative to that tree matches a glob of <paramref name="writes"/>. The tree (V10) is <c>WRANGL_EXPECTED_ROOT</c> when set; else the
    /// checkout at or above the cwd, only when its real path is the member's recorded <c>expected_root</c>; else none. False whenever the
    /// root or the path cannot be resolved.
    /// </summary>
    private static bool InWriteFolders(GateContext c, string path, JsonValue writes)
    {
        // The cwd follows a cd into another checkout, which must not borrow the globs.
        string? realRoot;
        if (c.Services.Environment.GetVariable("WRANGL_EXPECTED_ROOT") is { Length: > 0 } expected)
        {
            realRoot = Path.IsPathRooted(expected) ? Ah.Core.Text.PathGuard.RealPath(expected, strict: true) : null;
        }
        else
        {
            var checkout = Ah.Hierarchy.HierarchyModule.CheckoutOfCwd(c.Cwd(), p => c.Services.Files.Stat(p) is not null);
            var recorded = RecordedRootOfSession(c);
            realRoot = checkout is not null && Path.IsPathRooted(checkout) && recorded is not null && Path.IsPathRooted(recorded)
                && Ah.Core.Text.PathGuard.RealPath(checkout, strict: true) is { } a && a == Ah.Core.Text.PathGuard.RealPath(recorded, strict: true)
                ? a
                : null;
        }

        if (realRoot is null
            || Ah.Core.Text.PathGuard.RealPath(Path.IsPathRooted(path) ? path : Path.Join(c.Cwd(), path), strict: true) is not { } real)
        {
            return false;
        }

        var prefix = realRoot.TrimEnd('/') + "/";
        return real.StartsWith(prefix, StringComparison.Ordinal) && c.Services.Config.WritesMatch(writes, real[prefix.Length..]);
    }

    /// <summary>The simple commands of the Bash call; null for another tool or a line the lexer cannot classify.</summary>
    internal static IReadOnlyList<ShellCommand>? Shell(GateContext c) =>
        c.ToolName() == "Bash" && c.Command() is { } command ? ShellScan.Commands(command) : null;

    private static bool IsAh(IReadOnlyList<string> argv, string group) =>
        argv.Count > 2 && Path.GetFileName(argv[0]) == "ah" && argv[1] == group;

    private static readonly string[] SelfCareRoles = ["architect", "reviewer", "ultra-advisor"];

    // The legwork runners a self-care role delegates to: their subagent calls fall back to the session's role in Role(c); exempt them here only.
    private static readonly string[] LegworkRunners = ["task-gopher:task-gopher", "task-gopher:smart-gopher", "wrangl:task-runner"];

    private static bool IsLegworkRunner(GateContext c) =>
        c.Services.Config.IsSubagent(c.Input) && c.Input.Member("agent_type")?.NonEmptyText is { } agentType && LegworkRunners.Contains(agentType);

    internal const string ArchitectNudge =
        "ah: fetching and research go to a gopher (task-gopher:task-gopher, or task-gopher:smart-gopher when it needs judgment); read directly only when you need the context yourself.";

    private static HookOutcome? SelfCare(GateContext c)
    {
        if (Shell(c) is not { } commands || Role(c) is not { } role || !SelfCareRoles.Contains(role)
            || IsLegworkRunner(c)
            || (commands is [{ Argv: var argv }] && (SelfCareCall(argv) || (role == "architect" && SpecCommit(argv)))))
        {
            return null;
        }

        // Amendment 1: the architect is nudged once per session, never denied.
        if (role == "architect")
        {
            return SoftGate.Once(c, "self-care", ArchitectNudge);
        }

        // ah2-310 A1'': a lone `git clone` is lifted by the member's `worktree` approval; nothing else under self-care is.
        var clone = commands is [var only] && PlainGitClone(only);
        var member = clone ? MemberOfSession(c) : null;
        var ah = c.Services.Config.CliCommand(Ah.Config.CliTool.Ah);
        return SoftGate.Bounce(
            c,
            "self-care",
            $"the {role} runs only ah self-care in the shell (`{ah} roster checkin|whoami|status`, `{ah} msg new|list|index|show|send|fill|status|link-request`, `{ah} work list|show|log|mine|record|attach|add`, `{ah} adr list|show`, read-only `git diff|status|show|log|grep`), one call at a time.",
            clone
                ? $"delegate this to `task-gopher:task-gopher` (or `wrangl:task-runner`) with WHERE / HOW / BACK, or once your Orchestrator runs `{ApproveCommand(c, member)}`, re-run this call."
                : commands.Any(static command => BriefRead(command.Argv))
                ? $"run `{ah} msg index` or `{ah} msg show` as a call of its own, with nothing chained to it."
                : "delegate this to `task-gopher:task-gopher` (or `wrangl:task-runner`) with WHERE / HOW / BACK.",
            retryPasses: false,
            member: member,
            approvedBy: "worktree");
    }

    private static bool BriefRead(IReadOnlyList<string> argv) => IsAh(argv, "msg") && argv[2] is "index" or "show" && !ShowWrites(argv);

    // `<ah> msg show --out <path>` writes a file; a role that only runs self-care does not get to write one.
    private static bool ShowWrites(IReadOnlyList<string> argv) =>
        argv[2] == "show" && argv.Any(static a => a == "--out" || a.StartsWith("--out=", StringComparison.Ordinal));

    private static bool SelfCareCall(IReadOnlyList<string> argv) =>
        (IsAh(argv, "roster") && argv[2] is "checkin" or "whoami" or "status")
        || (IsAh(argv, "work") && argv[2] is "list" or "show" or "log" or "mine" or "record" or "attach" or "add")
        || (IsAh(argv, "msg") && argv[2] is "new" or "list" or "index" or "show" or "send" or "fill" or "status" or "link-request" && !ShowWrites(argv))
        || (IsAh(argv, "adr") && argv[2] is "list" or "show")
        || (argv is ["git", ..] && (argv.Count > 3 && argv[1] == "-C" ? argv[3] : argv.Count > 1 ? argv[1] : null) is "diff" or "status" or "show" or "log" or "grep");

    // Q5: the Architect may stage and commit its own spec files, `git [-C <dir>] add|commit … docs/specs/*.md`.
    private static bool SpecCommit(IReadOnlyList<string> argv)
    {
        var i = argv.Count > 3 && argv[0] == "git" && argv[1] == "-C" ? 3 : 1;
        if (argv.Count <= i || argv[0] != "git" || argv[i] is not ("add" or "commit"))
        {
            return false;
        }

        var paths = new List<string>();
        for (i++; i < argv.Count; i++)
        {
            if (argv[i] is "-m" or "-F" or "--message" or "--file" || (argv[i].Length > 2 && argv[i][0] == '-' && argv[i][1] != '-' && argv[i][^1] is 'm' or 'F'))
            {
                i++;
            }
            else if (!argv[i].StartsWith('-'))
            {
                paths.Add(argv[i]);
            }
        }

        return (paths.Count > 0 || argv.Contains("commit")) && paths.All(p => p.Contains("docs/specs/", StringComparison.Ordinal) && p.EndsWith(".md", StringComparison.Ordinal));
    }

    // adr-57: `dismiss` is not here; ah never bounces a lead's dismiss.
    private static readonly string[] TeamVerbs = ["create", "adopt", "move", "disband", "untrack"];

    private static HookOutcome? RosterSkill(GateContext c)
    {
        if (c.ToolName() == "Skill")
        {
            if (c.ToolInput().Get("skill") is { IsText: true } skill && skill.AsString().EndsWith("agent-team", StringComparison.Ordinal))
            {
                SoftGate.Note(c, c.Services.Config.HierarchyDir(c.Cwd()), new Core.Json.JsonObject { ["rule"] = "roster-skill", ["outcome"] = "skill-loaded" });
            }

            return null;
        }

        if (Shell(c) is not { } commands
            || !commands.Any(cmd => IsAh(cmd.Argv, "roster") && TeamVerbs.Contains(cmd.Argv[2]) && !cmd.Argv.Any(a => a is "--plan" or "--dry-run") && !CarriesPlanToken(cmd.Argv))
            || c.Services.Config.IsSubagent(c.Input) || IsMember(c))
        {
            return null;
        }

        // ah2-76: the session the user made admin is never bounced.
        if (c.Services.Advisory?.Mailbox.PrincipalOf(System.Environment.ProcessId).Kind == Ah.Abstractions.PrincipalKind.User)
        {
            return null;
        }

        var session = c.SessionKey();
        if (SoftGate.SinceReset(c, SoftGate.Rows(c, c.Services.Config.HierarchyDir(c.Cwd())))
            .Any(r => r.Text("outcome") == "skill-loaded" && r.Text("session_id") == session))
        {
            return null;
        }

        return SoftGate.Bounce(c, "roster-skill", "team lifecycle runs through the agent-team skill, which is not loaded.", "load it (Skill `wrangl:agent-team`), then re-run this command.", retryPasses: true, SoftScope.Session);
    }

    // ah2-888 C2: a call that carries a plan's token (`--plan-token <t>` or `--plan-token=<t>`, the value not empty and no option) was planned.
    private static bool CarriesPlanToken(IReadOnlyList<string> argv)
    {
        for (var i = 0; i < argv.Count; i++)
        {
            var value = argv[i] == "--plan-token" ? (i + 1 < argv.Count ? argv[i + 1] : string.Empty)
                : argv[i].StartsWith("--plan-token=", StringComparison.Ordinal) ? argv[i]["--plan-token=".Length..]
                : null;
            if (value is { Length: > 0 } && !value.StartsWith('-'))
            {
                return true;
            }
        }

        return false;
    }

    private static HookOutcome? HerdrName(GateContext c)
    {
        if (c.ToolName() != "Bash" || c.Command() is not { } command || !command.Contains("herdr", StringComparison.Ordinal)
            || !Ah.Hooks.Lifecycle.OrchestratorIdentity.In(c))
        {
            return null;
        }

        var config = c.Services.Config;
        if (HerdrCalls.Find(command, "agent", ["start"]).FirstOrDefault(call => config.ValidateHerdrName(Core.Json.JsonValue.FromString(call.Name)).Get("ok") is not { IsTruthy: true }) is { } bad)
        {
            return SoftGate.Bounce(
                c,
                "herdr-name",
                $"`{bad.Name}` is not a herdr name: lowercase letter first, then `[a-z0-9_-]`, 1-32 chars.",
                $"re-run `herdr agent start <valid name>{(bad.Pane is null ? string.Empty : " --pane " + bad.Pane)} …` in the same pane.",
                retryPasses: true,
                SoftScope.Session);
        }

        var dir = config.HierarchyDir(c.Cwd());
        foreach (var call in HerdrCalls.InputCalls(command))
        {
            var team = c.Services.Roster.ResolveMemberTeam(dir, call.Name);
            var member = team.Found ? c.Services.Roster.TeamMemberByName(dir, call.Name, team.Team) : Core.Json.JsonValue.Null;
            if (config.IsPaneMember(member))
            {
                return SoftGate.Bounce(
                    c,
                    "herdr-name",
                    $"`{call.Name}` is a {member.Text("kind") ?? "pane"} member, and raw herdr input bypasses its mailbox.",
                    $"brief it with `{c.Services.Config.CliCommand(Ah.Config.CliTool.Roster)} deliver {call.Name} --req <path> --cwd {Ah.Core.CoreModule.QuoteShellWord(c.Cwd())}`.",
                    retryPasses: true,
                    SoftScope.Session);
            }
        }

        return null;
    }

    private static HookOutcome? Worktree(GateContext c)
    {
        List<ShellCommand> switches = Shell(c) is { } commands
            ? [.. commands.Where(cmd => !cmd.Argv.Contains("--") && GitSubcommand(cmd.Argv) is "switch" or "checkout")]
            : [];
        var asked = c.ToolName() == "EnterWorktree" || switches.Count > 0;
        // ah2-561 A3: a QA member moving its own run-set clone to another commit is no tree or branch switch.
        // ah2-780: a deputy on duty switches as the chief does
        if (!asked || !IsMember(c) || DeclaredSubOrchestrator.IsDeputyOnDuty(c)
            || (switches.Count > 0 && (IsLegworkRunner(c) || (Role(c) == "qa" && switches.All(RunSetClone))) && OutsideWorkTree(c, switches)))
        {
            return null;
        }

        // ah2-1108: git runs only here, on the would-bounce path (adr-7)
        if (c.ToolName() != "EnterWorktree" && OwnCleanTrees(c, switches))
        {
            return null;
        }

        var member = MemberOfSession(c);
        return SoftGate.Bounce(
            c,
            "worktree",
            "switching this member's tree or branch is the Orchestrator's call.",
            $"report BLOCKED with the reason (or put it in `open_questions`); once your Orchestrator runs `{ApproveCommand(c, member)}`, re-run this call ({Ah.Config.ConfigModule.ApprovalCovers})",
            retryPasses: false,
            SoftScope.Input,
            member,
            approvalState: true);
    }

    // ah2-881 A2: the approve command as the Orchestrator runs it: the resolved ah, the member when known, this call's cwd.
    private static string ApproveCommand(GateContext c, string? member) =>
        $"{c.Services.Config.CliCommand(Ah.Config.CliTool.Roster)} approve {member ?? "<your member name>"} worktree --cwd {Ah.Core.CoreModule.QuoteShellWord(c.Cwd())}";

    /// <summary>
    /// ah2-310: this session's member name, from the roster's <c>up</c> record of the session: its <c>name</c>, else the row of its
    /// <c>team</c> that SessionStart stamped with this session id (the up row SessionStart writes has no <c>name</c>). With no up record,
    /// or one with no <c>team</c>, the row stamped with this session id in the team the session is attributed to. Null when none
    /// holds, so no approval matches and the loop breaker still applies. The team is read at the up row's <c>team_home</c> (the home
    /// SessionStart attributed, A4) when it has one. It never throws (A6): an error is logged and means no member, so the call still bounces.
    /// </summary>
    internal static string? MemberOfSession(GateContext c) => SessionMember(c)?.Name;

    /// <summary>
    /// ah2-1108: <see cref="MemberOfSession"/>'s name with the team record it names a row of, read only when asked (an up row's
    /// <c>name</c> is found without reading one; its <c>team</c>, at its <c>team_home</c>, is that record, and none when it has no team).
    /// ah2-1372: the source also names the home and team the record was read at, so a write lands in that one record.
    /// </summary>
    internal static (string Name, Func<MemberRecord?> Source)? SessionMember(GateContext c)
    {
        try
        {
            var dir = c.Services.Config.HierarchyDir(c.Cwd());
            var session = c.SessionKey();
            var up = c.Services.Hierarchy.Roster.UpRecordFor(dir, session);
            var home = up.Member("team_home") is { IsText: true } h && h.AsString().Length > 0 ? h.AsString() : dir;
            if (up.Member("name") is { IsText: true } name)
            {
                return Found(name.AsString(), () => up.Member("team") is { IsText: true } upTeam
                    ? new MemberRecord(home, upTeam.AsString(), c.Services.Roster.ReadTeamRecord(home, upTeam.AsString()))
                    : null);
            }

            if (up.Member("team") is not { IsText: true } team)
            {
                // ah2-881 A1: a lane leader's start writes no up record. Its team is the one SessionStart attributes the session to,
                // and its row there is the one stamped with this session id; nothing else (no member marker, no pane) names it.
                var attributed = c.Services.Roster.AttributeSessionTeam(
                    dir, Role(c), null, Ah.Hooks.Lifecycle.SessionStart.PaneOf(c.Services), [dir, c.Services.Config.MainHierarchyDir(c.Cwd()) ?? string.Empty]);
                return Found(attributed.Member("team")?.Member("members") is { IsArray: true } stamped
                    ? stamped.AsArray()
                        .Where(m => m.Member("session_id") is { IsText: true } s && s.AsString() == session)
                        .Select(m => m.Member("name") is { IsText: true } n ? n.AsString() : null)
                        .FirstOrDefault(n => n is not null)
                    : null, () => attributed.Member("team") is { } attributedRecord
                        ? new MemberRecord(
                            attributed.Member("home") is { IsText: true } attributedHome && attributedHome.AsString().Length > 0 ? attributedHome.AsString() : dir,
                            attributed.Member("teamName") is { IsText: true } attributedName ? attributedName.AsString() : null,
                            attributedRecord)
                        : null);
            }

            var record = c.Services.Roster.ReadTeamRecord(home, team.AsString());
            // ah2-561 A1: a row whose session id was never stamped (seen 2026-11-23: no member on the bounce, so no approval could match)
            // is found by the up row's pane, the lookup SessionStart claims the row by. ah2-608 P1: only when that row carries no
            // session id; one stamped with another session's id is a stale row on a reused pane. P4: or when the row's pid and pid start
            // equal this session's up row's (the same process after /clear or compaction whose SessionStart was skipped).
            return Found((record.Member("members") is { IsArray: true } members
                    ? members.AsArray()
                        .Where(m => m.Member("session_id") is { IsText: true } s && s.AsString() == session)
                        .Select(m => m.Member("name") is { IsText: true } n ? n.AsString() : null)
                        .FirstOrDefault(n => n is not null)
                    : null)
                ?? (up.Member("pane_id") is { IsText: true } pane && pane.AsString().Length > 0
                    && c.Services.Roster.SessionMemberRow(record, pane.AsString()) is var paneRow
                    && (paneRow.Member("session_id") is not { IsText: true } rowSession || rowSession.AsString().Length == 0 || rowSession.AsString() == session
                        || (paneRow.Member("pid") is { IsNumber: true } rowPid && up.Member("pid") is { IsNumber: true } upPid && rowPid.AsNumber() == upPid.AsNumber()
                            && paneRow.Member("pid_start") is { IsText: true } rowStart && rowStart.AsString().Length > 0
                            && up.Member("pid_start") is { IsText: true } upStart && rowStart.AsString() == upStart.AsString()))
                    && paneRow.Member("name") is { IsText: true } byPane
                    ? byPane.AsString()
                    : null), () => new MemberRecord(home, team.AsString(), record));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            c.LogError(e);
            return null;
        }

        static (string, Func<MemberRecord?>)? Found(string? name, Func<MemberRecord?> record) => name is null ? null : (name, record);
    }

    /// <summary>The team record a member's row was found in, with the home and team (the default team when null) it was read at.</summary>
    internal sealed record MemberRecord(string Home, string? Team, JsonValue Record);

    /// <summary>
    /// ah2-562 V10: the work tree recorded for this session's member: its team row's <c>expected_root</c>, else the team's. The row is found
    /// as <see cref="MemberOfSession"/> finds it (the <c>up</c> record's team, at its <c>team_home</c>; the row with this session id or the
    /// up record's name). Null when nothing is recorded or on any error, so no root and the write bounces.
    /// </summary>
    private static string? RecordedRootOfSession(GateContext c) =>
        SessionRow(c) is not ({ } record, { } found) ? null
            : found.Member("expected_root") is { IsText: true } own && own.AsString().Length > 0 ? own.AsString()
            : record.Member("expected_root") is { IsText: true } shared && shared.AsString().Length > 0 ? shared.AsString()
            : null;

    /// <summary>
    /// ah2-567 V13: the real path of this member's scratch directory: its team row's recorded <c>tmp</c> when it has one, else the
    /// <c>TMPDIR</c> the hook sees; accepted only when its real path is a direct child of the real <c>&lt;ah home&gt;/t</c>. Null otherwise.
    /// </summary>
    private static string? ScratchOfSession(GateContext c)
    {
        var candidate = SessionRow(c) is (_, { } row) && row.Member("tmp") is { IsText: true } t && Path.IsPathRooted(t.AsString())
            ? t.AsString()
            : c.Services.Environment.GetVariable("TMPDIR");
        return candidate is { Length: > 0 } && Path.IsPathRooted(candidate)
            && Ah.Core.Text.PathGuard.RealPath(candidate, strict: true) is { } real
            && Ah.Core.Text.PathGuard.RealPath(Path.Join(c.Services.Environment.AhHome, "t"), strict: true) is { } aliasRoot
            && Path.GetDirectoryName(real) == aliasRoot.TrimEnd('/')
            ? real
            : null;
    }

    /// <summary>
    /// This session's team record and its member row, found as <see cref="MemberOfSession"/> finds it (the <c>up</c> record's team, at
    /// its <c>team_home</c>; the row with this session id or the up record's name). Null on no row or any error.
    /// </summary>
    private static (JsonValue Record, JsonValue Row)? SessionRow(GateContext c)
    {
        try
        {
            var dir = c.Services.Config.HierarchyDir(c.Cwd());
            var session = c.SessionKey();
            var up = c.Services.Hierarchy.Roster.UpRecordFor(dir, session);
            var home = up.Member("team_home") is { IsText: true } h && h.AsString().Length > 0 ? h.AsString() : dir;
            if (up.Member("team") is not { IsText: true } team)
            {
                return null;
            }

            var record = c.Services.Roster.ReadTeamRecord(home, team.AsString());
            var name = up.Member("name") is { IsText: true } n ? n.AsString() : null;
            JsonValue? row = record.Member("members") is { IsArray: true } members
                ? members.AsArray().Where(m =>
                    (m.Member("session_id") is { IsText: true } s && s.AsString() == session) || (name is not null && m.Member("name") is { IsText: true } mn && mn.AsString() == name))
                    .Select(m => (JsonValue?)m).FirstOrDefault()
                : null;
            return row is { } found ? (record, found) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            c.LogError(e);
            return null;
        }
    }

    /// <summary>
    /// A5: a <c>git clone</c> with no option that can run code: no env wrapper or assignment, no git <c>-c</c>/<c>--config-env</c> before
    /// the subcommand, and no clone <c>-u</c>/<c>--upload-pack</c>, <c>--template</c>, <c>-c</c>/<c>--config</c> (a short option cluster
    /// holding <c>u</c> or <c>c</c> counts).
    /// </summary>
    internal static bool PlainGitClone(ShellCommand cmd)
    {
        var argv = cmd.Argv;
        if (cmd.Assignments.Count > 0 || argv.Count < 2 || Path.GetFileName(argv[0]) != "git" || GitSubcommand(argv) != "clone")
        {
            return false;
        }

        var sub = argv.ToList().IndexOf("clone", 1);
        if (argv.Take(sub).Skip(1).Any(static a => a is "-c" || a.StartsWith("--config-env", StringComparison.Ordinal)))
        {
            return false;
        }

        return !argv.Skip(sub + 1).TakeWhile(static a => a != "--").Any(static a =>
            a.StartsWith("--upload-pack", StringComparison.Ordinal) || a.StartsWith("--template", StringComparison.Ordinal) || a.StartsWith("--config", StringComparison.Ordinal)
            || (a.Length > 1 && a[0] == '-' && a[1] != '-' && (a.Contains('u') || a.Contains('c'))));
    }

    /// <summary>
    /// The git subcommand <paramref name="argv"/> runs, or null when it is not git: through <c>env [options] [NAME=value]…</c>, git named
    /// by a path, and git's own options before the subcommand (<c>-C dir</c>, <c>-c k=v</c>, <c>--git-dir</c>, <c>--work-tree</c> …).
    /// A <c>sh -c</c> string needs nothing here: <see cref="ShellScan.Commands"/> already lists the commands inside it.
    /// </summary>
    internal static string? GitSubcommand(IReadOnlyList<string> argv) => GitSubcommandIndex(argv) is var i and >= 0 ? argv[i] : null;

    /// <summary>
    /// The index in <paramref name="argv"/> of the git subcommand <see cref="GitSubcommand"/> names, or -1. Each of git's own options that
    /// takes a value is passed to <paramref name="option"/> with that value (ah2-1372: the added-tree record reads the <c>-C</c> dirs).
    /// </summary>
    internal static int GitSubcommandIndex(IReadOnlyList<string> argv, Action<string, string>? option = null)
    {
        var i = 0;
        if (argv.Count > 0 && Path.GetFileName(argv[0]) == "env")
        {
            for (i = 1; i < argv.Count && (argv[i].StartsWith('-') || argv[i].Contains('=')); i++)
            {
                if (argv[i] is "-u" or "--unset" or "-C" or "--chdir" or "-S" or "--split-string")
                {
                    i++;
                }
            }
        }

        if (i >= argv.Count || Path.GetFileName(argv[i]) != "git")
        {
            return -1;
        }

        for (i++; i < argv.Count && argv[i].StartsWith('-'); i++)
        {
            if (argv[i] is "-C" or "-c" or "--git-dir" or "--work-tree" or "--namespace" or "--config-env" or "--super-prefix" or "--exec-path")
            {
                if (i + 1 < argv.Count)
                {
                    option?.Invoke(argv[i], argv[i + 1]);
                }

                i++;
            }
        }

        return i < argv.Count ? i : -1;
    }

    /// <summary>
    /// ah2-561 A3: whether the switch's <c>-C</c> dir is, by real path, a clone <c>tests/run-set.sh</c> makes: <c>ahprobe.&lt;alphanumerics&gt;</c>
    /// directly inside <c>/tmp</c> or <c>/private/tmp</c>. A team work tree or the main checkout is never there.
    /// </summary>
    private static bool RunSetClone(ShellCommand cmd) =>
        cmd.Argv.Count > 3 && cmd.Argv[1] == "-C" && Path.IsPathRooted(cmd.Argv[2])
        && Ah.Core.Text.PathGuard.RealPath(cmd.Argv[2], strict: true) is { } real
        && Path.GetDirectoryName(real.TrimEnd('/')) is "/tmp" or "/private/tmp"
        && Path.GetFileName(real.TrimEnd('/')) is { Length: > 8 } name && name.StartsWith("ahprobe.", StringComparison.Ordinal)
        && name.AsSpan(8).ContainsAnyExcept(AlphaNumerics) is false;

    private static readonly System.Buffers.SearchValues<char> AlphaNumerics =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789");

    internal static readonly System.Buffers.SearchValues<char> ExpandingChars = System.Buffers.SearchValues.Create("$`*?[{~");

    /// <summary>
    /// b474: whether every switch carries <c>-C &lt;absolute dir&gt;</c> whose real path lies outside the member's work tree (the checkout at or
    /// above the cwd, else <c>WRANGL_EXPECTED_ROOT</c>). False, so the switch bounces, when the root or a dir cannot be resolved, or a dir is
    /// relative or holds text the shell expands.
    /// </summary>
    private static bool OutsideWorkTree(GateContext c, List<ShellCommand> switches) =>
        SwitchRoot(c) is { } root && switches.All(cmd => PlainSwitchOutside(root, cmd) is { } real && PlainClone(c, real));

    /// <summary>
    /// The member's work tree as the switch passes judge it: the checkout at or above the cwd, else <c>WRANGL_EXPECTED_ROOT</c>. Null when
    /// it is unset, relative or unresolvable, or the line holds <c>GIT_</c> anywhere.
    /// </summary>
    private static string? SwitchRoot(GateContext c)
    {
        var root = Ah.Hierarchy.HierarchyModule.CheckoutOfCwd(c.Cwd(), p => c.Services.Files.Stat(p) is not null)
            ?? c.Services.Environment.GetVariable("WRANGL_EXPECTED_ROOT");
        // A GIT_* variable anywhere in the line (a prefix, export or env) can point git's work tree back into the member's tree.
        return string.IsNullOrEmpty(root) || !Path.IsPathRooted(root) || Ah.Core.Text.PathGuard.RealPath(root, strict: true) is null
            || (c.Command() ?? string.Empty).Contains("GIT_", StringComparison.Ordinal)
            ? null
            : root;
    }

    /// <summary>
    /// The real path of the switch's <c>-C</c> dir when the command is the plain form <c>git -C &lt;absolute dir&gt; switch|checkout …</c>
    /// and the dir lies outside <paramref name="root"/>; null otherwise.
    /// </summary>
    private static string? PlainSwitchOutside(string root, ShellCommand cmd) =>
        // Only the plain form `git -C <dir> switch|checkout …` can be judged: any other option before the subcommand may move the tree.
        cmd.Assignments.Count == 0 && cmd.Argv.Count > 3 && cmd.Argv[1] == "-C" && cmd.Argv[3] is "switch" or "checkout"
            && cmd.Argv[2] is { Length: > 0 } dir
            && Path.IsPathRooted(dir) && !dir.AsSpan().ContainsAny(ExpandingChars)
            && Ah.Core.Text.PathGuard.RealPath(dir, strict: true) is { } real
            && !Ah.Core.Text.PathGuard.Within(root, real)
            ? real
            : null;

    /// <summary>
    /// ah2-1108: whether every switch moves a tree this member owns, clean and with nothing unpushed, with no option that forces or
    /// discards: the plain form outside the member's work tree, its top (real path) one the member owns (see <see cref="OwnsTree"/>),
    /// no operation in progress, and the dismiss release proof clean with every dirt counted. False on any failure or error.
    /// A lane lead whose session cwd is its stream tree is inside its own checkout, so <see cref="PlainSwitchOutside"/> still refuses
    /// a switch there: switching one's own checkout is out of scope (ah2-1372); the trees admitted are the ones beside it.
    /// </summary>
    private static bool OwnCleanTrees(GateContext c, List<ShellCommand> switches)
    {
        try
        {
            if (switches.Count == 0 || c.Services.Advisory?.Runner is not { } inner || SwitchRoot(c) is not { } root)
            {
                return false;
            }

            // ah2-1372: a null tmp disables only the tmp case; a lane lead or a member with no recorded tmp still owns its other trees.
            var own = OwnRows(c);
            var tmp = OwnTmp(own);
            var lane = TeamCommands.SessionLaneTree(c) is { } t && Path.IsPathRooted(t) && Ah.Core.Text.PathGuard.RealPath(t, strict: true) is { } realLane
                ? realLane.TrimEnd('/')
                : null;
            var added = AddedTrees(own);
            var runner = new BudgetRunner(inner, c.Services.Clock);
            return switches.All(cmd => PlainSwitchOutside(root, cmd) is { } real && !ForcesSwitch(cmd)
                && OwnCleanTree(c, runner, real, tree => OwnsTree(c, tree, tmp, lane, added)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Run turns an escaped error into a silent pass, so an error here must bounce.
            c.LogError(e);
            return false;
        }
    }

    /// <summary>This member's name (<see cref="MemberOfSession"/>'s) with the <c>members</c> of the team record it was found in; null when none.</summary>
    private static (string Name, JsonValue Members)? OwnRows(GateContext c) =>
        SessionMember(c) is ({ } name, var recordOf) && recordOf() is { Record: var record } && record.Member("members") is { IsArray: true } members
            ? (name, members)
            : null;

    /// <summary>
    /// The real path of this member's recorded <c>tmp</c>: its row (by <see cref="MemberOfSession"/>'s name) in the team record it was
    /// found in holds an absolute path, not <c>none (…)</c>, that no other member's row records. Null otherwise.
    /// </summary>
    private static string? OwnTmp((string Name, JsonValue Members)? own)
    {
        if (own is not ({ } name, var members))
        {
            return null;
        }

        var rows = members.AsArray();
        var tmp = rows.Where(m => m.Member("name") is { IsText: true } n && n.AsString() == name)
            .Select(m => m.Member("tmp") is { IsText: true } t ? t.AsString() : null).FirstOrDefault();
        if (tmp is not { Length: > 0 } || tmp.StartsWith("none (", StringComparison.Ordinal) || !Path.IsPathRooted(tmp)
            || Ah.Core.Text.PathGuard.RealPath(tmp, strict: true) is not { } real || real.TrimEnd('/').Length == 0)
        {
            return null;
        }

        // Another row's tmp spelled differently (a trailing slash, a link) is still the same directory.
        return rows.Any(m => !(m.Member("name") is { IsText: true } n && n.AsString() == name) && m.Member("tmp") is { IsText: true } t
                && Path.IsPathRooted(t.AsString()) && Ah.Core.Text.PathGuard.RealPath(t.AsString(), strict: true) is { } other && other.TrimEnd('/') == real.TrimEnd('/'))
            ? null
            : real;
    }

    private static readonly string[] InProgressMarkers = ["MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD", "BISECT_LOG", "rebase-merge", "rebase-apply", "index.lock"];

    /// <summary>ah2-1372: the member-row field listing the real paths of the trees the member added under <c>.claude/worktrees/</c>, newest last.</summary>
    internal const string AddedTreesField = "added_trees";

    /// <summary>ah2-1372: how many <see cref="AddedTreesField"/> entries a row keeps; the oldest goes first (the record is bounded, ah2-1363).</summary>
    internal const int AddedTreesKept = 32;

    /// <summary>
    /// ah2-1372: whether the member owns the tree whose real top is <paramref name="tree"/>: strictly inside its <paramref name="tmp"/>,
    /// equal to its lane's stream tree <paramref name="lane"/>, or in its added-trees record and under <c>&lt;repo&gt;/.claude/worktrees/</c>.
    /// </summary>
    private static bool OwnsTree(GateContext c, string tree, string? tmp, string? lane, IReadOnlyCollection<string> added) =>
        (tmp is not null && tree != tmp.TrimEnd('/') && Ah.Core.Text.PathGuard.Within(tmp, tree))
        || (lane is not null && tree == lane)
        || (added.Contains(tree) && UnderRepoWorktrees(c, tree));

    /// <summary>
    /// ah2-1372: the absolute paths in this member's row's <see cref="AddedTreesField"/>; empty when the row or the field is missing or
    /// malformed. An entry that is no absolute path is skipped. It reads no file.
    /// ponytail: a recorded tree removed and re-added at the same path by someone else is still admitted for this member while its row
    /// lives. Upgrade path: record the tree's <c>&lt;common&gt;/worktrees/&lt;id&gt;</c> gitdir and compare it as well.
    /// </summary>
    private static HashSet<string> AddedTrees((string Name, JsonValue Members)? own) =>
        own is ({ } name, var members)
        && members.AsArray().FirstOrDefault(m => m.Member("name") is { IsText: true } n && n.AsString() == name) is { IsMap: true } row
        && row.Member(AddedTreesField) is { IsArray: true } list
            ? [.. list.AsArray().Where(static e => e.IsText).Select(static e => e.AsString().TrimEnd('/')).Where(static p => p.Length > 0 && Path.IsPathRooted(p))]
            : [];

    /// <summary>
    /// ah2-1372: the team record <paramref name="doc"/> with <paramref name="tree"/> appended to the <see cref="AddedTreesField"/> of member
    /// <paramref name="name"/>'s row, the newest <see cref="AddedTreesKept"/> kept. Null (no change) when the path is already listed, the row
    /// is gone, or the row now records another session than <paramref name="session"/> (so a row still holding a stale session id records
    /// nothing until its session id is stamped again). Every other row is kept as it was.
    /// </summary>
    internal static Ah.Hierarchy.StateCalls.TeamFileOutcome? WithAddedTree(JsonValue doc, string name, string session, string tree)
    {
        if (!doc.IsMap || doc.AsObject().Get("members") is not { IsArray: true } rows)
        {
            return null;
        }

        var members = new JsonArray();
        var changed = false;
        foreach (var row in rows.AsArray())
        {
            if (changed || !row.IsMap || row.Member("name") is not { IsText: true } n || n.AsString() != name)
            {
                members.Add(row);
                continue;
            }

            if (row.Member("session_id") is { IsText: true } held && held.AsString().Length > 0 && held.AsString() != session)
            {
                return null;
            }

            var listed = row.Member(AddedTreesField) is { IsArray: true } list ? list.AsArray().ToList() : [];
            if (listed.Any(e => e.IsText && e.AsString().TrimEnd('/') == tree))
            {
                return null;
            }

            listed.Add(JsonValue.FromString(tree));
            var kept = new JsonArray();
            foreach (var entry in listed.Skip(Math.Max(0, listed.Count - AddedTreesKept)))
            {
                kept.Add(entry);
            }

            var next = row.AsObject().Clone();
            next[AddedTreesField] = kept;
            members.Add(next);
            changed = true;
        }

        if (!changed)
        {
            return null;
        }

        var copy = doc.AsObject().Clone();
        copy["members"] = members;
        return Ah.Hierarchy.StateCalls.TeamFileOutcome.Write(copy);
    }

    /// <summary>
    /// ah2-1372: whether the real path <paramref name="tree"/> lies strictly under <c>&lt;repo&gt;/.claude/worktrees/</c>, where
    /// <c>&lt;repo&gt;</c> is the main work tree of the repository holding it, read from the file system with no git call.
    /// </summary>
    internal static bool UnderRepoWorktrees(GateContext c, string tree) =>
        c.Services.Config.CheckoutRoot(tree) is { } repo
        && Ah.Core.Text.PathGuard.RealPath(Path.Join(repo, ".claude", "worktrees"), strict: true) is { } worktrees
        && tree != worktrees.TrimEnd('/') && Ah.Core.Text.PathGuard.Within(worktrees, tree);

    /// <summary>
    /// Whether the tree at <paramref name="dir"/> has a top the member <paramref name="owns"/>, no operation in progress, and is clean
    /// with nothing unpushed by the dismiss proof (no member-dirt filter).
    /// </summary>
    private static bool OwnCleanTree(GateContext c, IProcessRunner runner, string dir, Func<string, bool> owns)
    {
        // The toplevel, not the dir: a dir in tmp that is no repo resolves upward to whatever repo holds it.
        if (Ah.Hierarchy.HierarchyModule.TreeGit(runner, dir, "rev-parse", "--show-toplevel") is not { Ok: true } top
            || Ah.Core.Text.PathGuard.RealPath(top.Stdout.Trim(), strict: true) is not { } tree
            || !owns(tree.TrimEnd('/'))
            || Ah.Hierarchy.HierarchyModule.TreeGit(runner, dir, "rev-parse", "--git-dir") is not { Ok: true } gitDir
            || gitDir.Stdout.Trim() is not { Length: > 0 } gitPath)
        {
            return false;
        }

        var git = Path.Combine(dir, gitPath);
        if (InProgressMarkers.Any(marker => c.Services.Files.Stat(Path.Join(git, marker), followSymlinks: false) is not null))
        {
            return false;
        }

        return Ah.Hierarchy.HierarchyModule.TreeState(runner, tree) is { Failure: null, Dirty: false }
            && Ah.Hierarchy.HierarchyModule.Unshipped(runner, tree) is null;
    }

    /// <summary>
    /// ah2-1108 Amendment 2: the own-tree pass's git runner. Each call runs with a 2 s timeout, and once 8 s have passed since the pass
    /// began a call is not run and reads as timed out, so the pass fails to the bounce well inside the gate's 15 s deadline.
    /// </summary>
    private sealed class BudgetRunner(IProcessRunner inner, IClock clock) : IProcessRunner
    {
        private static readonly TimeSpan PerCall = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan Total = TimeSpan.FromSeconds(8);
        private readonly DateTimeOffset _until = clock.UtcNow + Total;

        public ProcessResult Run(ProcessRequest request) =>
            clock.UtcNow >= _until
                ? new ProcessResult(null, null, TimedOut: true, Truncated: false, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty)
                : inner.Run(request with { Timeout = PerCall });
    }

    private static readonly string[] ForcingLongOptions = ["--force", "--force-create", "--discard-changes", "--merge", "--orphan", "--ignore-other-worktrees"];

    /// <summary>
    /// Whether the switch's own options force or discard: a long option that is one of <see cref="ForcingLongOptions"/> or an abbreviation
    /// git could take for one, or a short cluster holding <c>f</c>, <c>m</c>, <c>B</c> or <c>C</c>.
    /// </summary>
    private static bool ForcesSwitch(ShellCommand cmd) =>
        cmd.Argv.Skip(4).Any(arg => arg.StartsWith("--", StringComparison.Ordinal)
            ? arg.Split('=', 2)[0] is { Length: > 2 } option && ForcingLongOptions.Any(o => o.StartsWith(option, StringComparison.Ordinal))
            : arg.Length > 1 && arg[0] == '-' && arg.AsSpan(1).IndexOfAny("fmBC") >= 0);

    /// <summary>
    /// Whether <paramref name="dir"/>/.git is a real directory (no gitfile, no link) whose config has no key starting <c>worktree</c> and no
    /// section starting <c>include</c>, read as a file with no git process: either could send the checkout's writes into another tree.
    /// A value (a remote url under <c>.claude/worktrees</c>) or a subsection name never counts. An unreadable config is false.
    /// </summary>
    private static bool PlainClone(GateContext c, string dir)
    {
        var git = Path.Join(dir, ".git");
        try
        {
            // commondir and config.worktree hand git another config, which could carry core.worktree.
            if (c.Services.Files.Stat(git, followSymlinks: false) is not { Kind: FileKind.Directory }
                || c.Services.Files.Stat(Path.Join(git, "commondir"), followSymlinks: false) is not null
                || c.Services.Files.Stat(Path.Join(git, "config.worktree"), followSymlinks: false) is not null)
            {
                return false;
            }

            return !ConfigRedirects(c.Services.Files.ReadText(Path.Join(git, "config")));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Run turns an escaped error into a silent pass, so a failed read must bounce here.
            return false;
        }
    }

    /// <summary>
    /// Whether a config line, read once left to right, opens an include/includeIf section or has a key starting <c>worktree</c>.
    /// Per line: skip whitespace and a BOM; while the next char is <c>[</c>, read a header (name, optional quoted subsection where a
    /// backslash escapes the next char and <c>]</c> is text, then <c>]</c>); then test the key. A malformed header ends the line as no
    /// match unless a header read so far was an include. Linear in the length.
    /// </summary>
    private static bool ConfigRedirects(string config)
    {
        foreach (var line in config.Split('\n'))
        {
            var i = SkipSpace(line, 0);
            var include = false;
            var ok = true;
            while (ok && i < line.Length && line[i] == '[')
            {
                include |= line.AsSpan(++i).StartsWith("include", StringComparison.OrdinalIgnoreCase);
                while (i < line.Length && line[i] is not (']' or '"'))
                {
                    i++;
                }

                if (i < line.Length && line[i] == '"')
                {
                    for (i++; i < line.Length && line[i] != '"'; i++)
                    {
                        if (line[i] == '\\')
                        {
                            i++;
                        }
                    }

                    i++;
                }

                ok = i < line.Length && line[i] == ']';
                i = SkipSpace(line, i + 1);
            }

            if (include || (ok && line.AsSpan(Math.Min(i, line.Length)).StartsWith("worktree", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static int SkipSpace(string line, int i)
    {
        while (i < line.Length && (char.IsWhiteSpace(line[i]) || line[i] == '\uFEFF'))
        {
            i++;
        }

        return i;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[ \t]*(?:[-*][ \t]+)?ultra-advisor:[ \t]*no\b", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex UltraNo();

    // Q3: no Ultra-Advisor spawn or dispatch while the open run anchor says `ultra-advisor: no`; no anchor, or `yes`, passes.
    private static HookOutcome? UltraAdvisor(GateContext c)
    {
        var asked = c.ToolName() is "Agent" or "Task"
            ? c.ToolInput().Get("subagent_type") is { IsText: true } t && (t.AsString() == "ultra-advisor" || t.AsString().EndsWith(":ultra-advisor", StringComparison.Ordinal))
            : Shell(c) is { } commands && commands.Any(cmd => IsAh(cmd.Argv, "roster") && cmd.Argv.Contains("ultra-advisor") && cmd.Argv.Any(a => a is "spawn-one" or "spawn-ad-hoc"));
        if (!asked
            || c.Services.Hierarchy.Decisions.OpenRunAnchor(c.Services.Config.HierarchyDir(c.Cwd()), null).Get("path") is not { IsText: true } anchor
            || c.Services.Hierarchy.Core.ReadMsgFile(anchor.AsString()).Member("text") is not { IsText: true } anchorText
            || !UltraNo().IsMatch(anchorText.AsString()))
        {
            return null;
        }

        return SoftGate.Bounce(c, "ultra-advisor", "this run's anchor says `ultra-advisor: no`.", "decide without the Ultra-Advisor, or ask the user to change the anchor.", retryPasses: true);
    }
}
