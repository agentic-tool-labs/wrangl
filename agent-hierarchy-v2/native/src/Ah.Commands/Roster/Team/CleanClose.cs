using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ah.Core.Json;

namespace Ah.Commands;

/// <summary>
/// The clean-close token: a plan of closing members that all hold no unfiled work carries it, whoever holds the authority of the
/// run, and the permission hook lets a close with it through unasked. The hook only recognises its form (<see cref="Prefix"/> and 16 hex digits);
/// this class decides. A member is clean only when it is released, idle, has nothing queued, has finished its stream and has nothing
/// on its work tree that is not already on a non-backup <c>origin</c> ref. The token's digest covers each member's state, so the
/// close re-reads everything and refuses any token that is not the plan's.
/// </summary>
internal static partial class CleanClose
{
    internal const string Prefix = "cc1-";

    internal sealed record Member(string Name, JsonValue Row, ReleaseGate.Verdict? Verdict);

    /// <summary>What a plan or a close is judged on: the team, and the members that would close.</summary>
    internal sealed record Subject(string Dir, JsonValue Team, IReadOnlyList<Member> Members);

    /// <summary>
    /// The first failed condition per member (empty when every member is clean) and, when clean, the token. <paramref name="Notes"/>: what is reported and holds no
    /// one, such as unshipped commits in a local-only run (ah2-596).
    /// </summary>
    internal sealed record Reading(IReadOnlyList<string> Failures, string? Token, IReadOnlyList<string>? Notes = null);

    internal static Member MemberOf(string name, JsonValue row, ReleaseGate.Outcome release) =>
        new(name, row, release.Verdicts.FirstOrDefault(v => v.Member == name));

    internal static Reading Read(RosterContext c, Subject subject, string normalToken, DismissVerb.TeamReads? reads = null)
    {
        if (subject.Members.Count == 0)
        {
            return new Reading(["nothing to close"], null);
        }

        try
        {
            return ReadCore(c, subject, normalToken, reads);
        }
        catch (StoreUnavailableException)
        {
            // defensive: ReleaseGate holds first during an outage
            // no clean token while the store cannot answer what is queued; the normal close token still works
            return new Reading([StoreUnreadable], null);
        }
    }

    private const string StoreUnreadable = "message store cannot be read";

    private static Reading ReadCore(RosterContext c, Subject subject, string normalToken, DismissVerb.TeamReads? reads)
    {
        // what is queued or unfiled decides whether a member may close: a message store that cannot answer refuses the clean close
        using var decisions = c.Services.Hierarchy.Core.DecisionReads();
        var roster = reads?.Roster ?? c.Services.Hierarchy.Roster.AttributedRoster(subject.Dir);
        var open = reads?.Open ?? c.Services.Launch!.Streams.OpenTeamExchanges(subject.Dir, c.TeamFile, allTeams: false);
        var failures = new List<string>();
        var notes = new List<string>();
        var entries = new JsonArray();
        var pools = new Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)>(StringComparer.Ordinal);
        foreach (var member in subject.Members.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var (failure, entry) = Assess(c, subject, member, roster, open, pools);
            if (failure is not null)
            {
                failures.Add($"{member.Name}: {failure}");
            }

            if (entry.Get(LocalOnlyNote) is { IsText: true } note)
            {
                notes.Add($"{member.Name}: {note.AsString()}");
            }

            entries.Add(entry);
        }

        if (failures.Count > 0)
        {
            return new Reading(failures, null, notes);
        }

        var digest = new JsonObject { ["base"] = normalToken, ["members"] = entries };
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(JsonText.Stringify(digest, 0)));
        return new Reading([], Prefix + Convert.ToHexString(hash).ToLowerInvariant()[..16], notes);
    }

    /// <summary>
    /// The first reason the release check holds a member of the subject, or null when none is held: a member with unshipped or uncommitted
    /// work closes with a warning, and its work stays in its tree.
    /// </summary>
    internal static string? NotReleased(Subject subject)
    {
        if (subject.Members.Count == 0)
        {
            return "nothing to close";
        }

        return subject.Members.FirstOrDefault(static m => m.Verdict is not { Closable: true }) is { } held
            ? $"{held.Name}: {(held.Verdict is null ? "release check skipped" : $"release {held.Verdict.Text}")}"
            : null;
    }

    private static (string? Failure, JsonObject Entry) Assess(
        RosterContext c, Subject subject, Member member, JsonArray roster, JsonArray open,
        Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> pools)
    {
        var name = member.Name;
        var stream = MemberPlanning.Text(member.Row.Member("stream")) ?? string.Empty;
        var streamState = stream.Length == 0 ? string.Empty : MemberPlanning.Text(c.Services.Launch!.Streams.StreamsOf(subject.Team).Get(stream)?.Member("state")) ?? string.Empty;
        var tree = ReleaseGate.WorkTree(c, member.Row, name, inTeam: true, roster);
        var role = MemberPlanning.Text(member.Row.Member("role")) ?? string.Empty;
        var queued = open
            .Where(e => MemberPlanning.Text(e.Member("to_name")) == name)
            .Select(e => MemberPlanning.JsConvertText(e.Member("id")))
            .Concat(role.Length == 0 ? [] : RoleQueued(c, subject.Dir, tree, role, pools))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        // b430: a request with a report (a --part report keeps it open) that its sender acked after its last part is closed for this check
        if (queued.Count > 0)
        {
            var responses = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in ReleaseGate.ExchangesFor(c, subject.Dir, tree, pools))
            {
                if (e.Get("id") is { IsText: true } eid && e.Get("response")?.Member("path") is { IsText: true } rp)
                {
                    responses.TryAdd(eid.AsString(), rp.AsString());
                }
            }

            if (queued.Any(responses.ContainsKey))
            {
                var rows = c.Services.Hierarchy.Core.PeerRecordsWhere(new PeerQuery(Types: new HashSet<string>(StringComparer.Ordinal) { "report-acked", "reopened", "sent" }));
                queued.RemoveAll(id => responses.TryGetValue(id, out var path) && AckedAfterLastWork(c, id, path, rows));
            }
        }

        var reading = tree is null ? null : ReleaseGate.TreeState(c, tree, member.Row);
        var entry = new JsonObject
        {
            ["name"] = name,
            ["verdict"] = member.Verdict?.Status ?? string.Empty,
            ["session"] = SessionOf(c, member.Row, name, roster),
            ["head"] = reading?.Head ?? string.Empty,
            ["open"] = TeardownSupport.Strings(queued),
            ["stream"] = stream + ":" + streamState,
        };

        // b450: "ahead" (commits past the run's branch and the release) is decided by Unshipped below, which counts any non-wip origin ref
        // such as the train a --no-ff ship merged the member branch into
        // adr-102 (ah2-1328): "background-open" (idle on its own background wait, no request open) is clean too; BusyNow is not applied to it,
        // since it reads that record as waiting and would refuse it again
        if (member.Verdict is not { Status: "ready" or "not-running" or "ahead" or "background-open" })
        {
            return (member.Verdict is null ? "release check skipped" : $"release {member.Verdict.Text}", entry);
        }

        if (member.Verdict.Status == "ready" && ReleaseGate.BusyNow(c, subject.Dir, member.Row, name, roster))
        {
            return ("busy now", entry);
        }

        if (queued.Count > 0)
        {
            return ($"open request {string.Join(", ", queued)}", entry);
        }

        // ah2-755: in a lane's child team only the manager closes the stream, so a member is clean once its work is on the lane branch
        var laneBranch = LaneBranchOf(c, subject.Team);

        // lane-run3 §4 (ah2-1247): a stream of this team whose branch has landed (see Landed) is done for this check;
        // AM4.2: read only where the answer is used, at most once
        bool? landedRead = null;
        bool IsLanded() => landedRead ??= laneBranch is null && stream.Length > 0 && tree is not null && reading is { Failure: null, Head: { Length: > 0 } head }
            && Landed(c, subject, stream, tree, head);
        if (stream.Length > 0 && streamState != "done" && laneBranch is null && !IsLanded())
        {
            return ($"stream {stream} is not done{MergedIntoClause(c, subject.Team, stream)}", entry);
        }

        if (tree is null)
        {
            return (null, entry);
        }

        if (reading!.Failure is { } failure)
        {
            return ($"cannot tell if shipped: {failure}", entry);
        }

        if (reading.Dirty)
        {
            return ("work tree is dirty", entry);
        }

        if (laneBranch is not null)
        {
            return (OffLaneBranch(c, tree, laneBranch, LaneTreeOf(c, subject.Team)), entry);
        }

        if (IsLanded())
        {
            return (null, entry);
        }

        // ah2-1342: a stream member is measured against its stream's base, not the branch the main checkout happens to be on
        var streamBase = stream.Length > 0 ? MemberPlanning.Text(c.Services.Launch!.Streams.StreamsOf(subject.Team).Get(stream)?.Member("base")) : null;
        var unshipped = Ah.Hierarchy.HierarchyModule.Unshipped(c.Services.Launch!.Processes, tree, streamBase);
        if (unshipped is { Kind: Ah.Hierarchy.UnshippedKind.Commits } commits
            && c.Services.LocalOnly(c.Cwd, MemberPlanning.Text(subject.Team.Member("team")) ?? c.TeamFile))
        {
            // L3a: in a local-only run the commits are reported, and hold no one
            entry[LocalOnlyNote] = $"{commits.Text}, kept: the run is local-only";
            return (null, entry);
        }

        return (unshipped?.Text, entry);
    }

    /// <summary>
    /// lane-run3 §4.1 (ah2-1247): whether stream <paramref name="ws"/> of the subject's team has landed: its row records a branch and a base
    /// sha; <paramref name="head"/> (the member tree's HEAD) is the branch's commit and not the base sha; every branch commit is reachable
    /// (a squash merge is not) from a local branch that is the recorded base or, b673, the X of a done stream's verdict <c>merged-into:X</c>;
    /// and the lane's child team, if any, has no member rows. The verdict of a stream that is not done is not read: the gate proves it only
    /// for the run that closed the stream.
    /// </summary>
    private static bool Landed(RosterContext c, Subject subject, string ws, string tree, string head)
    {
        const string MergedInto = "merged-into:";
        var row = c.Services.Launch!.Streams.StreamsOf(subject.Team).Get(ws);
        if (MemberPlanning.Text(row?.Member("branch")) is not { Length: > 0 } branch
            || MemberPlanning.Text(row?.Member("base_sha")) is not { Length: > 0 } baseSha
            || ReleaseGate.Git(c, tree, "rev-parse", "--verify", "--quiet", "refs/heads/" + branch) is not { Ok: true } tip
            || tip.Stdout.Trim() != head || head == baseSha)
        {
            return false;
        }

        // AM4.1: only in the team's repository (the tree shares the git common dir of the team's main checkout); a standalone clone never lands
        var main = MemberPlanning.Text(subject.Team.Member("expected_root")) is { Length: > 0 } root ? root : c.Cwd;
        if (CommonDir(c, tree) is not { } mine || CommonDir(c, main) is not { } theirs || mine != theirs)
        {
            return false;
        }

        bool Holds(string? target) =>
            target is { Length: > 0 }
            && ReleaseGate.Git(c, tree, "rev-parse", "--verify", "--quiet", "refs/heads/" + target) is { Ok: true }
            && ReleaseGate.Git(c, tree, "rev-list", "--count", "refs/heads/" + branch, "--not", "refs/heads/" + target) is { Ok: true } count
            && count.Stdout.Trim() == "0";
        var mergedInto = MemberPlanning.Text(row?.Member("state")) == "done"
            && MemberPlanning.Text(row?.Member("verdict")) is { } verdict && verdict.StartsWith(MergedInto, StringComparison.Ordinal)
                ? verdict[MergedInto.Length..]
                : null;
        if (!Holds(MemberPlanning.Text(row?.Member("base"))) && !Holds(mergedInto))
        {
            return false;
        }

        var team = MemberPlanning.Text(subject.Team.Member("team")) ?? c.TeamFile ?? string.Empty;
        return c.Services.Roster.FindChildTeam(subject.Dir, team, ws) is not { } child
            || DismissVerb.Members(c.Services.Roster.ReadTeamRecord(subject.Dir, child)).Count == 0;
    }

    /// <summary>The real absolute path of <paramref name="tree"/>'s git common dir, or null when git cannot tell.</summary>
    private static string? CommonDir(RosterContext c, string tree) =>
        ReleaseGate.Git(c, tree, "rev-parse", "--git-common-dir") is { Ok: true } r && r.Stdout.Trim() is { Length: > 0 } dir
            ? c.Services.Hierarchy.Messages.RealCwd(Path.GetFullPath(Path.Combine(tree, dir)))
            : null;

    /// <summary>lane-run3 §4.4: for a stream that records a branch and a base, the clause naming stream-done as the way out once the branch is merged.</summary>
    private static string MergedIntoClause(RosterContext c, JsonValue team, string ws)
    {
        var row = c.Services.Launch!.Streams.StreamsOf(team).Get(ws);
        return MemberPlanning.Text(row?.Member("branch")) is { Length: > 0 } && MemberPlanning.Text(row?.Member("base")) is { Length: > 0 } x
            ? $"; or, once its branch is merged into {x}, run stream-done {ws} --merged-into {x} first"
            : string.Empty;
    }

    /// <summary>The entry key that carries a local-only member's unshipped-commits note into <see cref="Reading.Notes"/> and the token's digest.</summary>
    private const string LocalOnlyNote = "local_only_unshipped";

    /// <summary>
    /// Whether the newest <c>report-acked</c> row of request <paramref name="id"/> is later than the newest part of its response and than
    /// any <c>sent</c> or <c>reopened</c> row of it: an ack the member's later work overtook does not close the request.
    /// </summary>
    private static bool AckedAfterLastWork(RosterContext c, string id, string responsePath, IReadOnlyList<JsonValue> rows)
    {
        DateTimeOffset? acked = null;
        DateTimeOffset? worked = null;
        foreach (var r in rows)
        {
            var type = MemberPlanning.Text(r.Member("type"));
            var of = type == "sent"
                ? c.Services.Hierarchy.Core.ParseMsgFilename(Path.GetFileName(MemberPlanning.Text(r.Member("response")) ?? string.Empty))?.Id
                : MemberPlanning.Text(r.Member("request_id"));
            if (of != id || !DateTimeOffset.TryParse(MemberPlanning.Text(r.Member("ts")), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts))
            {
                continue;
            }

            if (type == "report-acked")
            {
                acked = acked is { } a && a >= ts ? a : ts;
            }
            else
            {
                worked = worked is { } w && w >= ts ? w : ts;
            }
        }

        if (acked is null)
        {
            return false;
        }

        // each fill heads its text `## part N · <time>` or `## final · <time>`; the last heading is the newest part
        var text = c.Services.Hierarchy.Core.MsgBytes(responsePath) is { } bytes ? Encoding.UTF8.GetString(bytes) : string.Empty;
        var part = PartHeading().Matches(text).LastOrDefault();
        if (part is not null && DateTimeOffset.TryParse(part.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var partAt))
        {
            worked = worked is { } w && w >= partAt ? w : partAt;
        }

        return worked is null || acked > worked;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?m)^## (?:part \d+|final) · (\S+)\s*$")]
    private static partial System.Text.RegularExpressions.Regex PartHeading();

    /// <summary>
    /// The open requests addressed to the member's role with no member named. Any such request counts as queued for the member, since
    /// the role's holder cannot be told apart from the request alone.
    /// </summary>
    private static IEnumerable<string> RoleQueued(
        RosterContext c, string dir, string? tree, string role, Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> pools)
    {
        foreach (var exchange in ReleaseGate.ExchangesFor(c, dir, tree, pools))
        {
            if (exchange.Get("response") is { IsMap: true }
                || exchange.Get("request")?.Member("path") is not { IsText: true } path
                || exchange.Get("id") is not { IsText: true } id
                || c.Services.Hierarchy.Core.ReadMsgFile(path.AsString()).Member("fm") is not { IsMap: true } fm
                || MemberPlanning.Text(fm.Member("to_name")) is { Length: > 0 }
                || MemberPlanning.Text(fm.Member("to")) != role)
            {
                continue;
            }

            yield return id.AsString();
        }
    }

    /// <summary>The branch of the lane whose child team <paramref name="team"/> is, as its manager records it; null for any other team, or a lane with no branch.</summary>
    private static string? LaneBranchOf(RosterContext c, JsonValue team) =>
        team.Member("parent") is { IsMap: true } link
        && MemberPlanning.Text(link.Member("team")) is { } manager && MemberPlanning.Text(link.Member("stream")) is { } ws
            ? MemberPlanning.Text(SubOrchestratorCarve.ReadTeam(c, manager).Member("streams")?.Member(ws)?.Member("branch")) is { Length: > 0 } branch ? branch : null
            : null;

    /// <summary>The work tree of the lane whose child team <paramref name="team"/> is, as its manager records it; null for any other team, or a lane with none.</summary>
    private static string? LaneTreeOf(RosterContext c, JsonValue team) =>
        team.Member("parent") is { IsMap: true } link
        && MemberPlanning.Text(link.Member("team")) is { } manager && MemberPlanning.Text(link.Member("stream")) is { } ws
            ? MemberPlanning.Text(SubOrchestratorCarve.ReadTeam(c, manager).Member("streams")?.Member(ws)?.Member("worktree")) is { Length: > 0 } tree ? tree : null
            : null;

    /// <summary>For a lane's child <paramref name="team"/>, <see cref="OffLaneBranch(RosterContext, string, string, string?)"/> of <paramref name="tree"/>; <paramref name="lane"/> is false, and the answer null, for any other team.</summary>
    internal static string? OffLaneBranch(RosterContext c, JsonValue team, string tree, out bool lane)
    {
        var branch = LaneBranchOf(c, team);
        lane = branch is not null;
        return branch is null ? null : OffLaneBranch(c, tree, branch, LaneTreeOf(c, team));
    }

    /// <summary>
    /// Why the tree's HEAD holds a commit no safe ref reaches, or null when it holds none; a git error is not clean. Safe (ah2-887 B1):
    /// the recorded lane branch, the HEAD of the lane's recorded work tree (a lane that changed branch), and any <c>origin</c> ref that
    /// is no backup. A lane-tree HEAD that cannot be read, or that this repository does not hold, is left out.
    /// </summary>
    private static string? OffLaneBranch(RosterContext c, string tree, string laneBranch, string? laneTree)
    {
        var laneHead = laneTree is not null && ReleaseGate.Git(c, laneTree, "rev-parse", "--verify", "HEAD") is { Ok: true } head
            && head.Stdout.Trim() is { Length: > 0 } sha && ReleaseGate.Git(c, tree, "cat-file", "-e", sha + "^{commit}").Ok
            ? sha
            : null;
        var count = ReleaseGate.Git(
            c, tree, ["rev-list", "--count", "HEAD", "--not", "refs/heads/" + laneBranch, .. laneHead is null ? Array.Empty<string>() : [laneHead], "--exclude=origin/ah/wip/*", "--remotes=origin"]);
        if (!count.Ok || !int.TryParse(count.Stdout.Trim(), out var n))
        {
            return $"cannot tell if merged: {count.Detail}";
        }

        return n == 0 ? null : $"unmerged commits ({n} not on the lane branch {laneBranch}{(laneHead is null ? " or origin" : ", the lane tree, or origin")})";
    }

    private static string SessionOf(RosterContext c, JsonValue row, string name, JsonArray roster)
    {
        if (row.Member("session_id") is { IsText: true, IsTruthy: true } direct)
        {
            return direct.AsString();
        }

        return c.Services.Hierarchy.Roster.AttributedLiveness(roster, name, c.TeamFile).Get("rec") is { IsMap: true } rec && rec.Member("session_id") is { IsText: true } sid
            ? sid.AsString()
            : string.Empty;
    }
}
