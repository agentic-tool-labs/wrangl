using Ah.Core.Json;
using Ah.Core.Time;

namespace Ah.Watch;

/// <summary>
/// The <c>worktrees-piling-up</c> nudge (spec worktree-cleanup §5): counts each repo's linked work trees at most once per
/// <see cref="Every"/>, raises once per episode at <see cref="RaiseAt"/> and closes the episode quietly below <see cref="ClearBelow"/>.
/// The episode is kept in <see cref="IAlarmEpisodes"/>, so a daemon restart does not tell it again. It never removes or blocks anything.
/// </summary>
internal sealed class WorktreeWatch(IAlarmEpisodes episodes, Func<DateTimeOffset> now)
{
    public const string AlarmKind = "worktrees-piling-up";

    public const int RaiseAt = 30;

    public const int ClearBelow = 20;

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);

    private DateTimeOffset? _last;

    /// <summary>Whether a sample is due now; a due answer starts the next interval.</summary>
    public bool Due()
    {
        var at = now();
        if (_last is { } last && at - last < Every)
        {
            return false;
        }

        _last = at;
        return true;
    }

    /// <summary>The main work tree's path and the linked-entry count of <c>git worktree list --porcelain</c>; null when it lists nothing.</summary>
    public static (string Repo, int Linked)? Parse(string porcelain)
    {
        var trees = porcelain.Split('\n').Where(static l => l.StartsWith("worktree ", StringComparison.Ordinal)).ToList();
        return trees.Count == 0 ? null : (trees[0]["worktree ".Length..].TrimEnd('\r'), trees.Count - 1);
    }

    /// <summary>Records one count for <paramref name="repo"/>; returns the mail text when this count starts an episode, else null.</summary>
    public string? Sample(string repo, int linked)
    {
        var key = AlarmKind + "|" + repo;
        if (linked < ClearBelow)
        {
            episodes.Clear(key);
            return null;
        }

        if (episodes.Told(key) is { } told)
        {
            episodes.Tell(key, told);
            return null;
        }

        if (linked < RaiseAt)
        {
            return null;
        }

        episodes.Tell(key, Timestamps.ToIsoString(now()));
        return $"{repo}: {linked} work trees. Run Tidy C: ah roster branch-sweep -C {repo} --target <integration branch>.";
    }

    /// <summary>How long after a repo's last <c>branch-sweep.sh</c> plan the next one may run (spec housekeeping P3, Amendment 5).</summary>
    public static readonly TimeSpan PlanEvery = TimeSpan.FromHours(12);

    /// <summary>The lines of a <c>branch-sweep.sh</c> plan that would remove a work tree (its <c>worktree would-remove &lt;path&gt;</c> lines).</summary>
    public static int WouldRemove(string plan) =>
        plan.Split('\n').Count(static l => l.StartsWith("worktree would-remove ", StringComparison.Ordinal));

    /// <summary>
    /// Plans <paramref name="repo"/>'s work-tree sweep: with at least one linked tree and no plan within <see cref="PlanEvery"/>, calls
    /// <paramref name="plan"/> (the plan-mode output, or the error) and records the plan time whatever came back. Returns what it found,
    /// or null when it did not call the plan. It mails nothing; its caller decides what is due. With <paramref name="force"/> the spacing
    /// is not checked (the housekeeping job's own cadence decided); a repo with no linked tree is still not planned.
    /// </summary>
    public WorktreePlan? Plan(string repo, int linked, Func<(string? Output, string? Error)> plan, bool force = false)
    {
        var planKey = "worktree-plan|" + repo;
        var at = now();
        if (linked < 1
            || (!force && episodes.Entry(planKey)?.Get("plan_at") is { IsText: true } ran
                && DateTimeOffset.TryParse(ran.AsString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var planned)
                && at - planned < PlanEvery))
        {
            return null;
        }

        var (output, error) = plan();
        episodes.Put(planKey, new JsonObject { ["plan_at"] = Timestamps.ToIsoString(at) });
        return output is null || error is not null
            ? new WorktreePlan(repo, 0, at, error ?? "no plan output")
            : new WorktreePlan(repo, WouldRemove(output), at, null);
    }
}

/// <summary>One <c>branch-sweep.sh</c> plan of a repo: how many work trees it would remove and when it ran; <see cref="Error"/> set (and the count 0) when it failed.</summary>
public sealed record WorktreePlan(string Repo, int WouldRemove, DateTimeOffset PlanAt, string? Error);
