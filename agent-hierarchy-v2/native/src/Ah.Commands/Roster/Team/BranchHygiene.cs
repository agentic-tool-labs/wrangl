using Ah.Abstractions;
using Ah.Core.Json;

namespace Ah.Commands;

/// <summary>
/// <c>roster stream-list</c> (spec branch-hygiene §4.1, D14): one line per live stream with a branch, over every team of this
/// checkout, as <c>&lt;branch&gt;\t&lt;worktree or -&gt;</c>. Read-only: writes nothing, no network. The live set is
/// <see cref="BranchHygiene.AllStreams"/>, the one the stream-done gate uses.
/// </summary>
internal static class StreamListVerb
{
    private static readonly string[] Flags = ["cwd"];

    [Verb("roster:stream-list")]
    internal static int List(string[] rest, TextWriter stdout, TextWriter stderr) =>
        RosterCli.Execute(rest, stdout, stderr, Run);

    private static int Run(RosterContext c)
    {
        StreamSupport.RejectUnknownFlags(c, Flags, "stream-list");
        foreach (var row in BranchHygiene.AllStreams(c).Where(r => r.Live && r.Branch is { Length: > 0 }))
        {
            var tree = MemberPlanning.Text(row.Record.Member("worktree")) is { Length: > 0 } t ? t : "-";
            c.Stdout.Write($"{row.Branch}\t{tree}\n");
        }

        return 0;
    }
}

/// <summary>
/// What stream-open and stream-done share (spec branch-hygiene §2, §3): the per-project golden branch, resolved offline, and the
/// git and team-record reads and ref moves the stream-done gate needs. All git runs through <see cref="ReleaseGate.Git"/>.
/// </summary>
internal static class BranchHygiene
{
    internal const string ReleaseKey = Ah.Hierarchy.HierarchyModule.ReleaseRefKey;

    internal enum RefState
    {
        Unresolved,
        Valid,
        Invalid,
    }

    /// <summary>Golden: <c>Ref</c> is the ref it resolved to (or the invalid configured value), null when unresolved.</summary>
    internal sealed record ReleaseRef(RefState State, string? Ref)
    {
        /// <summary><see cref="Ah.Hierarchy.GoldenRef.Name"/>: for text and records, not for git.</summary>
        internal string? Name { get; init; } = Ref;

        internal bool Active => State == RefState.Valid;
    }

    /// <summary>
    /// Golden, by the first rule that yields a commit (§2): <c>git config ah.releaseRef</c> (set but unresolvable is invalid, no
    /// fallthrough), then <c>origin/HEAD</c>'s target, then <c>origin/main</c>, <c>origin/master</c>, then local <c>main</c>,
    /// <c>master</c>. Never fetches and never asks the remote.
    /// </summary>
    internal static ReleaseRef Release(RosterContext c, string root) => Of(Ah.Hierarchy.HierarchyModule.ReleaseRef(c.Services.Launch!.Processes, root));

    /// <summary>Rule 1 alone: the <c>ah.releaseRef</c> override, valid or invalid, or null when it is not set.</summary>
    internal static ReleaseRef? Configured(RosterContext c, string root) =>
        Ah.Hierarchy.HierarchyModule.ConfiguredReleaseRef(c.Services.Launch!.Processes, root) is { } configured ? Of(configured) : null;

    private static ReleaseRef Of(Ah.Hierarchy.GoldenRef golden) => new(
        golden.State switch
        {
            Ah.Hierarchy.GoldenRefState.Valid => RefState.Valid,
            Ah.Hierarchy.GoldenRefState.Invalid => RefState.Invalid,
            _ => RefState.Unresolved,
        },
        golden.Ref) { Name = golden.Name };

    internal static RosterFailure RefuseInvalid(RosterContext c, string verb, ReleaseRef release)
    {
        var message = $"{verb}: release-ref-invalid {release.Ref}: git config {ReleaseKey} names no commit — nothing was written";
        return c.Refuse(new JsonObject { ["refused"] = "release-ref-invalid", ["value"] = release.Ref ?? string.Empty, ["message"] = message }, message);
    }

    /// <summary>Golden's local name (§2): <c>main</c> for <c>origin/main</c> or <c>refs/heads/main</c>.</summary>
    internal static string BranchPart(RosterContext c, string root, string releaseRef) =>
        Ah.Hierarchy.HierarchyModule.ReleaseBranchPart(c.Services.Launch!.Processes, root, releaseRef);

    /// <summary>The commit <c>refs/heads/&lt;branch&gt;</c> names, or null when there is no such branch.</summary>
    internal static string? HeadOf(RosterContext c, string root, string branch) => Ah.Hierarchy.HierarchyModule.GitHeadOf(c.Services.Launch!.Processes, root, branch);

    /// <summary>
    /// The branch each work tree of the repo has checked out, and whether it is locked (<c>git worktree list --porcelain</c>); empty
    /// when git fails.
    /// </summary>
    internal static List<(string Path, string? Branch, bool Locked)> Worktrees(RosterContext c, string root) =>
        Ah.Hierarchy.HierarchyModule.GitWorktrees(c.Services.Launch!.Processes, root);

    /// <summary>One stream record of some team of this checkout.</summary>
    internal sealed record StreamRow(string? Team, string Name, JsonValue Record)
    {
        internal string? Branch => MemberPlanning.Text(Record.Member("branch"));

        internal bool Live => MemberPlanning.Text(Record.Member("state")) != "done";
    }

    /// <summary>The streams of every team in this hierarchy dir, the default team included (the keys <c>ComputeStatus</c> walks).</summary>
    internal static List<StreamRow> AllStreams(RosterContext c) => StreamsIn(c.Services.Roster, c.Dir, c.Services.Roster.ListTeamNames(c.Dir));

    /// <summary>The streams of the default team and of <paramref name="names"/> in hierarchy dir <paramref name="dir"/>.</summary>
    internal static List<StreamRow> StreamsIn(Ah.Roster.IRosterCore roster, string dir, IReadOnlyList<string> names)
    {
        var rows = new List<StreamRow>();
        var teams = new List<string?> { null };
        teams.AddRange(names.Distinct(StringComparer.Ordinal));
        foreach (var team in teams)
        {
            if (roster.ReadTeamRecord(dir, team).Member("streams") is not { IsMap: true } map)
            {
                continue;
            }

            var streams = map.AsObject();
            foreach (var name in streams.Keys)
            {
                if (streams[name] is { IsMap: true } stream)
                {
                    rows.Add(new StreamRow(team, name, stream));
                }
            }
        }

        return rows;
    }

    /// <summary><c>refs/archive/&lt;local date&gt;/&lt;branch&gt;</c> (§4.3).</summary>
    internal static string ArchiveRef(RosterContext c, string branch) =>
        $"refs/archive/{c.Services.Clock.UtcNow.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}/{branch}";

    /// <summary>The commit an existing ref names, or null.</summary>
    internal static string? RefSha(RosterContext c, string root, string fullRef) =>
        ReleaseGate.Git(c, root, "rev-parse", "--verify", "--quiet", fullRef) is { Ok: true } r && r.Stdout.Trim() is { Length: > 0 } sha ? sha : null;

    /// <summary>How many archive slots one branch has per day (lane-run3 §3.1); a branch archived more often in one day is a bug.</summary>
    internal const int ArchiveSlots = 99;

    /// <summary>
    /// The archive ref for <paramref name="branch"/> at <paramref name="sha"/> (lane-run3 §3.1): the first of <see cref="ArchiveRef"/>,
    /// then <c>.2</c>, <c>.3</c>, … that is absent or already names <paramref name="sha"/>. A slot at another commit is skipped, never
    /// moved. Null when every slot names another commit.
    /// </summary>
    internal static string? ArchiveSlot(RosterContext c, string root, string branch, string sha)
    {
        var first = ArchiveRef(c, branch);
        for (var n = 1; n <= ArchiveSlots; n++)
        {
            var slot = n == 1 ? first : $"{first}.{n}";
            if (RefSha(c, root, slot) is not { } existing || existing == sha)
            {
                return slot;
            }
        }

        return null;
    }

    /// <summary>
    /// Moves <paramref name="branch"/> at <paramref name="sha"/> to its archive slot (<see cref="ArchiveSlot"/>) and deletes the head, only
    /// while the head still names <paramref name="sha"/>. The slot is created only while absent; one already at <paramref name="sha"/> is
    /// reused. Returns the slot (null when none was free) and, when a step failed, what failed.
    /// </summary>
    internal static (string? Ref, string? Failure) MoveToArchive(RosterContext c, string root, string branch, string sha)
    {
        if (ArchiveSlot(c, root, branch, sha) is not { } archiveRef)
        {
            var last = $"{ArchiveRef(c, branch)}.{ArchiveSlots}";
            return (null, $"archive-ref-exists {last} at {RefSha(c, root, last)}");
        }

        if (RefSha(c, root, archiveRef) is null)
        {
            var created = ReleaseGate.Git(c, root, "update-ref", "-m", "ah branch archive", archiveRef, sha, string.Empty);
            if (!created.Ok)
            {
                return (archiveRef, $"git update-ref {archiveRef} failed: {created.Detail}");
            }
        }

        var deleted = ReleaseGate.Git(c, root, "update-ref", "-d", "refs/heads/" + branch, sha);
        return (archiveRef, deleted.Ok ? null : $"git update-ref -d refs/heads/{branch} failed: {deleted.Detail}");
    }

    /// <summary><c>git status --porcelain</c> paths of a work tree (ignored files never count), at most <paramref name="max"/>; null when git fails.</summary>
    internal static List<string>? DirtyPaths(RosterContext c, string tree, int max = 10)
    {
        var status = ReleaseGate.Git(c, tree, "status", "--porcelain", "--untracked-files=all");
        return status.Ok ? status.Stdout.Split('\n').Where(l => l.Length > 3).Select(l => l[3..]).Take(max).ToList() : null;
    }
}
