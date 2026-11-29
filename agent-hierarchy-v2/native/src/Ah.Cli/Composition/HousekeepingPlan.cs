using Ah.Core.Json;
using Ah.Watch;

namespace Ah.Cli.Composition;

/// <summary>
/// What one team home's <c>housekeeping-plan</c> tick reads (spec housekeeping P5, Amendment 5). Every member that costs a process or a
/// walk is a function, so a tick that plans nothing pays only for the marks, the stamps of due components and the ship and disk reads.
/// </summary>
internal sealed record HousekeepingFacts(
    string Repo,
    string WorktreesMark,
    Func<string, DateTimeOffset?> Mark,
    Func<DateTimeOffset?> RepoStamp,
    Func<DateTimeOffset?> ScratchStamp,
    Func<DateTimeOffset?> LastShip,
    bool Low,
    Func<WorktreePlan?> PlanWorktrees,
    Func<(int Count, long Bytes, string? Error)> PlanScratch,
    Func<(IReadOnlyList<string> Streams, string? Error)> PlanStreams);

/// <summary>
/// The daemon's housekeeping plan: when each component (a repo's work trees, scratch, done streams) is planned, and what
/// <c>&lt;team home&gt;/housekeeping-due.json</c> then says. It plans and writes; it never removes anything.
/// </summary>
internal static class HousekeepingPlan
{
    internal const string DueFile = "housekeeping-due.json";

    /// <summary>How often the job looks at the marks; a tick that plans nothing only stats and compares times.</summary>
    internal static readonly TimeSpan Period = TimeSpan.FromMinutes(5);

    /// <summary>How long a mark must be quiet before it plans, so a disband of six members plans once.</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromMinutes(5);

    /// <summary>The catch-all: every component that is not due is planned at least this often.</summary>
    internal static readonly TimeSpan CatchAll = TimeSpan.FromHours(12);

    /// <summary>While free space stays low, the low-space trigger plans at most this often.</summary>
    internal static readonly TimeSpan LowEvery = TimeSpan.FromHours(1);

    /// <summary>Free space under this many bytes, or under <see cref="LowRatio"/> of the volume, is low.</summary>
    internal const long LowBytes = 20L << 30;

    internal const double LowRatio = 0.10;

    internal static bool IsLow(long free, long total) => free < LowBytes || free < total * LowRatio;

    /// <summary>One tick of one team home: the due file that follows <paramref name="prior"/> (the last one written, or null).</summary>
    internal static JsonObject Tick(JsonValue prior, HousekeepingFacts f, DateTimeOffset now)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        long? Ms(JsonValue? v) => v is { Kind: JsonKind.Number } n ? (long)n.AsNumber() : null;
        var lowAt = Ms(prior.Member("low_disk_at"));
        var lowFires = f.Low && (lowAt is null || nowMs - lowAt >= (long)LowEvery.TotalMilliseconds);
        if (lowFires)
        {
            lowAt = nowMs;
        }

        bool Plans(long? planAt, bool due, string mark, DateTimeOffset? shipAt = null) =>
            planAt is not { } at
            || (f.Mark(mark) is { } m && m.ToUnixTimeMilliseconds() > at && now - m >= Quiet)
            || (!due && ((shipAt is { } s && s.ToUnixTimeMilliseconds() > at) || nowMs - at >= (long)CatchAll.TotalMilliseconds || lowFires));

        // a due component whose stamp is newer than its plan has cleared: the next plan starts a new episode
        long? Held(JsonValue row, Func<DateTimeOffset?> stamp) =>
            Ms(row.Member("due_since")) is { } since && !(stamp() is { } st && st.ToUnixTimeMilliseconds() > Ms(row.Member("plan_at"))) ? since : null;
        static JsonValue Num(long? v) => v is { } x ? JsonValue.FromNumber(x) : JsonValue.Null;

        var errors = new JsonArray();

        // worktrees: one row, this home's repo
        var tree = prior.Member("worktrees") is { IsArray: true } rows && rows.AsArray().Count > 0 ? rows.AsArray()[0] : JsonValue.Null;
        var treeDue = Held(tree, f.RepoStamp);
        JsonObject treeRow;
        if (Plans(Ms(tree.Member("plan_at")), treeDue is not null, f.WorktreesMark, f.LastShip()))
        {
            var plan = f.PlanWorktrees();
            var count = plan?.Error is null ? plan?.WouldRemove ?? 0 : 0;
            var due = count > 0;
            treeRow = new JsonObject { ["repo"] = f.Repo, ["would_remove"] = JsonValue.FromNumber(count), ["plan_at"] = JsonValue.FromNumber(nowMs), ["due_since"] = Num(due ? treeDue ?? nowMs : null) };
            if (plan?.Error is { } error)
            {
                treeRow["error"] = error;
            }
        }
        else
        {
            treeRow = tree.AsObject().Clone();
            treeRow["due_since"] = Num(treeDue);
        }

        if (treeRow.Get("error") is { IsText: true } treeError)
        {
            errors.Add($"{f.Repo}: {treeError.AsString()}");
        }

        // scratch: the machine-wide stamp clears it
        var scratch = prior.Member("scratch") is { IsMap: true } s ? s : JsonValue.Null;
        var scratchDue = Held(scratch, f.ScratchStamp);
        JsonObject scratchRow;
        if (Plans(Ms(scratch.Member("plan_at")), scratchDue is not null, Ah.Commands.CommandsModule.HousekeepingScratchMark))
        {
            var (count, bytes, error) = f.PlanScratch();
            var due = error is null && count > 0;
            scratchRow = new JsonObject { ["would_remove"] = JsonValue.FromNumber(error is null ? count : 0), ["bytes"] = JsonValue.FromNumber(error is null ? bytes : 0), ["plan_at"] = JsonValue.FromNumber(nowMs), ["due_since"] = Num(due ? scratchDue ?? nowMs : null) };
            if (error is not null)
            {
                scratchRow["error"] = error;
            }
        }
        else
        {
            scratchRow = scratch.AsObject().Clone();
            scratchRow["due_since"] = Num(scratchDue);
        }

        if (scratchRow.Get("error") is { IsText: true } scratchError)
        {
            errors.Add($"scratch: {scratchError.AsString()}");
        }

        // streams: due while any is listed; clears when the next plan lists none
        var streamsDue = Ms(prior.Member("streams_due_since"));
        var streamsPlanAt = Ms(prior.Member("streams_plan_at"));
        var streams = new JsonArray();
        if (prior.Member("streams") is { IsArray: true } listed)
        {
            streams.AddRange(listed.AsArray());
        }

        var streamsError = prior.Member("streams_error") is { IsText: true } se ? se.AsString() : null;
        if (Plans(streamsPlanAt, streamsDue is not null, Ah.Commands.CommandsModule.HousekeepingStreamsMark))
        {
            var (names, error) = f.PlanStreams();
            streamsPlanAt = nowMs;
            streamsError = error;
            streams = new JsonArray();
            foreach (var name in error is null ? names : Array.Empty<string>())
            {
                streams.Add(new JsonObject { ["repo"] = f.Repo, ["stream"] = name, ["plan_at"] = JsonValue.FromNumber(nowMs) });
            }

            streamsDue = streams.Count > 0 ? streamsDue ?? nowMs : null;
        }

        if (streamsError is not null)
        {
            errors.Add($"streams: {streamsError}");
        }

        long?[] dues = [Ms(treeRow.Get("due_since")), Ms(scratchRow.Get("due_since")), streamsDue];
        var result = new JsonObject
        {
            ["due_since"] = Num(dues.Min()),
            ["worktrees"] = new JsonArray { treeRow },
            ["scratch"] = scratchRow,
            ["streams"] = streams,
            ["streams_plan_at"] = Num(streamsPlanAt),
            ["streams_due_since"] = Num(streamsDue),
            ["low_disk"] = f.Low,
            ["low_disk_at"] = Num(lowAt),
            ["errors"] = errors,
        };
        if (streamsError is not null)
        {
            result["streams_error"] = streamsError;
        }

        return result;
    }

    /// <summary>Writes <paramref name="text"/> to a temporary file beside <paramref name="path"/> and renames it over; the temporary file is removed when either step fails.</summary>
    internal static void WriteAtomically(string path, string text, Action<string, string>? writeTemp = null)
    {
        var tmp = $"{path}.tmp-{Environment.ProcessId}";
        try
        {
            (writeTemp ?? File.WriteAllText)(tmp, text);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(tmp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the next tick writes a new one
            }

            throw;
        }
    }
}
