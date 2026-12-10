using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Platform;

namespace Ah.Cli.Verbs.Msg;

internal sealed partial class MsgCommand
{
    /// <summary>What an allowed decision write records of its caller.</summary>
    private sealed record DecisionStamp(string AnsweredBy, string RecordedBy, string Caller, string? SurrogateClass);

    /// <summary>
    /// Proves who is running a decision verb before the decision log is read, from this process's own ancestry. The audit row is
    /// appended before the outcome is acted on; a refusal, or an audit that cannot be written, writes nothing and gives exit 3.
    /// </summary>
    private DecisionStamp? ProveDecisionCaller(DecisionAction action, string dir, string runId, string? id, string? choice, string logPath, out int exit)
    {
        exit = 0;
        var canonical = PlatformModule.CanonicalAhHome(_env, _graph.Io.Files);
        if (!canonical.Accepted)
        {
            exit = RefuseDecisionProof(action, id, DecisionProof.HomeUnresolved, canonical.Reason, _teamArg);
            return null;
        }

        var envHome = PlatformModule.ResolveHomePath(_graph.Io.Files, _env.AhHome) ?? _env.AhHome;
        // a home the user trusted with `ahd home trust` counts as the canonical home here (ah2-760)
        if (envHome != canonical.Home && !_graph.Trust.IsTrusted(TrustFile.Homes, envHome))
        {
            var mismatch = AuditDecision(canonical.Home, action, runId, _teamArg, id, choice, "unclassified", NoCaller, DecisionProof.HomeMismatch, _env.AhHome);
            exit = RefuseDecisionProof(action, id, mismatch is null ? DecisionProof.HomeMismatch : DecisionProof.AuditUnwritable, mismatch, _teamArg);
            return null;
        }

        var who = ResolveDecisionCaller();
        var team = _teamArg;
        var memberOfAnchorTeam = team is not null && who.OrchestratorPids.Count > 0 && IsMemberOfTeam(dir, who.OrchestratorPids, team);
        var teamDirIsThisDir = who.TeamHierDir is { Length: > 0 } && Path.GetFullPath(who.TeamHierDir) == Path.GetFullPath(dir);
        var verdict = DecisionProof.Judge(who.Class, team, memberOfAnchorTeam, teamDirIsThisDir);
        var code = verdict.Code;
        string? surrogateClass = null;
        if (code is null && verdict.Caller is "top-orchestrator" or "deputy-chief" && action == DecisionAction.Answer)
        {
            if (id is not null && ParkedIsDangerous(logPath, id))
            {
                code = DecisionProof.DangerousNeedsUser;
            }
            else if (_opts.Text("surrogate") is { } asked)
            {
                if (!DecisionProof.IsDelegableClass(asked))
                {
                    code = "surrogate-not-allowed: class";
                }
                else if (!SurrogateConfirmed(dir, verdict.Caller == "deputy-chief" ? RecordedOrchestratorSession(dir, team) : who.SessionId))
                {
                    code = "surrogate-not-allowed: authority";
                }
                else
                {
                    surrogateClass = asked;
                }
            }
        }

        var failure = AuditDecision(canonical.Home, action, runId, team, id, choice, verdict.Caller, who, code, null);
        if (failure is not null)
        {
            exit = RefuseDecisionProof(action, id, DecisionProof.AuditUnwritable, failure, team);
            return null;
        }

        if (code is not null)
        {
            // ah2-1470: a refusal caused by a directory mismatch names both directories and the --cwd that resolves to the team's
            var dirDetail = code == DecisionProof.NotTheRunOrchestrator && who.TeamHierDir is { Length: > 0 } teamDir && !teamDirIsThisDir
                ? $"--cwd {Where} resolves to {Path.GetFullPath(dir)}, but your team {DecisionProof.TeamOf(who.Class.Detail) ?? team} is recorded under {Path.GetFullPath(teamDir)}; run with --cwd {Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(teamDir).TrimEnd(Path.DirectorySeparatorChar)))}"
                : null;
            exit = RefuseDecisionProof(action, id, code, dirDetail, team);
            return null;
        }

        return new DecisionStamp(surrogateClass is null ? "user" : "surrogate", verdict.RecordedBy, verdict.Caller, surrogateClass);
    }

    private DecisionCaller ResolveDecisionCaller()
    {
        if (_decisionCaller?.Invoke() is { } supplied)
        {
            return supplied;
        }

        var table = PlatformModule.CreateProcessTable(_graph.Runner);
        var principal = Principal;
        var facts = new DaemonCutoverFacts(_graph, table, ProofHierarchyDirs);
        var classified = CutoverCallers.Classify(principal, facts, _teamArg);
        // ah2-885: the chief beside a deputy holds chief@T; its session and team directory are found through that claim as through orchestrator@T
        var orchestrating = principal.Sessions.Where(s => s.Addresses.Any(a => a.StartsWith("orchestrator@", StringComparison.Ordinal) || a.StartsWith("chief@", StringComparison.Ordinal))).ToList();
        var team = DecisionProof.TeamOf(classified.Detail);
        string[] claims = [HierarchyModule.OrchestratorAddress(team), HierarchyModule.ChiefAddress(team)];
        var holder = orchestrating.FirstOrDefault(s => s.Addresses.Any(claims.Contains));
        var session = holder?.SessionId;
        var teamDir = team is not null && session is not null
            && holder!.Addresses.Where(claims.Contains).Select(a => facts.TeamFileEntry(session, a)).FirstOrDefault(e => e is { Length: > 0 }) is { } entry
            ? CutoverCallers.HierDirOf(entry, team) : null;
        var pid = Environment.ProcessId;
        return new DecisionCaller(classified, [.. orchestrating.Select(s => s.Pid)], session, pid, table.StartTime(pid), table.Tty(pid) is { Length: > 0 } tty ? tty : null, teamDir);
    }

    /// <summary>The hierarchy directories the member-row test reads: this one, the index of known ones, and those the live registrations name.</summary>
    private IReadOnlyList<string> ProofHierarchyDirs()
    {
        var dirs = new List<string> { HierarchyDir };
        dirs.AddRange(Hier.Status.KnownHierarchyDirs());
        foreach (var registration in _graph.Mailbox.LiveRegistrations())
        {
            if (registration.Get("team_files") is { IsMap: true } files)
            {
                foreach (var key in files.AsObject().Keys)
                {
                    if (files.AsObject().Get(key) is { IsText: true } path && Path.GetDirectoryName(Path.GetDirectoryName(path.AsString())) is { Length: > 0 } dir)
                    {
                        dirs.Add(dir);
                    }
                }
            }
        }

        return [.. dirs.Distinct(StringComparer.Ordinal)];
    }

    private bool IsMemberOfTeam(string dir, IReadOnlyList<int> pids, string team) =>
        RosterCore.ReadTeamRecord(dir, team) is { IsMap: true } record
        && record.AsObject().Get("members") is { IsArray: true } members
        && members.AsArray().Any(m => m.IsMap && pids.Any(p => DaemonCutoverFacts.NamesPid(m.AsObject(), p)));

    /// <summary>Whether any parked line with <paramref name="id"/> is dangerous; a log that cannot be read whole counts as dangerous.</summary>
    private bool ParkedIsDangerous(string logPath, string id)
    {
        try
        {
            var read = Hier.Decisions.ReadDecisions(logPath);
            if (read["skipped"] is { IsNumber: true } skipped && skipped.AsNumber() > 0)
            {
                return true;
            }

            return read["decisions"].AsArray().Any(line =>
                line.Member("kind") is { IsText: true } kind && kind.AsString() == "parked"
                && line.Member("id") is { IsText: true } have && have.AsString() == id
                && !(line.Member("dangerous") is { IsBool: true } dangerous && !dangerous.AsBool()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>The <c>time</c> of the parked line <paramref name="id"/> in the decision log, or null when it has none or the log cannot be read.</summary>
    private string? ParkedDecisionTime(string logPath, string id)
    {
        try
        {
            return Hier.Decisions.ReadDecisions(logPath)["decisions"].AsArray()
                .Where(line => line.Member("kind") is { IsText: true } kind && kind.AsString() == "parked" && line.Member("id") is { IsText: true } have && have.AsString() == id)
                .Select(line => line.Member("time") is { IsText: true } time ? time.AsString() : null)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// deputy-parity §4.1: the id of the newest message from <c>chief@team</c>, created after <paramref name="after"/>, in a box of
    /// <paramref name="team"/> this caller holds; null for none. The sender was proved when the entry was stored.
    /// </summary>
    private string? ChiefRelayEntry(string team, string after)
    {
        try
        {
            var entries = Me().Where(b => b.Address.EndsWith("@" + team, StringComparison.Ordinal)).SelectMany(b => _graph.Mailbox.ReadEntries(b.Dir).Entries).ToList();
            return HierarchyModule.RelayChiefEntry(entries, team, after);
        }
        catch (Exception e) when (e is MailFailure or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Whether the run anchor's grant is <c>surrogate</c> and the Orchestrator's recorded Authority answer confirms it, by the resolver <c>whoami</c> uses.</summary>
    private bool SurrogateConfirmed(string dir, string? session) =>
        HierarchyModule.ReadAuthority(Hier, _graph.Io.Files, dir, _teamArg, session).Mode == "surrogate";

    /// <summary>
    /// The session the record of <paramref name="team"/> names as its Orchestrator, the one the user answered Authority in: a deputy on
    /// duty's surrogate grant is read for it, as <c>whoami</c> reads it (adr-58). Null when the record names none.
    /// </summary>
    private string? RecordedOrchestratorSession(string dir, string? team) =>
        team is not null && RosterCore.ReadTeamRecord(dir, team).Member("orchestrator")?.Member("session_id") is { IsText: true } session && session.AsString().Length > 0
            ? session.AsString()
            : null;

    /// <summary>The caller of an attempt refused before its caller was classified.</summary>
    private static readonly DecisionCaller NoCaller = new(new CutoverCaller(CutoverCallerKind.Unknown, "not classified: the environment's home is not the canonical home"), [], null, Environment.ProcessId, null, null);

    /// <summary>Appends the attempt's row to <c>decision-audit.jsonl</c> under <paramref name="home"/>, the canonical home; <paramref name="envHome"/> is the home the environment named, when it differed.</summary>
    private string? AuditDecision(string home, DecisionAction action, string runId, string? team, string? id, string? choice, string caller, DecisionCaller who, string? code, string? envHome)
    {
        var detail = new JsonObject
        {
            ["pid"] = (double)who.Pid,
            ["pid_start"] = who.PidStart is null ? JsonValue.Null : who.PidStart,
            ["nearest_session"] = who.SessionId is null ? JsonValue.Null : who.SessionId,
            ["tty"] = who.Tty is null ? JsonValue.Null : who.Tty,
        };
        var row = new JsonObject
        {
            ["at"] = _graph.Io.Clock.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["action"] = action == DecisionAction.Add ? "add" : "answer",
            ["run"] = runId,
            ["team"] = team is null ? JsonValue.Null : team,
            ["decision"] = id is null ? JsonValue.Null : id,
            ["choice"] = choice is null ? JsonValue.Null : choice,
            ["caller"] = caller,
            ["caller_detail"] = detail,
            ["proof"] = who.Class.Detail,
            ["outcome"] = code is null ? "allowed" : "refused: " + code,
        };
        if (envHome is not null)
        {
            row["env_home"] = envHome;
        }

        return AuditLog.Append(DecisionProof.AuditPath(home), row);
    }

    /// <summary>Refuses a decision write the caller may not make: the reason on standard output as JSON, the sentence on standard error, exit 3.</summary>
    private int RefuseDecisionProof(DecisionAction action, string? id, string code, string? detail, string? team)
    {
        var refused = new JsonObject { ["refused"] = true, ["reason"] = code };
        string text;
        if (code == DecisionProof.DangerousNeedsUser && id is not null)
        {
            var command = $"ah msg decision answer {id} --choice <letter> --team {team ?? "<team>"} --cwd {Where}";
            refused["command"] = command;
            text = $"ah: decision {id} is dangerous, so only the user may answer it ({code}). Run this in your own terminal: {command}";
        }
        else if (action == DecisionAction.Answer)
        {
            text = $"ah: only the user, or the run's Orchestrator recording the user's answer, may answer decision {id} ({code})";
        }
        else
        {
            text = $"ah: only the user, or the run's Orchestrator, may add a decision ({code})";
        }

        if (detail is not null)
        {
            text += $": {detail}";
        }

        refused["detail"] = text;
        _out.Json(refused);
        _out.Note(text);
        return 3;
    }
}
