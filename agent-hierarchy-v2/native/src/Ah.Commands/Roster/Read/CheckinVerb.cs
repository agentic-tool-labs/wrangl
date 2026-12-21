using Ah.Core.Json;
using Ah.Roster;

namespace Ah.Commands;

internal static class CheckinVerb
{
    private static readonly HashSet<string> Flags =
        new(StringComparer.Ordinal) { "cwd", "team", "orchestrator-pid", "harness", "session" };

    /// <summary>
    /// Re-registers the calling session mid-session: compares where it runs with where its team expects it, appends a fresh
    /// roster row and records the session's mailbox registration. Exits 1 when the session is misplaced.
    /// </summary>
    internal static int Run(RosterContext c)
    {
        foreach (var key in c.Opts.Keys)
        {
            if (!Flags.Contains(key))
            {
                throw new RosterFailure($"checkin: unrecognized flag --{key} (use --team, --cwd, --orchestrator-pid, --harness, or --session)");
            }
        }

        // orch-seat A4.3: the seat statement is the three flags together
        var harnessFlag = c.Opts.Text("harness");
        var sessionFlag = c.Opts.Text("session");
        if (c.Opts.Has("session") && !c.Opts.Has("harness"))
        {
            throw new RosterFailure("checkin: --session is given only with --harness <name>");
        }

        if (c.Opts.Has("harness") && (harnessFlag is null || sessionFlag is null || c.Opts.Text("orchestrator-pid") is null))
        {
            throw new RosterFailure("checkin: --harness <name> needs --orchestrator-pid <pid> and --session <id>");
        }

        var dir = c.Dir;
        var services = c.Services;
        var roster = services.Roster;
        var pid = c.OrchestratorPid();
        if (!RosterContext.IsInteger(pid))
        {
            throw new RosterFailure("checkin: cannot resolve this session's pid — CLAUDE_PID is unset; pass --orchestrator-pid <pid>");
        }

        var sessionEnv = c.EnvText("CLAUDE_CODE_SESSION_ID");
        var herdrPane = Ah.Core.Mux.HerdrFlavour.SessionPaneId(c.EnvText);
        var pidText = JsConvert.NumberToString(pid);

        // orch-seat A3.4: a statement that fails a test is not honoured, and the command runs as it does without one
        string? seat = null;
        if (harnessFlag is not null && sessionFlag is not null)
        {
            if (SeatRefusal(c, harnessFlag, sessionFlag, pid) is { } why)
            {
                c.Stderr.WriteLine($"ah: checkin: --harness {harnessFlag} is not honoured: {why}");
            }
            else
            {
                seat = harnessFlag;
            }
        }

        JsonValue? existing = null;
        string? adoptedBy = null;

        var triedDirs = new List<string> { dir };
        if (c.MainDir is { Length: > 0 } mainDir && mainDir != dir)
        {
            triedDirs.Add(mainDir);
        }

        // orch-seat A5.1: with an honoured seat statement only a true refresh (a row of this pid with its start now) is adopted,
        // and session, pane and owner adoption are skipped, so the harness branch writes the first record
        var seatTable = seat is null ? null : services.Callers?.ProcessTable;
        for (var i = 0; i < triedDirs.Count && existing is null; i++)
        {
            var rows = services.Hierarchy.Roster.LatestRoster(triedDirs[i]);
            existing = seat is null
                ? SeatHarness.RowOfPid(rows, pid)
                : seatTable is null ? null : SeatHarness.SameStartRowOfPid(rows, (int)pid, seatTable);
            adoptedBy = existing is null ? null : i == 0 ? "pid" : "pid-main";
        }

        if (existing is null && seat is null && !c.TeamDefaultExplicit && services.Callers is { } owners)
        {
            var owned = owners.OwnedTeams(c.Cwd, sessionEnv, (int)pid);
            if (owned.Count > 0 && (c.TeamArg is null || owned.Contains(RosterModule.TeamArgName(c.TeamArg), StringComparer.Ordinal)))
            {
                existing = new JsonObject
                {
                    ["status"] = "up",
                    ["role"] = "orchestrator",
                    ["session_id"] = RosterJson.Text(sessionEnv),
                    ["pid"] = pid,
                    ["ppid"] = services.ParentPid,
                    ["cwd"] = services.Hierarchy.Messages.RealCwd(c.Cwd),
                    ["pane_id"] = RosterJson.Text(herdrPane),
                    ["tab_id"] = RosterJson.Text(c.EnvText("HERDR_TAB_ID")),
                    ["workspace_id"] = RosterJson.Text(c.EnvText("HERDR_WORKSPACE_ID")),
                };
                adoptedBy = "owner";
            }
        }

        if (existing is null && seat is null && sessionEnv is not null)
        {
            existing = RowForDeadSession(c, triedDirs, sessionEnv);
            adoptedBy = existing is null ? null : "session";
        }

        if (existing is null && seat is null && herdrPane is not null)
        {
            existing = RowForPane(c, dir, herdrPane);
            adoptedBy = existing is null ? null : "pane";
        }

        if (existing is null && seat is null && sessionEnv is not null && c.EnvText(Ah.Mesh.MeshModule.MemberMarkerEnv) is null && c.EnvText("WRANGL_TEAM_FILE") is null)
        {
            // ah2-32: a session whose SessionStart never ran is not refused. It is the Orchestrator of its own implicit team (ah2-34),
            // which this creates when the folder's name is free, so the registration below has a mailbox to record.
            EnsureImplicitTeam(c, sessionEnv, pid);
            existing = new JsonObject { ["status"] = "up", ["role"] = "orchestrator", ["session_id"] = sessionEnv };
            adoptedBy = "late";
        }

        if (existing is null && seat is not null)
        {
            // orch-seat A4.1: the first record of a non-Claude seat, the session-pids row SessionStart writes; its team comes from `create`
            if (OrchestratorSession.StartOf(c, pid) is null)
            {
                throw new RosterFailure($"checkin: cannot read the start time of pid {pidText}");
            }

            existing = new JsonObject { ["status"] = "up", ["role"] = "orchestrator", ["session_id"] = sessionFlag! };
            adoptedBy = "harness";
        }

        if (existing is not { } record)
        {
            var sid = sessionEnv is null ? "unset" : sessionEnv[..Math.Min(8, sessionEnv.Length)];
            throw new RosterFailure(
                $"checkin: no existing roster record for pid {pidText} — SessionStart must run before checkin; " +
                $"tried pid in {string.Join(", ", triedDirs)}, session {sid}, pane {herdrPane ?? "unset"}");
        }

        var role = record.Member("role") is { IsText: true } r ? r.AsString() : null;
        var paneId = c.SessionPaneId(record);

        JsonValue resolved;
        if (c.TeamDefaultExplicit)
        {
            var defaultTeam = roster.ReadTeamRecord(dir, null);
            resolved = defaultTeam.IsNull
                ? JsonValue.Null
                : JsonValue.FromObject(Pair(("teamName", JsonValue.Null), ("team", defaultTeam)));
        }
        else
        {
            resolved = roster.AttributeSessionTeam(dir, role, c.TeamArg, paneId, c.Homes);
        }

        if ((c.TeamArg is not null || c.TeamDefaultExplicit) && resolved.IsNull)
        {
            throw new RosterFailure($"checkin: no such team \"{RosterModule.TeamArgName(c.TeamArg)}\"");
        }

        var team = resolved.Member("team") ?? JsonValue.Null;
        var teamName = resolved.IsNull ? JsonValue.Null : resolved.Member("teamName") ?? JsonValue.Null;
        var expectedRoot = roster.ExpectedRootFor(team, roster.SessionMemberRow(team, paneId));
        var observed = services.Hierarchy.Messages.RealCwd(c.Cwd);
        var expectedText = expectedRoot.IsText ? expectedRoot.AsString() : null;
        var misplaced = !string.IsNullOrEmpty(expectedText) && !services.Config.IsPlaced(observed, expectedText);

        var rec = new JsonObject
        {
            ["status"] = "up",
            ["role"] = record.Member("role") ?? JsonValue.Null,
            ["session_id"] = RosterJson.Truthy(record.Member("session_id")),
            ["pid"] = pid,
            ["ppid"] = services.ParentPid,
            ["cwd"] = observed,
            ["pane_id"] = FirstText(Ah.Core.Mux.HerdrFlavour.SessionPaneId(c.EnvText), record.Member("pane_id")),
            ["tab_id"] = FirstText(c.EnvText("HERDR_TAB_ID"), record.Member("tab_id")),
            ["workspace_id"] = FirstText(c.EnvText("HERDR_WORKSPACE_ID"), record.Member("workspace_id")),
        };
        if (OrchestratorSession.StartOf(c, pid) is { } pidStart)
        {
            rec["pid_start"] = pidStart;
        }

        // orch-seat A4.2: the seat harness is written by the harness branch, and carried only from a row found by pid whose start is this pid's now
        var harness = adoptedBy == "harness"
            ? seat
            : adoptedBy is "pid" or "pid-main" && services.Callers?.ProcessTable is { } table ? SeatHarness.OfRow(record, (int)pid, table) : null;
        if (harness is not null)
        {
            rec["harness"] = harness;
        }

        if (!resolved.IsNull)
        {
            rec["team"] = teamName;
        }

        Ah.Hierarchy.TreeFacts? tree = null;
        if (!string.IsNullOrEmpty(expectedText))
        {
            rec["expected_root"] = expectedText;
            rec["misplaced"] = misplaced;
            if (teamName.IsText && roster.SessionMemberRow(team, paneId).Member("name") is { IsText: true } treeMember)
            {
                tree = services.Hierarchy.Roster.TreeFactsOfTeam(dir, teamName.AsString()).FirstOrDefault(f => f.Name == treeMember.AsString());
                if (tree is not null)
                {
                    var block = Ah.Hierarchy.HierarchyModule.TreeJson(tree);
                    rec["co_tenants"] = block["co_tenants"];
                    rec["cross_stream"] = block["cross_stream"];
                }
            }
        }

        if (services.Callers is not { } callers)
        {
            c.Stderr.WriteLine(
                "ah: roster checkin is not implemented natively: the mailbox caller registration (the mesh client's RegisterCaller) is not provided");
            return 70;
        }

        if (adoptedBy == "harness")
        {
            // written with the roster row, after every refusal above, so a refused check-in leaves nothing behind
            // b459: a seat's first check-in makes the hierarchy dir, as a Claude session's start-up hook does
            if (services.Bootstrap is { } bootstrap)
            {
                foreach (var rowDir in triedDirs)
                {
                    bootstrap.EnsureHierarchyDir(rowDir);
                }
            }

            foreach (var rowDir in triedDirs)
            {
                services.Hierarchy.Status.AppendSessionPid(rowDir, JsonValue.FromString(sessionFlag!), JsonValue.FromNumber(pid));
            }
        }

        var registering = rec["session_id"].IsText ? rec["session_id"].AsString() : null;
        var heldBy = LiveHolder(c, triedDirs, registering, pid);
        if (seat is null && heldBy is null && registering is not null && registering == sessionEnv
            && c.EnvText(Ah.Mesh.MeshModule.MemberMarkerEnv) is null && c.EnvText("WRANGL_TEAM_FILE") is null
            && services.OwnerProof?.HarnessAncestor() == (int)pid)
        {
            // b800: a session resumed under a new pid whose start hook did not run owns no team until its record names this process.
            // Only the nearest harness: a nested session naming an outer one would put its own session id on that one's teams.
            callers.RebindTeams(c.Cwd, registering, (int)pid);
        }

        services.Hierarchy.StateCalls.AppendRosterRecord(dir, rec);
        var addresses = callers.Register(
            c.Cwd,
            registering,
            (int)pid,
            paneId,
            c.TeamArg,
            c.TeamDefaultExplicit);

        var result = new JsonObject
        {
            ["checked_in"] = true,
            ["pid"] = pid,
            ["cwd"] = observed,
            ["expected_root"] = expectedRoot.IsNull ? JsonValue.Null : expectedRoot,
            ["misplaced"] = misplaced,
            ["adopted_by"] = RosterJson.Text(adoptedBy),
        };
        if (!resolved.IsNull)
        {
            result["team"] = teamName;
        }

        if (tree is not null)
        {
            result["co_tenants"] = rec["co_tenants"];
            result["cross_stream"] = rec["cross_stream"];
            if (Ah.Hierarchy.HierarchyModule.TreeWarning(tree) is { } warning)
            {
                c.Stderr.WriteLine($"ah: {warning}");
            }
        }

        // Only the team's owner re-stamps a member row, so a checkin cannot fix a row naming another process, and until then this session's mail is refused.
        var memberRow = roster.SessionMemberRow(team, paneId);
        var rowHeldElsewhere = memberRow.Member("pid") is { IsNumber: true } && !Ah.Mesh.MeshModule.IsRowProcess(memberRow.AsObject(), rec);
        if (rowHeldElsewhere)
        {
            var heldPid = memberRow.Member("pid")!.Value.AsNumber();
            var remedy = Ah.Mesh.MeshModule.HeldRowRemedy(memberRow.AsObject(), !TeamRecover.RecordedProcessIsGone(c, memberRow, heldPid), teamName.IsText ? teamName.AsString() : "@default", memberRow.Member("name") is { IsText: true } rowName ? rowName.AsString() : "<member>");
            result["row_held_elsewhere"] = true;
            result["next"] = remedy;
            c.Stderr.WriteLine($"ah: this session is checked in, but its team row still names another process, so its mail is refused; {remedy}");
        }

        if (addresses.Count == 0 && !rowHeldElsewhere)
        {
            // b800: the roster row alone gives no mailbox, so the answer says which half is missing
            result["mail_registered"] = false;
            result["next"] = registering is null
                ? sessionEnv is null
                    ? "no session id is known for this session (CLAUDE_CODE_SESSION_ID is unset)"
                    : $"the roster row this check-in took over names no session id; restart session {sessionEnv} so its start hook registers it"
                : seat is not null
                    ? "this session leads no team yet; its mail is registered once it creates one"
                : heldBy is { } holder
                    ? $"session {registering} is held by live pid {JsConvert.NumberToString(holder)}; read its mail there, or end that session and check in again"
                    : $"no named team records session {registering} at pid {pidText}; if this session should lead a team whose Orchestrator is gone, run `ah roster adopt --team <team> --orchestrator-pid {pidText}`";
        }

        // ah2-832: a stated pid that is live and provably not this process or one above it is only named, never refused.
        if (c.Opts.Text("orchestrator-pid") is not null
            && (int)pid != Environment.ProcessId
            && c.PidAlive(pid)
            && callers.ProcessTable?.HasAncestor(Environment.ProcessId, (int)pid) == false)
        {
            var notAncestor = $"checkin: pid {pidText} is not an ancestor of this process; checked in anyway";
            result["warnings"] = new JsonArray { (JsonValue)notAncestor };
            c.Stderr.WriteLine($"ah: {notAncestor}");
        }

        c.Out(result);
        return misplaced || rowHeldElsewhere ? 1 : 0;
    }

    /// <summary>Another live process that holds <paramref name="session"/>, by its registration or its session-pids row; null when none does.</summary>
    private static double? LiveHolder(RosterContext c, IEnumerable<string> dirs, string? session, double pid)
    {
        if (session is null)
        {
            return null;
        }

        if (c.Services.OwnerProof?.LiveSessions().FirstOrDefault(s => s.SessionId == session && s.Pid != pid) is { } live)
        {
            return live.Pid;
        }

        // a row records no process start, so one older than the process now holding its pid is of a reused pid, as after a reboot;
        // a start that cannot be read counts as held
        var status = c.Services.Hierarchy.Status;
        return dirs.SelectMany(d => status.SessionPidsOf(d).Select(r => (Dir: d, r.Key, Pid: r.Value)))
            .Where(r => r.Key == session && r.Pid != pid && c.PidAlive(r.Pid)
                && (c.Services.Callers?.ProcessStart((int)r.Pid) is not { } started
                    || status.SessionsOfPid(r.Dir, (int)r.Pid, started).Any(s => s.SessionId == session)))
            .Select(r => (double?)r.Pid)
            .FirstOrDefault();
    }

    /// <summary>The implicit team of ah2-34, written from the CLI: nothing when the name is no team name, is taken, or the process start cannot be read.</summary>
    private static void EnsureImplicitTeam(RosterContext c, string sessionId, double pid)
    {
        var services = c.Services;
        var name = services.Config.TeamPrefix(c.Cwd, null);
        var home = services.Config.MainHierarchyDir(c.Cwd) is { Length: > 0 } main ? main : c.Dir;
        if (name.Length == 0
            || OrchestratorSession.StartOf(c, pid) is not { } start
            || services.Config.ValidateTeamAlias(name).Get("ok") is not { IsBool: true } ok
            || !ok.AsBool()
            || !services.Roster.ReadTeamRecord(home, name).IsNull)
        {
            return;
        }

        var messages = services.Hierarchy.Messages;
        var team = new JsonObject
        {
            ["version"] = 1,
            ["team_id"] = services.Hierarchy.Core.NewId(),
            ["created"] = messages.LocalIso(),
            ["roster_level"] = JsonValue.Null,
            ["transport"] = JsonValue.Null,
            ["orchestrator"] = new JsonObject { ["session_id"] = sessionId, ["pid"] = pid, ["pid_start"] = start },
            ["members"] = new JsonArray(),
            ["expected_root"] = messages.RealCwd(c.Cwd),
            ["roster"] = JsonValue.Null,
            ["layout"] = "auto",
            ["implicit"] = true,
        };
        _ = services.Hierarchy.StateCalls.UpdateTeam(home, name, doc => doc.IsMap ? null : Ah.Hierarchy.StateCalls.TeamFileOutcome.Write(team));
    }

    /// <summary>
    /// Why a seat statement (orch-seat A3.4: test 1, the stated pid's ancestry; test 2, the name and the session id) is not honoured,
    /// or null when it is. A failed test only declines the statement; checkin itself never refuses a stated pid (ah2-832).
    /// </summary>
    private static string? SeatRefusal(RosterContext c, string harness, string session, double pid)
    {
        if (!c.Services.Config.IsHarnessName(JsonValue.FromString(harness)) || harness is "claude" or "claude-mod")
        {
            return "the name must match ^[a-z][a-z0-9-]{1,31}$ and not be claude or claude-mod";
        }

        if (c.EnvText(Ah.Mesh.MeshModule.MemberMarkerEnv) is not null || c.EnvText("WRANGL_TEAM_FILE") is not null)
        {
            return "this shell carries a member marker";
        }

        // test 1: the stated pid's ancestry; a pid that fails it, or could not be tested (the binder failed), is not honoured
        switch (c.Services.OwnerProof?.BindsAsAncestor((int)pid))
        {
            case false:
                return "the stated pid is not this command's process or one above it";
            case null:
                return "the stated pid could not be tested";
        }

        switch (c.Services.OwnerProof?.NoClaudeOnLine())
        {
            case false:
                return "a Claude process is on this command's line";
            case null:
                return "this command's process line could not be read";
        }

        var nearest = c.Proved().Nearest;
        if (nearest.Kind == Ah.Mesh.NearestKind.Member)
        {
            return $"this command runs under member {nearest.Member}";
        }

        if (nearest.Kind == Ah.Mesh.NearestKind.Unavailable)
        {
            return "this command's process line could not be read";
        }

        var status = c.Services.Hierarchy.Status;
        var dirs = new[] { c.Dir, c.MainDir }.Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.Ordinal);
        return dirs.Any(d => status.SessionPidsOf(d!).Any(r => r.Key == session && r.Value != pid && c.PidAlive(r.Value)))
            ? $"session {session} is recorded for another live process"
            : null;
    }

    /// <summary>
    /// The latest row of this session id whose process is gone. Roster rows record no process start time, so a row whose pid is
    /// alive (a concurrent fork of the conversation, or a reused pid) is never adopted.
    /// </summary>
    private static JsonValue? RowForDeadSession(RosterContext c, IEnumerable<string> dirs, string sessionId)
    {
        JsonValue? found = null;
        foreach (var home in dirs)
        {
            foreach (var row in c.Services.Hierarchy.Roster.LatestRoster(home))
            {
                if (row.Member("session_id") is { IsText: true } sid && sid.AsString() == sessionId
                    && row.Member("pid") is { IsNumber: true } p && !c.PidAlive(p.AsNumber()))
                {
                    found = row;
                }
            }
        }

        return found;
    }

    /// <summary>A row synthesized from the team member holding this herdr pane; <c>AH_MEMBER_NAME</c>, when set, must name that member.</summary>
    private static JsonValue? RowForPane(RosterContext c, string dir, string paneId)
    {
        var located = c.Services.Roster.LocateSession(dir, c.Homes, c.TeamArg, c.TeamDefaultExplicit, paneId);
        if (located.Get("member") is not { IsMap: true } member)
        {
            return null;
        }

        var name = member.Member("name") is { IsText: true } n ? n.AsString() : null;
        if (c.EnvText(Ah.Mesh.MeshModule.MemberMarkerEnv) is { } claimed && claimed != name)
        {
            return null;
        }

        return new JsonObject
        {
            ["status"] = "up",
            ["role"] = member.Member("role") ?? JsonValue.Null,
            ["session_id"] = RosterJson.Text(c.EnvText("CLAUDE_CODE_SESSION_ID")),
        };
    }

    /// <summary><c>env || fallback || null</c> for two possibly-text values.</summary>
    private static JsonValue FirstText(string? env, JsonValue? fallback) =>
        env is not null ? JsonValue.FromString(env) : RosterJson.Truthy(fallback);

    private static JsonObject Pair(params (string Key, JsonValue Value)[] pairs)
    {
        var o = new JsonObject();
        foreach (var (key, value) in pairs)
        {
            o[key] = value;
        }

        return o;
    }
}
