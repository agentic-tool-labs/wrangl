using System.Text.RegularExpressions;
using Ah.Core.Json;
using Ah.Core.Text;
using Ah.Hierarchy;

namespace Ah.Commands;

/// <summary>
/// The release check <c>dismiss</c> and <c>disband --close</c> run before they close a member. Nothing is stored. A member working
/// now holds, and so does every member while the message store cannot be read. Any other closes, and the output names what it leaves behind: an open request, uncommitted work, or
/// commits beyond the run's branch and the release, by branch and sha. <c>--ignore-release &lt;name&gt;</c> closes that member through a hold, with a warning; without a name it overrides no hold.
/// </summary>
internal static partial class ReleaseGate
{
    internal const string IgnoreFlag = "ignore-release";

    private const string BackgroundOpenText = "idle, no request to it is open; its own background work still open (a background task or shell) ends with the session, which is expected";

    /// <summary>
    /// One member's status. <paramref name="Closable"/> is false for a member working now or an unreadable store; <paramref name="Warn"/> marks a close with something to check;
    /// <paramref name="Shared"/> is the shared-tree note when the member's dirt stays with the caller's lane (lane-run3 §8.1).
    /// </summary>
    internal sealed record Verdict(string Member, string Status, string Detail, bool Closable, bool Live = true, bool Warn = false, string? Tree = null, string? Shared = null)
    {
        internal string Text => Detail.Length == 0 ? Status : $"{Status} ({Detail})";

        internal JsonObject ToJson() => new() { ["member"] = Member, ["status"] = Status, ["detail"] = Detail, ["closable"] = Closable };
    }

    /// <summary>The members that may close and the verdict of every member checked.</summary>
    internal sealed record Outcome(List<JsonValue> Closable, List<Verdict> Verdicts)
    {
        internal List<Verdict> Held => Verdicts.Where(v => !v.Closable).ToList();

        internal JsonArray HeldJson()
        {
            var held = new JsonArray();
            held.AddRange(Held.Select(v => (JsonValue)new JsonObject { ["member"] = v.Member, ["status"] = v.Status, ["detail"] = v.Detail }));
            return held;
        }

        internal string Summary()
        {
            var closing = Verdicts.Count(v => v.Closable);
            var held = Held;
            var line = held.Count == 0
                ? $"release: {closing} may close, none held"
                : $"release: {closing} may close, {held.Count} held: {string.Join("; ", held.Select(v => $"{v.Member} {v.Text}"))}";
            // b781: a member with only its own background work open closes cleanly (adr-102), so it is named apart from what needs a look
            var warned = Verdicts.Where(static v => v.Warn).ToLookup(static v => v.Detail == BackgroundOpenText, static v => $"{v.Member} {v.Text}");
            return line
                + (warned[true].Any() ? $"; closing normally, nothing to do: {string.Join("; ", warned[true])}" : string.Empty)
                + (warned[false].Any() ? $"; closing anyway, check: {string.Join("; ", warned[false])}" : string.Empty);
        }

        /// <summary>The block a verb adds to its output: every member's status, who may close, and the one-line summary.</summary>
        internal JsonObject ReleaseJson()
        {
            var statuses = new JsonArray();
            statuses.AddRange(Verdicts.Select(v => (JsonValue)v.ToJson()));
            var closing = new JsonArray();
            closing.AddRange(Verdicts.Where(v => v.Closable).Select(v => (JsonValue)v.Member));
            var block = new JsonObject { ["statuses"] = statuses, ["closed"] = closing, ["summary"] = Summary() };
            var warned = Verdicts.Where(static v => v.Warn).ToList();
            if (warned.Count > 0)
            {
                var warnings = new JsonArray();
                warnings.AddRange(warned.Select(static v => (JsonValue)new JsonObject { ["member"] = v.Member, ["status"] = v.Status, ["detail"] = v.Detail }));
                block["warnings"] = warnings;
            }

            return block;
        }

        /// <summary>adr-57: what a close never removes, per member the check let close that has a work tree: the tree, its branch and its HEAD.</summary>
        internal JsonArray KeptJson(RosterContext c)
        {
            var kept = new JsonArray();
            foreach (var v in Verdicts.Where(static v => v.Closable && v.Tree is not null))
            {
                kept.Add(new JsonObject
                {
                    ["member"] = v.Member,
                    ["tree"] = v.Tree!,
                    ["branch"] = CheckpointVerb.BranchOf(c, v.Tree!) ?? "unknown",
                    ["head"] = TreeState(c, v.Tree!).Head ?? "unknown",
                });
            }

            return kept;
        }
    }

    /// <summary>Adds the release block and the held members to a verb's output, when the check ran; with <paramref name="closing"/>, a close's output also says what is kept.</summary>
    internal static void Annotate(JsonObject output, Outcome outcome, RosterContext? closing = null)
    {
        if (outcome.Verdicts.Count > 0)
        {
            output["release"] = outcome.ReleaseJson();
            output["held"] = outcome.HeldJson();
        }

        if (closing is not null && outcome.KeptJson(closing) is { Count: > 0 } kept)
        {
            output["kept"] = kept;
        }
    }

    /// <summary>Prints <paramref name="output"/> with the release block and returns the verb's exit code: 3 when any member was held.</summary>
    internal static int Finish(RosterContext c, JsonObject output, Outcome outcome)
    {
        Annotate(output, outcome, c);
        c.Out(output);
        return outcome.Held.Count > 0 ? 3 : 0;
    }

    /// <summary>The output of a close in which the release check held every member that would have closed: nothing was closed or written.</summary>
    internal static int NothingMayClose(RosterContext c, Outcome outcome, JsonObject sources, List<string> warnings)
    {
        // adr-57: the report, then the exact command that closes anyway, which any lead may run
        var next = TeardownSupport.CloseCommand(c, c.Command, c.Opts.Positionals.FirstOrDefault(), c.Opts.Text("plan-token") ?? "none")
            + string.Concat(outcome.Held.Select(static v => $" --{IgnoreFlag} {TeardownSupport.ShellWord(v.Member)}"));
        var output = new JsonObject
        {
            ["closed"] = false,
            ["reason"] = $"every member to close is held (see held); a close loses the turn in progress, the member's private tmp and the processes it started; wait, or close one anyway with --{IgnoreFlag} <name> (see next)",
            ["next"] = next,
            ["expected"] = 0,
            ["warnings"] = TeardownSupport.Strings(warnings),
            ["sources"] = sources,
        };
        return Finish(c, output, outcome);
    }

    internal static readonly IReadOnlySet<string> NoTeamRows = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Of <paramref name="names"/>, the members of <paramref name="team"/> a bare <c>dismiss</c> run at <paramref name="projectRoot"/> would
    /// close as clean now: the same team read and the same clean check (<see cref="DismissVerb.CleanOf"/>). Writes nothing.
    /// </summary>
    internal static IReadOnlyList<string> ReadyOf(IRosterCliServices services, string dir, string projectRoot, string team, IReadOnlyList<string> names)
    {
        var c = new RosterContext(services, RosterArgs.Parse(["--team", team]), "dismiss", projectRoot, TextWriter.Null, TextWriter.Null) { TeamArg = team, TeamFile = team };
        c.PinDir(dir);
        var (_, record) = DismissVerb.TeamOf(c, dir, []);
        DismissVerb.TeamReads reads;
        try
        {
            // ah2-253: the herdr resync, roster and open exchanges are the same for every member, so one read serves them all
            reads = DismissVerb.ReadsOf(c, dir, record);
        }
        catch (StoreUnavailableException)
        {
            // as each member's own read would: no member is clean while the store cannot answer
            return [];
        }

        var ready = new List<string>();
        foreach (var m in DismissVerb.Members(record))
        {
            if (m.Member("name") is { IsText: true } n && names.Contains(n.AsString()) && DismissVerb.CleanOf(c, dir, n.AsString(), record, m, reads).Clean.Token is not null)
            {
                ready.Add(n.AsString());
            }
        }

        return ready;
    }

    /// <summary>
    /// Filters <paramref name="closable"/> down to the members whose release status lets them close. <paramref name="teamNames"/>
    /// are the members that have a row in the team file: their work tree comes from their grants or their row, and any other
    /// member's from the cwd of its latest peers row.
    /// </summary>
    internal static Outcome Apply(RosterContext c, string dir, IReadOnlyList<JsonValue> closable, IReadOnlySet<string> teamNames, JsonArray? sharedRoster = null)
    {
        var hierarchy = c.Services.Hierarchy;

        using var decisions = hierarchy.Core.DecisionReads();
        JsonArray? roster = sharedRoster;
        try
        {
            roster ??= hierarchy.Roster.AttributedRoster(dir);
        }
        catch (StoreUnavailableException)
        {
            roster = null;
        }

        var pools = new Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)>(StringComparer.Ordinal);
        var verdicts = new List<Verdict>();
        var kept = new List<JsonValue>();
        foreach (var member in closable)
        {
            var name = MemberPlanning.JsConvertText(member.Member("name"));
            Verdict verdict;
            try
            {
                verdict = roster is null ? StoreUnreadable(name) : Judge(c, dir, member, name, teamNames.Contains(name), pools, roster);
            }
            catch (StoreUnavailableException)
            {
                verdict = StoreUnreadable(name);
            }

            if (!verdict.Closable && c.Opts.All(IgnoreFlag).Contains(name))
            {
                verdict = verdict with { Status = "ignored", Detail = $"--{IgnoreFlag} {name}: {verdict.Text}", Closable = true, Warn = true };
            }

            verdicts.Add(verdict);
            if (verdict.Closable)
            {
                kept.Add(member);
            }
        }

        return new Outcome(kept, verdicts);
    }

    /// <summary>The verdict for one member, carrying whether the gate found the session live (false: not running, or liveness undecidable).</summary>
    private static Verdict Judge(RosterContext c, string dir, JsonValue member, string name, bool inTeam, Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> pools, JsonArray roster)
    {
        var state = c.Services.Launch!.Teardown.MemberLiveness(dir, member, c.TeamFile);
        var tree = WorkTree(c, member, name, inTeam, roster);
        return JudgeWith(c, dir, member, name, tree, pools, roster, state) with { Live = state.Get("live") is { IsTruthy: true }, Tree = tree };
    }

    private static Verdict JudgeWith(RosterContext c, string dir, JsonValue member, string name, string? tree, Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> pools, JsonArray roster, JsonObject state)
    {
        var unknown = state.Get("live") is not { IsTruthy: true } && state.Get("indeterminate") is { IsTruthy: true };
        if (!unknown && state.Get("live") is not { IsTruthy: true })
        {
            return NotRunning(c, name, tree, member);
        }

        // Working now is the one hold: closing it loses paid work. Everything else is named in the output and the close proceeds.
        // ah2-887 B2: a member idle on its own background work ("waiting") is held only while a request to it is open.
        var activity = WorkingNow(c, dir, member, name, roster);
        var open = activity is "working" or "blocked" ? null : OpenRequestTo(c, ExchangesFor(c, dir, tree, pools), name);
        // adr-99 (b543): a working record silent past BlockedStaleMs, with no process started since and no open request, is stuck: a note, not a hold
        var stale = activity == "working" ? StaleWorkingAge(c, dir, member, name, tree, pools, roster, state) : null;
        if (stale is not null)
        {
            activity = null;
        }

        if (activity is "working" or "blocked" || (activity is not null && open is not null))
        {
            return Hold(name, "busy", HeldFindings(c, dir, member, name, tree, pools, roster, state, activity!, open));
        }

        var notes = new List<(string Status, string Detail)>();
        if (stale is not null)
        {
            notes.Add(("stale-working", $"recorded as working, but no sign of life for {stale} and no process started since; closing loses no turn in progress"));
        }

        if (unknown)
        {
            notes.Add(("liveness-unknown", UnknownText(state)));
        }

        if (activity is not null)
        {
            notes.Add(("background-open", BackgroundOpenText));
        }

        // Q4: no cheap per-member reader of the job-track records exists, so a running job is not checked here.
        if (open is not null)
        {
            notes.Add(("open-request", $"request {open} has no response yet"));
        }

        if (tree is null)
        {
            return notes.Count == 0 ? new Verdict(name, "ready", "idle, no work tree", true) : Noted(name, notes);
        }

        var status = Git(c, tree, "status", "--porcelain", "--untracked-files=all", "--ignore-submodules=none");
        if (!status.Ok && !status.Truncated)
        {
            notes.Add(("stale", $"git could not read the work tree {tree}: " + status.Detail));
            return Noted(name, notes);
        }

        // lane-run2 D4 (ah2-1223): dirt in the dismissing lane lead's own lane tree stays with the lane, so it is a note, not a dirty verdict
        string? shared = null;
        if (MembersDirt(c, tree, member, status))
        {
            if (CallersLaneTree(c, tree))
            {
                shared = SharedTreeNote(tree);
            }
            else
            {
                notes.Add(("dirty", $"uncommitted work in {tree}"));
            }
        }

        if (AheadNote(c, tree, member) is { } ahead)
        {
            notes.Add(ahead);
        }

        // lane-run3 §8.1 (ah2-1252): a verdict carrying the shared-tree note is marked Warn, so the note reaches release.warnings; still ready and closable
        if (notes.Count == 0)
        {
            return shared is null ? new Verdict(name, "ready", "idle-clean", true) : new Verdict(name, "ready", shared, true, Warn: true, Shared: shared);
        }

        var noted = Noted(name, notes);
        return shared is null ? noted : noted with { Detail = $"{noted.Detail}; {shared}", Shared = shared };
    }

    private static string SharedTreeNote(string tree) => $"shared tree: uncommitted work stays with the lane ({tree})";

    /// <summary>
    /// lane-run2 D4 (ah2-1223): whether <paramref name="tree"/> is the recorded work tree (<c>streams.&lt;ws&gt;.worktree</c> of the manager
    /// team) of a stream whose <c>sub_orchestrator</c> is the proved, carved caller. A close never removes that tree; <c>stream-done</c> does.
    /// </summary>
    private static bool CallersLaneTree(RosterContext c, string tree) =>
        c.Proved().Carve is { Disagreement: null } carve
        && SubOrchestratorCarve.ReadTeam(c, carve.Team).Member("streams") is { IsMap: true } streams
        && streams.AsObject() is var rows && rows.Keys.Select(k => rows[k]).Any(s => MemberPlanning.Text(s.Member("sub_orchestrator")) == carve.Member
            && MemberPlanning.Text(s.Member("worktree")) is { Length: > 0 } lane && WorkTreeAssignment.SameTree(c, lane, tree));

    private static string UnknownText(JsonObject state) => $"its liveness cannot be decided ({MemberPlanning.JsConvertText(state.Get("why"))})";

    /// <summary>
    /// adr-57: what the lead reads before it closes a held member: what the member is doing and how long since its last sign of life,
    /// then an open request, undecided liveness, uncommitted work, commits no safe ref reaches, and how many processes it started.
    /// </summary>
    private static string HeldFindings(
        RosterContext c, string dir, JsonValue member, string name, string? tree, Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> pools,
        JsonArray roster, JsonObject state, string activity, string? open)
    {
        var parts = new List<string> { $"{(activity == "waiting" ? "waiting on background work" : activity + " now")}, last sign of life {LifeAge(c, dir, member, name, roster, state)}" };
        try
        {
            open ??= OpenRequestTo(c, ExchangesFor(c, dir, tree, pools), name);
        }
        catch (Exception e) when (e is StoreUnavailableException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            parts.Add("its open requests cannot be read");
        }

        if (open is not null)
        {
            parts.Add($"request {open} has no response yet");
        }

        if (state.Get("live") is not { IsTruthy: true })
        {
            parts.Add(UnknownText(state));
        }

        if (tree is not null)
        {
            var status = Git(c, tree, "status", "--porcelain", "--untracked-files=all", "--ignore-submodules=none");
            if (!status.Ok && !status.Truncated)
            {
                parts.Add($"git could not read the work tree {tree}: " + status.Detail);
            }
            else
            {
                if (MembersDirt(c, tree, member, status))
                {
                    parts.Add(CallersLaneTree(c, tree) ? SharedTreeNote(tree) : $"uncommitted work in {tree}");
                }

                // adr-56: in a lane's child team the safe refs decide; elsewhere the run's branch and the release, as for a member that closes
                var offLane = CleanClose.OffLaneBranch(c, c.Services.Roster.ReadTeamRecord(c.Dir, c.TeamFile), tree, out var lane);
                if ((lane ? offLane : AheadNote(c, tree, member)?.Detail) is { } commits)
                {
                    parts.Add(commits);
                }
            }
        }

        // ah2-968: the count is every process below the member's harness process, so the text names the MCP servers it includes
        MemberTmp.SnapshotDescendants(c, [member]);
        parts.Add(c.HarnessDescendants.TryGetValue(name, out var below) && below is not null
            ? $"{below.Count} process(es) it started still running, including its MCP servers"
            : "the processes it started cannot be read");
        return string.Join("; ", parts);
    }

    /// <summary>How long since the member's last sign of life: the newer of its liveness reading and its activity record; "unknown" when neither reads.</summary>
    private static string LifeAge(RosterContext c, string dir, JsonValue member, string name, JsonArray roster, JsonObject state) =>
        LastLife(c, dir, member, name, roster, state) is { } last ? AgeText(c, last) + " ago" : "unknown";

    /// <summary>The member's last sign of life: the newer of its liveness reading and its activity record; null when neither reads.</summary>
    private static DateTimeOffset? LastLife(RosterContext c, string dir, JsonValue member, string name, JsonArray roster, JsonObject state)
    {
        var seen = state.Get("last_life_at") is { IsText: true } at
            && DateTimeOffset.TryParse(at.AsString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var life)
                ? life
                : (DateTimeOffset?)null;
        var session = c.Services.Config.IsPaneMember(member) ? null : SessionIdOf(c, member, name, () => roster, c.TeamFile);
        var recorded = c.Services.Hierarchy.Roster.ActivityLifeOf(dir, session, name);
        return seen is { } s && (recorded is not { } r || s >= r) ? seen : recorded;
    }

    private static string AgeText(RosterContext c, DateTimeOffset last)
    {
        var seconds = (long)Math.Max(0, (c.Services.Clock.UtcNow - last).TotalSeconds);
        return seconds < 60 ? $"{seconds}s" : seconds < 7200 ? $"{seconds / 60}m" : $"{seconds / 3600}h";
    }

    /// <summary>
    /// adr-99 (b543): the age text of a <c>working</c> record that is stale, null when it is not. Stale: the last sign of life is known and
    /// older than <see cref="HierarchyModule.BlockedStaleMs"/>, no request to the member is open, and the process table reads every process
    /// below its harness as started before that sign (less the activity write throttle).
    /// </summary>
    private static string? StaleWorkingAge(
        RosterContext c, string dir, JsonValue member, string name, string? tree, Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> pools,
        JsonArray roster, JsonObject state)
    {
        if (LastLife(c, dir, member, name, roster, state) is not { } last
            || (c.Services.Clock.UtcNow - last).TotalMilliseconds <= HierarchyModule.BlockedStaleMs
            || OpenRequestTo(c, ExchangesFor(c, dir, tree, pools), name) is not null)
        {
            return null;
        }

        // AM1: a process whose start cannot be read is kept (null start), so it fails the parse below and the member holds
        MemberTmp.SnapshotDescendants(c, [member], keepUnreadStarts: true);
        if (!c.HarnessDescendants.TryGetValue(name, out var below) || below is null)
        {
            return null;
        }

        var before = last.ToUnixTimeMilliseconds() - (HierarchyModule.ToolWriteIntervalSeconds * 1000L);
        foreach (var start in below.Values)
        {
            if (!Ah.Core.Time.Timestamps.TryParseProcessStart(start, TimeZoneInfo.Utc, out var ms) || ms >= before)
            {
                return null;
            }
        }

        return AgeText(c, last);
    }

    /// <summary>A member that closes with a warning: the first note's status, and every note's detail.</summary>
    private static Verdict Noted(string name, List<(string Status, string Detail)> notes) =>
        new(name, notes[0].Status, string.Join("; ", notes.Select(static n => n.Detail)), true, Warn: true);

    /// <summary>
    /// ah2-968: the local branch the member's stream was opened from, when the stream's record names one as its <c>base</c>; null for a
    /// member with no stream, or a base that is no local branch of the repository of <paramref name="tree"/> (a sha, say).
    /// </summary>
    internal static string? StreamBaseBranch(RosterContext c, JsonValue member, string tree) =>
        MemberPlanning.Text(member.Member("stream")) is { Length: > 0 } stream
        && MemberPlanning.Text(c.Services.Launch!.Streams.StreamsOf(c.Services.Roster.ReadTeamRecord(c.Dir, c.TeamFile)).Get(stream)?.Member("base")) is { Length: > 0 } recorded
        && BranchHygiene.HeadOf(c, tree, recorded) is not null
            ? recorded
            : null;

    /// <summary>
    /// What sits in the tree beyond the base branch of the member's stream, the branch at the caller's directory and the release, by
    /// branch and sha; null when nothing does. The text names the refs compared.
    /// </summary>
    private static (string Status, string Detail)? AheadNote(RosterContext c, string tree, JsonValue member)
    {
        var runTree = WorkTreeAssignment.TreeOf(c, c.Cwd)?.Root;
        var baseBranch = StreamBaseBranch(c, member, tree);
        var ahead = CheckpointVerb.CommitsAheadOfRun(c, tree, runTree, baseBranch);
        if (ahead == 0)
        {
            return null;
        }

        string Read(params string[] args) => Git(c, tree, args) is { Ok: true } read && read.Stdout.Trim() is { Length: > 0 } text ? text : "unknown";
        var place = $"{Read("rev-parse", "--abbrev-ref", "HEAD")} at {Read("rev-parse", "HEAD")}";
        if (ahead is not { } count)
        {
            return ("stale", $"cannot tell whether {tree} holds unshipped commits: {place}");
        }

        // a count means runTree was read; a detached HEAD there has no branch name
        var caller = Git(c, runTree!, "rev-parse", "--abbrev-ref", "HEAD") is { Ok: true } at && at.Stdout.Trim() is { Length: > 0 } name && name != "HEAD" ? name : $"the HEAD of {runTree}";
        // a base that is the branch at the caller's directory is named once
        return ("ahead", $"{count} commit(s) in {tree} not on {(baseBranch is null || baseBranch == caller ? string.Empty : baseBranch + ", ")}{caller} or the release: {place}");
    }

    /// <summary>The id of an open request (no response) whose <c>to_name</c> is <paramref name="name"/>, or null.</summary>
    private static string? OpenRequestTo(RosterContext c, List<JsonObject> exchanges, string name) =>
        exchanges
            .Where(e => e.Get("response") is not { IsMap: true } && e.Get("request") is { IsMap: true } r && r.Member("path") is { IsText: true })
            .FirstOrDefault(e => (e.Get("request")!.Value.Member("meta") is { IsMap: true } meta && meta.Member("to_name") is { IsText: true } toName
                ? toName.AsString()
                : MemberPlanning.Text(c.Services.Hierarchy.Core.ReadMsgFile(e.Get("request")!.Value.Member("path")!.Value.AsString()).Member("fm")?.Member("to_name"))) == name) is { } hit
            ? IdOf(hit)
            : null;

    /// <summary>The answer line a member should give, with its real branch and HEAD filled in when it has a work tree.</summary>
    internal static string ExpectedLine(RosterContext c, string prefix, string? tree, string role)
    {
        if (tree is null)
        {
            return $"{prefix}: ready no-tree inflight=none";
        }

        if (IsReadOnlyClass(c, role))
        {
            return $"{prefix}: ready read-only inflight=none";
        }

        return CheckpointVerb.BranchOf(c, tree) is { Length: > 0 } branch && TreeState(c, tree).Head is { Length: > 0 } head
            ? $"{prefix}: ready branch={branch} sha={head[..Math.Min(7, head.Length)]} inflight=none"
            : $"{prefix}: ready branch=<branch> sha=<sha> inflight=none";
    }

    /// <summary>The hold text for a member that answered <c>no-tree</c> but has a work tree.</summary>
    internal static string HaveTreeText(RosterContext c, string tree)
    {
        var branch = CheckpointVerb.BranchOf(c, tree) ?? "unknown";
        var head = TreeState(c, tree).Head;
        return $"you have a work tree at {tree} (branch {branch}, HEAD {(head is null ? "unknown" : head[..Math.Min(7, head.Length)])}); answer with branch and sha";
    }

    private static Verdict Hold(string name, string status, string detail) => new(name, status, detail, false);

    /// <summary>With the store unreadable nothing here can say the member is not working, so it holds until the store is back or it is named.</summary>
    private static Verdict StoreUnreadable(string name) => Hold(
        name,
        "store-unreadable",
        $"message store cannot be read: wait for it, or close this member anyway with --{IgnoreFlag} {name}");

    private static Verdict NotRunning(RosterContext c, string name, string? tree, JsonValue member)
    {
        if (tree is null)
        {
            return new Verdict(name, "stale", "no work tree", true, Warn: true);
        }

        var state = TreeState(c, tree, member, out var shared);
        if (state.Failure is { } failure)
        {
            return new Verdict(name, "stale", failure, true, Warn: true);
        }

        var ahead = AheadNote(c, tree, member);
        var unshipped = ahead is { } note ? "; " + note.Detail : string.Empty;
        return state.Dirty
            ? new Verdict(name, "not-running-dirty", "the session is not running and its work tree has uncommitted changes" + unshipped, true, Warn: true)
            : new Verdict(name, "not-running", (shared ? SharedTreeNote(tree) : "work tree clean") + unshipped, true, Warn: ahead is not null, Shared: shared ? SharedTreeNote(tree) : null);
    }

    /// <summary>Whether the session is running. A liveness that cannot be decided counts as running, the side that asks for an answer.</summary>
    internal static bool IsLive(RosterContext c, string dir, JsonValue member)
    {
        var state = c.Services.Launch!.Teardown.MemberLiveness(dir, member, c.TeamFile);
        return state.Get("live") is { IsTruthy: true } || state.Get("indeterminate") is { IsTruthy: true };
    }

    // ---------------------------------------------------------------- the request and its answer

    /// <summary>
    /// The exchanges of every pool the team's exchanges live in, plus the member's work tree, newest first (the shared pool
    /// enumeration). <c>msg new</c> files a message in the pool of the cwd it is given, so a request made for a member in its
    /// work tree sits there; a response is paired with its request across pools.
    /// </summary>
    internal static List<JsonObject> ExchangesFor(RosterContext c, string dir, string? tree, Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> cache) =>
        PoolsOf(c, dir, tree, cache).Exchanges;

    /// <summary>The pools of the run for a work tree and the exchanges over them, read once per tree.</summary>
    private static (IReadOnlyList<string> Pools, List<JsonObject> Exchanges) PoolsOf(
        RosterContext c, string dir, string? tree, Dictionary<string, (IReadOnlyList<string> Pools, List<JsonObject> Exchanges)> cache)
    {
        var key = tree ?? string.Empty;
        if (!cache.TryGetValue(key, out var entry))
        {
            var pools = c.Services.Hierarchy.Messages.PoolDirs(dir, TeamScope(c), tree is null ? null : [tree]);
            entry = (pools, [.. c.Services.Hierarchy.Core.ListExchanges(pools).Where(e => e.IsMap).Select(e => e.AsObject())]);
            cache[key] = entry;
        }

        return entry;
    }

    private static List<string> TeamScope(RosterContext c) => [WorkTreeAssignment.TeamOf(c)];

    private static string IdOf(JsonObject exchange) => exchange.Get("id") is { IsText: true } id ? id.AsString() : string.Empty;

    /// <summary>The ready form of an answer: the member's branch and sha, no work tree, or read-only (the gate reads the tree).</summary>
    internal const string BranchForm = "branch";

    internal const string NoTreeForm = "no-tree";

    internal const string ReadOnlyForm = "read-only";

    /// <summary>Whether the role's class cannot commit (<c>review</c> and <c>design</c>): only these may answer <c>read-only</c>.</summary>
    internal static bool IsReadOnlyClass(RosterContext c, string role) =>
        role.Length > 0 && c.Services.Config.RoleClass(role, c.Registry) is "review" or "design";

    /// <summary>The hold text for a member that answered <c>read-only</c> but can commit.</summary>
    internal const string CanCommitText = "your role can commit; answer with branch and sha";

    internal sealed record Answer(bool Ready, string Branch, string Sha, string Reason, string Form = BranchForm);

    /// <summary>The prefix of a checkpoint answer line.</summary>
    internal const string CheckpointPrefix = "Checkpoint";

    [GeneratedRegex("^(?:Release|Checkpoint): ready (?:branch[" + JsText.SpaceClass + "]*=[" + JsText.SpaceClass + "]*([^" + JsText.SpaceClass + "]+) sha[" + JsText.SpaceClass + "]*=[" + JsText.SpaceClass + "]*([0-9a-fA-F]{7,40})|(no-tree|read-only)) inflight[" + JsText.SpaceClass + "]*=[" + JsText.SpaceClass + "]*none\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReadyLine();

    [GeneratedRegex("^(?:Release|Checkpoint): not-ready reason=(.+)\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NotReadyLine();

    /// <summary>
    /// The member's answer: the first <c>Release:</c> or <c>Checkpoint:</c> line (the two asks take the same fields) under
    /// <c>## [1] status</c> of the response that is not inside a code fence, when it has one of the two forms. A leading
    /// <c>- </c>, surrounding backticks or quotes and whitespace around <c>=</c> are tolerated; the sha is not. Anything else
    /// under that heading, and any other section, is ignored.
    /// </summary>
    internal static Answer? ReadAnswer(RosterContext c, string responsePath)
    {
        var read = c.Services.Hierarchy.Core.ReadMsgFile(responsePath);
        return read.Member("text") is { IsText: true } text ? ParseAnswer(text.AsString()) : null;
    }

    /// <summary>The answer in the text of a response file; see <see cref="ReadAnswer"/>.</summary>
    internal static Answer? ParseAnswer(string text)
    {
        var inStatus = false;
        var fenced = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (fenced)
            {
                continue;
            }

            if (SectionHeading().Match(line) is { Success: true } heading)
            {
                inStatus = heading.Groups[1].Value == "status";
                continue;
            }

            if (!inStatus)
            {
                continue;
            }

            var body = line.Trim();
            if (body.StartsWith("- ", StringComparison.Ordinal))
            {
                body = body[2..].Trim();
            }

            body = body.Trim('`', '"', '\'').Trim();
            if (ReadyLine().Match(body) is { Success: true } ready)
            {
                return ready.Groups[3].Success
                    ? new Answer(true, string.Empty, string.Empty, string.Empty, ready.Groups[3].Value)
                    : new Answer(true, ready.Groups[1].Value, ready.Groups[2].Value, string.Empty);
            }

            if (NotReadyLine().Match(body) is { Success: true } not)
            {
                return new Answer(false, string.Empty, string.Empty, not.Groups[1].Value.Trim());
            }
        }

        return null;
    }

    [GeneratedRegex("^## \\[[0-9]+\\] ([a-z_]+)[" + JsText.SpaceClass + "]*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SectionHeading();

    // ---------------------------------------------------------------- activity

    /// <summary>
    /// What the member's activity record says it is doing now, when that is <c>working</c>, <c>blocked</c> or <c>waiting</c> (idle with
    /// background work open); null otherwise. A member that is live and busy has not stopped,
    /// whatever its answer said, and the record's own time is not compared with the answer: the activity writer throttles its
    /// writes, so a record can predate work started after the answer. Idle, no record, or an unreadable one is not busy.
    /// </summary>
    internal static string? WorkingNow(RosterContext c, string dir, JsonValue member, string name, JsonArray roster) =>
        MemberActivity(c, dir, member, name, () => roster, c.TeamFile) is { IsMap: true } record
        && HierarchyModule.RecordVerdict(record, c.Services.Clock.UtcNow.ToUnixTimeMilliseconds(), null, dispatchOpen: false) is ("working" or "waiting" or "blocked") and var verdict
            ? verdict
            : null;

    /// <summary>Working now, or stopped after a compaction: what a checkpoint and the clean-close token ask. A close does not hold on the second.</summary>
    internal static bool BusyNow(RosterContext c, string dir, JsonValue member, string name, JsonArray roster) =>
        MemberActivity(c, dir, member, name, () => roster, c.TeamFile) is { IsMap: true } record
        && HierarchyModule.RecordVerdict(record, c.Services.Clock.UtcNow.ToUnixTimeMilliseconds(), null, dispatchOpen: true) is "working" or "waiting" or "blocked" or "stalled-after-compact";

    /// <summary>The member's activity record: a pane member's by name, any other's by the row's session id, else its attributed one; a JSON null when none reads. The roster is read only for a row with no session id.</summary>
    internal static JsonValue MemberActivity(RosterContext c, string dir, JsonValue member, string name, Func<JsonArray> roster, string? team)
    {
        string? file;
        if (c.Services.Config.IsPaneMember(member))
        {
            file = $"pane-{name}.json";
        }
        else
        {
            var session = SessionIdOf(c, member, name, roster, team);
            file = session is null ? null : session + ".json";
        }

        return file is null ? JsonValue.Null : c.Services.Hierarchy.Status.ReadActivity(dir, file);
    }

    /// <summary>The member's session id: the row's own, else its attributed one; null when neither reads.</summary>
    private static string? SessionIdOf(RosterContext c, JsonValue member, string name, Func<JsonArray> roster, string? team) =>
        member.Member("session_id") is { IsText: true, IsTruthy: true } direct
            ? direct.AsString()
            : c.Services.Hierarchy.Roster.AttributedLiveness(roster(), name, team).Get("rec") is { IsMap: true } rec && rec.Member("session_id") is { IsText: true } sid ? sid.AsString() : null;

    // ---------------------------------------------------------------- the work tree

    /// <summary>
    /// The work tree to read: a team member's recorded work root, else the work root of its launch directory; any other
    /// member's is the top level of the checkout holding the cwd on its peers row, found by the row's name or, for a row that
    /// has none, by its role@session name (the roster keeps the last row written per name, or per session for a nameless row, so
    /// the first match is the newest). Null when there is none.
    /// </summary>
    internal static string? WorkTree(RosterContext c, JsonValue member, string name, bool inTeam, JsonArray roster)
    {
        if (inTeam)
        {
            if (WorkTreeAssignment.RecordedRootOf(c, name) is { Length: > 0 } recorded)
            {
                return recorded;
            }

            return member.Member("expected_root") is { IsText: true, IsTruthy: true } expected ? WorkTreeAssignment.WorkRootOf(c, expected.AsString()) : null;
        }

        foreach (var row in roster)
        {
            var rowName = MemberPlanning.Text(row.Member("name")) ?? MemberPlanning.Text(c.Services.Hierarchy.Roster.SynthesizedPeerName(row));
            if (row.IsMap && rowName == name && row.Member("cwd") is { IsText: true, IsTruthy: true } cwd)
            {
                return WorkTreeAssignment.TreeOf(c, cwd.AsString())?.Root;
            }
        }

        return null;
    }

    /// <summary>
    /// The tree's HEAD and whether it is dirty; with <paramref name="member"/>, dirty only by <see cref="MembersDirt"/>, and not by dirt
    /// in the caller's own lane tree (lane-run2 D4).
    /// </summary>
    internal static TreeReading TreeState(RosterContext c, string tree, JsonValue? member = null) => TreeState(c, tree, member, out _);

    /// <summary><see cref="TreeState(RosterContext, string, JsonValue?)"/>; <paramref name="shared"/> is true when the member's dirt was left out because the tree is the caller's lane tree.</summary>
    private static TreeReading TreeState(RosterContext c, string tree, JsonValue? member, out bool shared)
    {
        var left = false;
        var reading = HierarchyModule.TreeState(c.Services.Launch!.Processes, tree, member is { } m ? status =>
        {
            if (!MembersDirt(c, tree, m, status))
            {
                return false;
            }

            left = CallersLaneTree(c, tree);
            return !left;
        }
        : null);
        shared = left;
        return reading;
    }

    /// <summary>
    /// Whether the dirt git lists in <paramref name="tree"/> is the member's: an untracked file whose mtime and ctime both predate the
    /// member's first launch in that tree (<c>first_spawned_at</c>, else <c>spawned_at</c>) is not. ctime counts because a copy or
    /// extract can set mtime back but not ctime.
    /// </summary>
    internal static bool MembersDirt(RosterContext c, string tree, JsonValue member, GitResult status)
    {
        if (status.Truncated)
        {
            return true;
        }

        var first = MemberPlanning.Text(member.Member("first_spawned_at")) ?? MemberPlanning.Text(member.Member("spawned_at"));
        var spawned = DateTimeOffset.TryParse(first, out var at) ? at.ToUnixTimeMilliseconds() * 1_000_000L : (long?)null;
        foreach (var line in status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (spawned is not { } since || !line.StartsWith("?? ", StringComparison.Ordinal)
                || c.Services.Files.Stat(Path.Combine(tree, line[3..].Trim('"'))) is not { } stat || Math.Max(stat.MtimeNs, stat.CtimeNs) >= since)
            {
                return true;
            }
        }

        return false;
    }

    internal static GitResult Git(RosterContext c, string tree, params string[] argv) => HierarchyModule.TreeGit(c.Services.Launch!.Processes, tree, argv);
}
