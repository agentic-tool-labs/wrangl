using System.Text;
using Ah.Abstractions;
using Ah.Codex;
using Ah.Core.Json;
using Ah.Core.Text;
using Ah.Core.Time;

namespace Ah.Commands;

/// <summary>A member's tmp as made at spawn: the real directory, the alias exported as <c>TMPDIR</c> (empty when none), and the kind.</summary>
internal sealed record PreparedTmp(string Root, string Alias, string Kind, string? Reason = null)
{
    /// <summary>Whether a directory was made; false for a resume that went on without one.</summary>
    internal bool Made => Reason is null;

    /// <summary>What the member's team-file row records: its path, or <c>none (reason)</c>.</summary>
    internal string Recorded => Made ? Root : $"none ({Reason})";

    /// <summary>The <c>TMPDIR</c> a Claude member exports: the short alias, else the real directory (a long path still beats the system default, which the write gate does not allow).</summary>
    internal string Export => Alias.Length > 0 ? Alias : Root;
}

/// <summary>
/// The per-member tmp directory: made at spawn when the team's grants are in force, recorded in the grants document, and removed
/// when a close of the member verifies (a <c>_dismissed/</c> entry an older version left is deleted 72 hours on by the next spawn,
/// dismissal or scratch sweep). A Claude
/// member's tmp is the real directory <c>&lt;ah home&gt;/t/&lt;key&gt;</c>, outside every checkout; a Codex
/// member's is the adapter's own directory. A record an older version made names
/// <c>&lt;team home&gt;/tmp/&lt;team&gt;/&lt;member&gt;</c> (or <c>&lt;team home&gt;/tmp/&lt;member&gt;</c>) with a link under the ah home; it keeps working and is removed the same way.
/// </summary>
internal static class MemberTmp
{
    /// <summary>The longest alias path, in bytes, that leaves room for a socket file name under the 104-byte limit.</summary>
    internal const int AliasBudget = 60;

    /// <summary>How long a dismissed tmp, or the tmp of a team with no live member, is kept before a sweep deletes it.</summary>
    internal static readonly TimeSpan Retention = TimeSpan.FromHours(72);

    /// <summary>The bytes a close of <paramref name="members"/> would remove: the recorded tmp sizes added up.</summary>
    internal static long PlanBytes(RosterContext c, IEnumerable<string> members) =>
        members.Select(m => Describe(c, m)?.Get("size_bytes")).Where(s => s is { IsNumber: true }).Sum(s => (long)s!.Value.AsNumber());

    internal static string TmpRoot(RosterContext c) => NodePath.Join(c.TeamHome, "tmp");

    internal static string AliasRoot(RosterContext c) => NodePath.Join(c.Services.Environment.AhHome, "t");

    /// <summary>The alias names a member's tmp may take, shortest first: 8, 12 and 16 hex characters of SHA-256(team id, 0, member).</summary>
    internal static IReadOnlyList<string> Keys(string teamId, string member) => Ah.Launch.LaunchModule.MemberTmpKeys(teamId, member);

    private static string TeamId(RosterContext c)
    {
        var record = c.Services.Roster.ReadTeamRecord(c.Dir, c.TeamFile);
        return record.Member("team_id") is { IsText: true } id ? id.AsString() : TeamName(c);
    }

    private static string TeamName(RosterContext c) => TeamDirName(c, c.TeamFile);

    /// <summary>The directory name of <paramref name="team"/> under the tmp root: the stem of its team file, unique within a team home.</summary>
    internal static string TeamDirName(RosterContext c, string? team) =>
        Path.GetFileNameWithoutExtension(c.Services.Roster.TeamPath(c.TeamHome, team));

    /// <summary>The directory that holds this team's member tmp directories and its <c>_dismissed/</c>.</summary>
    internal static string TeamRoot(RosterContext c) => NodePath.Join(TmpRoot(c), TeamName(c));

    private static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    /// <summary>
    /// The tmp a member about to launch gets, made now (<paramref name="create"/>) or only named. Every Claude member whose team home is in a
    /// git repository gets one, a real directory under the alias root (outside every checkout, so nothing is made in the repository), and
    /// the member's grants need no document. When it cannot be made a new spawn is refused; a <paramref name="resume"/> (or a create, once its preflight passed) goes on without it and the result says why
    /// (<see cref="PreparedTmp.Reason"/>). Null for a Codex member whose team has no grants in force, and for a dry run with no scratch operations.
    /// </summary>
    internal static PreparedTmp? Prepare(RosterContext c, string member, bool codex, bool create, List<string> warnings, bool resume = false, bool onCreate = false)
    {
        var services = c.Services;
        if (codex)
        {
            return WorkTreeAssignment.Active(c)
                ? new PreparedTmp(CodexModule.MemberTmpDir(services.Environment.AhHome, TeamName(c), member), string.Empty, "codex")
                : null;
        }

        var aliasRoot = AliasRoot(c);
        var keys = Keys(TeamId(c), member);
        var path = NodePath.Join(aliasRoot, keys[0]);
        if (services.Scratch is not { } scratch)
        {
            return create ? Fail(c, member, path, "scratch operations are not available", resume, onCreate, warnings) : null;
        }

        if (!create)
        {
            return new PreparedTmp(path, path, "claude");
        }

        try
        {
            SweepAll(c, scratch);
            if (!scratch.InGitRepository(c.TeamHome))
            {
                warnings.Add($"{member}: no member tmp, so it keeps the TMPDIR it inherits: {IRosterScratch.NotGitRepository}");
                return new PreparedTmp(string.Empty, string.Empty, "none", IRosterScratch.NotGitRepository);
            }

            var made = scratch.MakeMemberDirectory(aliasRoot, keys);
            if (Bytes(made) > AliasBudget)
            {
                warnings.Add($"{member}: TMPDIR {made} is longer than {AliasBudget} bytes, so a socket made in it may not fit");
            }

            return new PreparedTmp(made, made, "claude");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return Fail(c, member, path, e.Message, resume, onCreate, warnings);
        }
    }

    private static PreparedTmp Fail(RosterContext c, string member, string path, string reason, bool resume, bool onCreate, List<string> warnings)
    {
        var message = $"cannot create member tmp {path}: {reason}";
        if (resume)
        {
            warnings.Add($"{member}: {message}; {(onCreate ? "started" : "resumed")} with no TMPDIR");
            return new PreparedTmp(string.Empty, string.Empty, "none", reason);
        }

        throw c.Refuse(
            new JsonObject { ["refused"] = "member-tmp", ["member"] = member, ["path"] = path, ["detail"] = reason, ["message"] = message },
            message);
    }

    /// <summary>The tmp path <paramref name="member"/>'s team-file row records, or null.</summary>
    private static string? RowTmp(RosterContext c, string member) =>
        c.Services.Roster.ReadTeamRecord(c.Dir, c.TeamFile).Member("members") is { IsArray: true } list
            ? list.AsArray().Where(m => m.Member("name") is { IsText: true } n && n.AsString() == member)
                .Select(m => m.Member("tmp") is { IsText: true } t ? t.AsString() : null).FirstOrDefault()
            : null;

    private static void SweepAll(RosterContext c, IScratchDirectories scratch)
    {
        var now = c.Services.Clock.UtcNow;
        scratch.SweepDismissed(c.TeamHome, TeamRoot(c), now, Retention);
        scratch.SweepDismissed(c.TeamHome, TmpRoot(c), now, Retention);
    }

    /// <summary>The <c>set_tmp</c> value of an assign for <paramref name="tmp"/>.</summary>
    internal static JsonObject Record(PreparedTmp tmp) =>
        new() { ["root"] = tmp.Root, ["alias"] = tmp.Alias, ["kind"] = tmp.Kind };

    /// <summary>The recorded tmp of <paramref name="member"/>: its path, size in bytes and kind; null when none is recorded.</summary>
    internal static JsonObject? Describe(RosterContext c, string member)
    {
        if (WorkTreeAssignment.RecordedTmp(c, member) is not { } tmp)
        {
            return null;
        }

        var size = c.Services.Scratch is { } scratch ? SafeSize(scratch, tmp.Root) : null;
        return new JsonObject
        {
            ["path"] = tmp.Root,
            ["kind"] = tmp.Kind,
            ["size_bytes"] = size is null ? JsonValue.Null : JsonValue.FromNumber(size.Value),
        };
    }

    private static long? SafeSize(IScratchDirectories scratch, string path)
    {
        try
        {
            return scratch.Size(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Dismisses <paramref name="member"/>'s tmp: removes its directory under the alias root, or for an older record a team-home tmp (never one outside the team's tmp root) and its alias while it still
    /// points there, and sweeps what was dismissed more than 72 hours ago. A Codex tmp is the adapter's and is left alone.
    /// Returns what became of it (<see cref="TmpCleanup"/>), with a warning when something could not be done.
    /// </summary>
    /// <remarks>
    /// ah2-1550: <paramref name="rowTmp"/> is the tmp the member's row recorded and <paramref name="teamId"/> the team id, both read before
    /// a dismiss or disband dropped that row (and perhaps the team file).
    /// </remarks>
    internal static TmpCleanup Dismiss(RosterContext c, string member, string? rowTmp = null, string? teamId = null)
    {
        var services = c.Services;
        if (services.Scratch is not { } scratch)
        {
            return TmpCleanup.Absent;
        }

        var top = TmpRoot(c);
        string? judged = null;
        try
        {
            var realTop = services.Files.Exists(top) ? services.Files.RealPath(top) : top;
            // a team with no grants row records no tmp: the member's directory at its spawn path is still its own (b435)
            var spawned = NodePath.Join(realTop, TeamName(c), member);
            var keys = Keys(teamId ?? TeamId(c), member);
            var keyed = NodePath.Join(AliasRoot(c), keys[0]);
            var tmp = WorkTreeAssignment.RecordedTmp(c, member)
                ?? (services.Files.Exists(NodePath.Join(TeamRoot(c), member))
                    ? new Ah.Config.GrantTmp(spawned, keys.Select(k => NodePath.Join(AliasRoot(c), k)).FirstOrDefault(a => scratch.AliasTarget(a) == spawned) ?? string.Empty, "claude")
                    : (rowTmp ?? RowTmp(c, member)) == keyed ? new Ah.Config.GrantTmp(keyed, keyed, "claude") : null);
            if (tmp is null || tmp.Kind == "none")
            {
                return TmpCleanup.Absent;
            }

            judged = tmp.Root;

            if (tmp.Kind != "claude")
            {
                return new TmpCleanup("not-ours", null, tmp.Root, null);
            }

            if (Path.GetDirectoryName(tmp.Root) == AliasRoot(c).TrimEnd('/'))
            {
                var (stopped, left) = StopProcesses(c, member, tmp.Root);
                // measured before removal, and only for a real directory: a link is never walked
                long? aliasBytes = services.Files.Stat(tmp.Root, followSymlinks: false) is { Kind: FileKind.Directory } ? scratch.Size(tmp.Root) : null;
                var removed = scratch.RemoveMemberDirectory(AliasRoot(c), tmp.Root);
                SweepAll(c, scratch);
                return (removed ? new TmpCleanup("removed", aliasBytes, tmp.Root, null) : TmpCleanup.Absent) with { Stopped = stopped, Left = left };
            }

            long? bytes = services.Files.Stat(tmp.Root, followSymlinks: false) is { Kind: FileKind.Directory } ? scratch.Size(tmp.Root) : null;

            var parent = Path.GetDirectoryName(tmp.Root);
            string? root = null;
            if (Path.GetFileName(tmp.Root) == member)
            {
                if (parent == NodePath.Join(realTop, TeamName(c)))
                {
                    root = TeamRoot(c);
                }
                else if (parent == realTop)
                {
                    root = top;
                }
            }

            if (root is null)
            {
                return new TmpCleanup("not-ours", null, tmp.Root, $"the tmp of {member} ({tmp.Root}) is not under {TeamRoot(c)}; it was left in place");
            }

            if (tmp.Alias.Length > 0 && scratch.AliasTarget(tmp.Alias) is { } target && target == tmp.Root)
            {
                scratch.RemoveAlias(AliasRoot(c), tmp.Alias);
            }

            var dismissed = scratch.Dismiss(c.TeamHome, root, member, services.Clock.UtcNow);
            SweepAll(c, scratch);
            return dismissed is not null ? new TmpCleanup("removed", bytes, tmp.Root, null) : TmpCleanup.Absent;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new TmpCleanup($"failed {e.Message}", null, judged, $"the tmp of {member} was not dismissed: {e.Message}");
        }
    }

    private const int SigTerm = 15;

    private const int SigKill = 9;

    /// <summary>
    /// ah2-888 C1: records, for each member row about to be closed, the processes below its harness process with each one's start
    /// time. The harness process is the row's <c>pid</c> when it still started at the row's <c>pid_start</c>, else the process
    /// recorded for the row's session when that one started then. A member with neither, or a table that cannot be read, is recorded as not attributable (null).
    /// It never throws: a failed read is a member that is not attributable.
    /// <paramref name="keepUnreadStarts"/> (dismiss-mcp AM1): keep a process whose start time cannot be read, with a null start, instead of dropping it.
    /// </summary>
    internal static void SnapshotDescendants(RosterContext c, IReadOnlyList<JsonValue> closable, bool keepUnreadStarts = false)
    {
        foreach (var row in closable.Where(static m => m.IsMap))
        {
            if (MemberPlanning.Text(row.Member("name")) is not { Length: > 0 } name)
            {
                continue;
            }

            try
            {
                c.HarnessDescendants[name] = c.Services.Callers?.ProcessTable is { } table && HarnessPid(c, table, row) is { } pid && table.Descendants(pid) is { } below
                    ? below.Select(n => (n.Pid, Start: table.StartTime(n.Pid))).Where(p => keepUnreadStarts || p.Start is not null).ToDictionary(static p => p.Pid, static p => p.Start!)
                    : null;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                c.HarnessDescendants[name] = null;
            }
        }
    }

    private static int? HarnessPid(RosterContext c, IProcessTable table, JsonValue row)
    {
        var start = MemberPlanning.Text(row.Member("pid_start"));
        if (row.Member("pid") is { IsNumber: true } recorded && start is { Length: > 0 }
            && Ah.Core.Time.ProcessIdentity.Same(table, (long)recorded.AsNumber(), start))
        {
            return (int)recorded.AsNumber();
        }

        // Amendment 1 C1a: a session_pids row holds no start time, so its pid is taken only when it started at the row's pid_start;
        // a pid that cannot be checked may be another process by now.
        if (start is not { Length: > 0 } || MemberPlanning.Text(row.Member("session_id")) is not { Length: > 0 } session)
        {
            return null;
        }

        foreach (var dir in c.Homes)
        {
            foreach (var pair in c.Services.Hierarchy.Status.SessionPidsOf(dir))
            {
                if (pair.Key == session && Ah.Core.Time.ProcessIdentity.Same(table, pair.Value, start))
                {
                    return (int)pair.Value;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Stops the processes whose working directory is inside the member's tmp <paramref name="tmpRoot"/> (private to it, 0700):
    /// TERM, up to 3 s re-checking each by pid and start time, then KILL. A process outside the tmp is never signalled, and is listed
    /// only when the member started it: it was below the member's harness process before the close (<see cref="SnapshotDescendants"/>)
    /// and is still alive with the same start time. With no such reading, the processes in the member's work tree are counted in one
    /// line and none is listed. One that cannot be signalled is listed, never retried. A listing that cannot be read stops nothing.
    /// </summary>
    private static (List<JsonObject> Stopped, List<JsonObject> Left) StopProcesses(RosterContext c, string member, string tmpRoot)
    {
        var stopped = new List<JsonObject>();
        var left = new List<JsonObject>();
        var callers = c.Services.Callers;
        if (callers?.ProcessTable is not { } table || table.Cwds() is not { } cwds)
        {
            left.Add(new JsonObject { ["kind"] = "process", ["why"] = "cwd-unknown" });
            return (stopped, left);
        }

        var tmp = RealDir(c, tmpRoot);
        var tree = WorkTreeAssignment.RecordedRootOf(c, member) is { Length: > 0 } root ? RealDir(c, root) : null;
        var self = Environment.ProcessId;
        var spare = new HashSet<int>(table.Ancestors(self) ?? []) { self };
        var targets = new Dictionary<int, (string? Start, string? Command, string Path)>();
        var started = c.HarnessDescendants.TryGetValue(member, out var below) ? below : null;
        var unattributed = 0;
        foreach (var (pid, path) in cwds)
        {
            var cwd = path.TrimEnd('/') + "/";
            if (spare.Contains(pid) || targets.ContainsKey(pid))
            {
                continue;
            }

            if (cwd.StartsWith(tmp, StringComparison.Ordinal))
            {
                // a process with no start time has exited since the listing: nothing to stop or report
                if (table.StartTime(pid) is { } start)
                {
                    targets[pid] = (start, table.Command(pid), path);
                }
            }
            else if (started is null && tree is not null && cwd.StartsWith(tree, StringComparison.Ordinal))
            {
                unattributed++;
            }
        }

        // ah2-888 C1: by descent, never by where it runs: the work tree may hold every other session of the repository
        foreach (var (pid, startedAt) in started ?? new Dictionary<int, string>())
        {
            if (!spare.Contains(pid) && !targets.ContainsKey(pid) && ProcessStart.IsSame(ProcessStart.Compare(table, pid, startedAt)))
            {
                var row = new JsonObject { ["kind"] = "process", ["pid"] = pid, ["why"] = "started by the member, still running outside its tmp" };
                if (cwds.FirstOrDefault(p => p.Pid == pid) is { } at)
                {
                    row["path"] = at.Path;
                }

                left.Add(row);
            }
        }

        if (unattributed > 0)
        {
            left.Add(new JsonObject { ["kind"] = "process", ["why"] = $"{unattributed} process(es) run in the member's work tree and could not be attributed to it: no live harness process was on record before the close" });
        }

        bool Alive(int pid) => ProcessStart.IsSame(ProcessStart.Compare(table, pid, targets[pid].Start));
        void Leave(int pid, string why) =>
            left.Add(new JsonObject { ["kind"] = "process", ["pid"] = pid, ["path"] = targets[pid].Path, ["why"] = why });

        var termed = new List<int>();
        foreach (var pid in targets.Keys)
        {
            if (!Alive(pid))
            {
                Leave(pid, "its start time changed since the listing; not signalled");
            }
            else if (!callers.SignalProcess(pid, SigTerm))
            {
                Leave(pid, "TERM could not be sent");
            }
            else
            {
                termed.Add(pid);
            }
        }

        var sleeper = c.Services.Panes?.Sleeper;
        for (var waited = 0; waited < 3000 && termed.Any(Alive); waited += 250)
        {
            if (sleeper is not null)
            {
                sleeper.Sleep(TimeSpan.FromMilliseconds(250));
            }
            else
            {
                Thread.Sleep(250);
            }
        }

        foreach (var pid in termed)
        {
            var signal = "TERM";
            if (Alive(pid))
            {
                if (!callers.SignalProcess(pid, SigKill))
                {
                    Leave(pid, "it outlived TERM and KILL could not be sent");
                    continue;
                }

                signal = "KILL";
            }

            stopped.Add(new JsonObject { ["pid"] = pid, ["command"] = targets[pid].Command is { } command ? command : JsonValue.Null, ["signal"] = signal });
        }

        return (stopped, left);
    }

    /// <summary>A directory's real path with one trailing slash, for a prefix match that <c>/a/b-other</c> does not pass.</summary>
    private static string RealDir(RosterContext c, string path)
    {
        try
        {
            path = c.Services.Files.Exists(path) ? c.Services.Files.RealPath(path) : path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the recorded path is matched as written
        }

        return path.TrimEnd('/') + "/";
    }
}

/// <summary>
/// What a dismiss did with a member's tmp: <c>removed</c> (with its size before removal), <c>absent</c>, <c>not-ours</c> or
/// <c>failed &lt;message&gt;</c>; <see cref="Path"/> is the tmp it judged, and <see cref="Warning"/> the warning the dismiss reports.
/// </summary>
internal sealed record TmpCleanup(string Tmp, long? Bytes, string? Path, string? Warning)
{
    internal static readonly TmpCleanup Absent = new("absent", null, null, null);

    /// <summary>The processes stopped in the tmp before its removal: pid, command and the last signal sent.</summary>
    internal IReadOnlyList<JsonObject> Stopped { get; init; } = [];

    /// <summary>The processes found but not stopped (in the work tree, not signalable, or a listing that could not be read).</summary>
    internal IReadOnlyList<JsonObject> Left { get; init; } = [];

    /// <summary>Whether the tmp stays where it was for a reason the member did not choose (removal failed, or it lies outside the team's tmp root), or a process was left.</summary>
    internal bool LeftBehind => Warning is not null || Left.Count > 0;

    /// <summary>What was left behind, for the one plain-text line.</summary>
    internal string LeftText(string member) =>
        string.Join("; ", (Warning is not null ? [$"{Path ?? $"the tmp of {member}"} ({Tmp})"] : Array.Empty<string>())
            .Concat(Left.Select(p => $"{(p.Get("pid") is { IsNull: false } pid ? $"pid {pid.AsNumber()}" : "processes")} ({p.Get("why")!.Value.AsString()})")));

    /// <summary>The <c>cleanup</c> block of a dismiss result.</summary>
    internal JsonObject Json(string member)
    {
        var json = new JsonObject { ["tmp"] = Tmp };
        if (Bytes is { } bytes)
        {
            json["tmp_bytes"] = bytes;
        }

        var stopped = new JsonArray();
        stopped.AddRange(Stopped.Select(static s => (JsonValue)s));
        json["stopped"] = stopped;
        var left = new JsonArray();
        if (Warning is not null)
        {
            var entry = new JsonObject { ["kind"] = "path" };
            if (Path is not null)
            {
                entry["path"] = Path;
            }

            entry["why"] = Warning;
            left.Add(entry);
        }

        left.AddRange(Left.Select(static p => (JsonValue)p));
        json["left_behind"] = left;
        return json;
    }
}
