namespace Ah.Hierarchy.Tests;

/// <summary>A status replays health from recorded facts, so the read state has to survive the recording.</summary>
public sealed class BacklogRecordedReadStateTests
{
    private const long Day = 24 * 3600 * 1000L;

    private static IReadOnlyList<object?[]> Rows(string sql, string? reopenedAt) =>
        sql.Contains("COUNT(*)", StringComparison.Ordinal) ? [["now", "not_started", 1L]]
        : sql.Contains("updated_ms", StringComparison.Ordinal) ? [["now", "not_started", 0L, null, "b1", reopenedAt]]
        : [];

    private static PlanItem Child(string state, string parent = "b1") =>
        new("c1", "T", state, "2026-11-04T00:00:00.000Z", null, null, [], null, null, null) { Parent = parent };

    private static BacklogHealth Replayed(params PlanItem[] items) => ReplayedReopened(null, items);

    private static BacklogHealth ReplayedReopened(string? reopenedAt, params PlanItem[] items) =>
        Backlog.HealthFromFacts(Backlog.HealthFacts((sql, _) => Rows(sql, reopenedAt), "/d", items), "/d", 20 * Day, null);

    /// <summary>b721 Amendment 1 R2: the reopen time and the child's done time survive the recording.</summary>
    [Fact]
    public void ADoneItemClosedBeforeTheReopenDoesNotCountOnReplayAndNegativeOneClosedAfterOrNeverReopenedDoes()
    {
        const string Reopened = "2026-11-05T00:00:00.000Z";
        var old = Child("done") with { DoneAt = Reopened };

        Assert.Equal(1, ReplayedReopened(Reopened, old).Items["now"]["not_started"]);
        Assert.Equal(1, ReplayedReopened(Reopened, old with { DoneAt = "2026-11-05T00:00:01.000Z" }).Items["now"]["in_progress"]);
        Assert.Equal(1, ReplayedReopened(Reopened, old with { DoneAt = null }).Items["now"]["in_progress"]);
        Assert.Equal(1, ReplayedReopened(null, old).Items["now"]["in_progress"]);
    }

    [Fact]
    public void ARowInReviewIsNotStaleOnReplay()
    {
        var health = Replayed(Child("in_review"));
        Assert.Equal(0, health.Stale);
        Assert.Equal(1, health.Items["now"]["in_review"]);
    }

    [Fact]
    public void NegativeAQueuedItemOrAnotherRowsItemLeavesTheRowStaleOnReplay()
    {
        Assert.Equal(1, Replayed().Stale);
        Assert.Equal(1, Replayed(Child("next")).Stale);
        Assert.Equal(1, Replayed(Child("in_review", "b2")).Stale);
    }
}
