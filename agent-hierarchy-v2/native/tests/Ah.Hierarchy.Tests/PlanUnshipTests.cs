using Ah.Core.Json;

namespace Ah.Hierarchy.Tests;

/// <summary>The <c>unship</c> event and the <c>unshipped</c> state (spec unshipped-tracking §4.1, §4.2, Amendment 2 G2/G3; slice S2).</summary>
public sealed class PlanUnshipTests
{
    private const string Sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    // A5.5 (S2 review F1): the work log reads an unship row as a state change, not as an unknown event's name
    [Fact]
    public void TheWorkLogReadsUnshipAsAStateChange()
    {
        JsonValue[] rows = [JsonText.Parse(Row("add", ",\"title\":\"T\"")), JsonText.Parse(Row("unship", Rec()))];
        Assert.Equal("state", Work.PlanEntries(rows, static _ => static r => r)[^1].Type);
    }

    // b839: the mismatches a done adds to its note never make the note too long to write
    [Theory]
    [InlineData(null, true)]
    [InlineData("QA passed", true)]
    [InlineData("long", false)] // negative: the caller's own note over the limit is still refused, not cut
    public void ADoneWithManyMismatchesIsWritten(string? note, bool written)
    {
        note = note == "long" ? new string('n', 301) : note;
        var state = ProgressFormat.FoldPlan(string.Join('\n', Row("add", ",\"title\":\"T\""), Row("unship", Rec())));
        var mismatches = string.Join(',', Enumerable.Range(0, 8).Select(static i => $"\"predates-item:{new string((char)('a' + (i % 6)), 40)}\""));
        var check = JsonText.Parse($"{{\"branch_input\":\"ah/x\",\"branch\":\"ah/x\",\"branch_commits\":[],\"recorded_tiers\":[],\"recorded\":[\"{Sha}\"],\"mismatches\":[{mismatches}]}}");
        var row = JsonText.Parse(Row("done", note is null ? null : $",\"note\":\"{note}\"")).AsObject();

        var (stamped, _) = ShipSubstitution.Apply(row, state.Items.Single(), check);

        Assert.Equal("done", stamped["event"].AsString());
        Assert.StartsWith(note ?? "shipped: ancestor; mismatches: ", stamped["note"].AsString(), StringComparison.Ordinal);
        Assert.Equal(written ? null : "the note is longer than 300 characters", ProgressFormat.RefusePlanRow(stamped, state, import: true));
    }

    /// <summary>A record object; a null argument leaves its key out.</summary>
    private static string Rec(string? branch = "\"ah/x\"", string? tip = "\"" + Sha + "\"", string? shas = "[\"" + Sha + "\"]", string? count = "1", string? why = "\"awaiting-merge\"", string? left = "\"only the merge\"", string? decider = "\"team\"", string? more = null)
    {
        var parts = new List<string>();
        void Add(string key, string? value)
        {
            if (value is not null)
            {
                parts.Add($"\"{key}\":{value}");
            }
        }

        Add("branch", branch);
        Add("tip", tip);
        Add("unshipped", shas);
        Add("unshipped_count", count);
        Add("why", why);
        Add("left", left);
        Add("decider", decider);
        return ",\"unshipped\":{" + string.Join(',', parts) + more + "}";
    }

    private static string Row(string ev, string? extra = null) =>
        $"{{\"v\":1,\"ts\":\"2026-12-05T10:00:00Z\",\"team\":\"\",\"stream\":\"s\",\"item\":\"b1\",\"event\":\"{ev}\"{extra},\"by\":\"o\"}}";

    private static PlanItem Fold(params string[] rows) => ProgressFormat.FoldPlan(string.Join('\n', [Row("add", ",\"title\":\"T\""), .. rows])).Items.Single();

    private static string? Refuse(string extra) =>
        ProgressFormat.RefusePlanRow(JsonText.Parse(Row("unship", extra)), ProgressFormat.FoldPlan(Row("add", ",\"title\":\"T\"")), import: false);

    [Fact]
    public void UnshipFoldsToUnshippedWithItsRecord()
    {
        var item = Fold(Row("start"), Row("unship", Rec(more: ",\"held_by\":\"ah2-824\",\"mismatches\":[\"predates-item:e8abac5\",\"none-recorded\"]") + ",\"commits\":[\"abcdef1\"]"));
        Assert.Equal(PlanStates.Unshipped, item.State);
        Assert.Null(item.Branch); // b644: the record's branch is not the item's own
        Assert.Equal("ah/x", item.JudgedBranch);
        Assert.Equal(["abcdef1"], item.Commits);
        var r = item.Unshipped!;
        Assert.Equal(("ah/x", Sha, "awaiting-merge", "only the merge", "team", "ah2-824"), (r.Branch, r.Tip, r.Why, r.Left, r.Decider, r.HeldBy));
        Assert.Equal([Sha], r.Unshipped);
        Assert.Equal(1, r.Count);
        Assert.Equal(["predates-item:e8abac5", "none-recorded"], r.Mismatches);
    }

    [Fact]
    public void UnshippedIsOpenAndDisplaysAsUnshipped()
    {
        var item = Fold(Row("unship", Rec()));
        Assert.True(ChecklistRules.IsOpen(item));
        Assert.Equal("unshipped", ChecklistRules.DisplayState(item));
        Assert.Contains("- [ ] T", ProgressFormat.RenderChecklistBlock(ProgressFormat.FoldPlan(string.Join('\n', Row("add", ",\"title\":\"T\""), Row("unship", Rec())))), StringComparison.Ordinal);
    }

    [Fact]
    public void UnblockDoesNotLeaveUnshipped() => Assert.Equal(PlanStates.Unshipped, Fold(Row("unship", Rec()), Row("unblock")).State);

    [Fact]
    public void ABlockOnAnUnshippedItemReleasesBackToUnshipped() =>
        Assert.Equal(PlanStates.Unshipped, Fold(Row("unship", Rec()), Row("block", ",\"note\":\"n\""), Row("unblock")).State);

    [Fact]
    public void StartAndDoneLeaveUnshippedAndTheRecordStays()
    {
        var started = Fold(Row("unship", Rec()), Row("start"));
        Assert.Equal(PlanStates.InProgress, started.State);
        Assert.NotNull(started.Unshipped);
        Assert.Equal(PlanStates.Done, Fold(Row("unship", Rec()), Row("done", ",\"commits\":[\"abcdef1\"]")).State);
    }

    // b644: the record's branch judges the item only while it is unshipped and only when it names one
    [Fact]
    public void AnUnshipKeepsTheItemsOwnBranch()
    {
        var report = Row("report", ",\"branch\":\"ah/own\"");
        var item = Fold(report, Row("unship", Rec()));
        Assert.Equal(("ah/own", "ah/x", "ah/x"), (item.Branch, item.Unshipped!.Branch, item.JudgedBranch));
        Assert.Equal("ah/own", Fold(report, Row("unship", Rec()), Row("start")).JudgedBranch);
        Assert.Equal("ah/own", Fold(report, Row("unship", Rec(branch: "\"\""))).JudgedBranch);
    }

    // b644: opening a done item again retires the record's branch, or the item would hold that branch for good
    [Theory]
    [InlineData("reopen")]
    [InlineData("start")]
    public void OpeningADoneItemAgainRetiresTheRecordsBranch(string open)
    {
        var user = Rec(decider: "\"user\"", more: ",\"held_tip\":\"" + Sha + "\"");
        var before = Fold(Row("unship", user)).Unshipped!;
        var after = Fold(Row("unship", user), Row("done"), Row(open)).Unshipped!;
        Assert.Equal(string.Empty, after.Branch);
        Assert.Equal(("user", Sha, Sha), (after.Decider, after.HeldTip, after.Tip));
        Assert.Equal(before.Unshipped, after.Unshipped);
    }

    [Theory]
    [InlineData("ah/x", "start")] // never cleared
    [InlineData("ah/x", "done")]
    [InlineData("ah/x", "done", "drop")]
    [InlineData("ah/x", "done", "note")]
    [InlineData("ah/y", "done", "unship")] // the new record stands whole
    public void OtherwiseTheRecordKeepsItsBranch(string branch, params string[] events) =>
        Assert.Equal(branch, Fold([Row("unship", Rec()), .. events.Select(static e => Row(e, e == "unship" ? Rec(branch: "\"ah/y\"") : null))]).Unshipped!.Branch);

    [Fact]
    public void UnshipIsAStateChange()
    {
        var fold = new PlanFold();
        fold.ApplyText(string.Join('\n', Row("add", ",\"title\":\"T\""), Row("unship", Rec())));
        Assert.Contains(fold.Changes, c => c.Kind == "state" && c.To == PlanStates.Unshipped);
    }

    [Fact]
    public void TheBacklogDocRoundTripsTheRecordAndDropsUnknownKeys()
    {
        var item = Fold(Row("unship", Rec(more: ",\"held_by\":\"ah2-824\",\"mismatches\":[\"none-recorded\"],\"extra\":1")));
        var doc = Backlog.ToDoc(item);
        Assert.DoesNotContain("extra", doc, StringComparison.Ordinal);
        Assert.Equal(item.Unshipped!.Why, Backlog.FromDoc(doc)!.Unshipped!.Why);
        Assert.Equal(item.Unshipped.Mismatches, Backlog.FromDoc(doc)!.Unshipped!.Mismatches);
        Assert.Equal("ah2-824", Backlog.FromDoc(doc)!.Unshipped!.HeldBy);
    }

    [Fact]
    public void ADocWithNoRecordHasNoUnshippedKey()
    {
        var doc = Backlog.ToDoc(Fold(Row("start")));
        Assert.DoesNotContain("unshipped", doc, StringComparison.Ordinal);
        Assert.Null(Backlog.FromDoc(doc)!.Unshipped);
    }

    [Fact]
    public void AWholeRecordIsAccepted()
    {
        Assert.Null(Refuse(Rec()));
        Assert.Null(Refuse(Rec(branch: "\"\"", tip: "\"\"", shas: "[]", count: "0", why: "\"unverified: golden-unresolved\"", left: "\"done\"", decider: "\"user\"")));
    }

    [Theory]
    [InlineData("")] // no record
    [InlineData(",\"unshipped\":[]")] // record not an object
    public void ARowWithNoRecordObjectIsRefused(string extra) => Assert.NotNull(Refuse(extra));

    public static TheoryData<string> BadRecords() => new()
    {
        Rec(branch: null),
        Rec(tip: null),
        Rec(tip: "\"XYZ\""),
        Rec(tip: "\"abcdef1\""), // short sha: tip must be 40 hex
        Rec(tip: "\"\""), // empty tip without unverified
        Rec(shas: null),
        Rec(shas: "[\"abcdef1\"]"), // short sha in the list
        Rec(count: null), // count always present
        Rec(count: "2"), // count above a list under 50
        Rec(count: "0"), // count below the list
        Rec(why: "\"pausedx\""), // nearest non-code
        Rec(why: "\"Paused\""),
        Rec(why: null),
        Rec(why: "\"paused:\""), // colon with no text
        Rec(why: "\"unverified\""), // unverified with no reason
        Rec(left: "\" \""),
        Rec(left: null),
        Rec(decider: null),
        Rec(decider: "\"lead\""),
        Rec(more: ",\"held_by\":\"Not A Slug\""),
        Rec(more: ",\"mismatches\":[]"), // absent when empty
        Rec(more: ",\"mismatches\":[\"stale:abcdef1\"]"), // unknown kind
        Rec(more: ",\"mismatches\":[\"not-found:xyz\"]"),
        Rec(more: ",\"mismatches\":[\"none-recorded:abcdef1\"]"),
    };

    [Theory]
    [MemberData(nameof(BadRecords))]
    public void AnIncompleteOrBadRecordIsRefused(string extra) => Assert.NotNull(Refuse(extra));

    private static string? RefuseRow(string ev, string extra) =>
        ProgressFormat.RefusePlanRow(JsonText.Parse(Row(ev, extra)), ProgressFormat.FoldPlan(Row("add", ",\"title\":\"T\"")), import: false);

    private static string Abandon(string decidedBy = "\"team:ah2-implementor\"", string? answer = null, string why = "\"stale\"", string branch = "\"ah/x\"", string tip = "\"" + Sha + "\"") =>
        $",\"abandon\":{{\"why\":{why},\"decided_by\":{decidedBy}{(answer is null ? string.Empty : ",\"answer\":" + answer)},\"branch\":{branch},\"tip\":{tip}}}";

    [Fact]
    public void ADropWithAWholeAbandonIsAccepted()
    {
        Assert.Null(RefuseRow("drop", ",\"note\":\"n\"" + Abandon()));
        Assert.Null(RefuseRow("drop", ",\"note\":\"n\"" + Abandon("\"user\"", "\"q12\"")));
    }

    public static TheoryData<string, string> BadAbandons() => new()
    {
        { "drop", Abandon("\"user\"") }, // the user decided, no answered question named
        { "drop", Abandon("\"user\"", "\"12\"") },
        { "drop", Abandon("\"team:\"") },
        { "drop", Abandon("\"team\"") },
        { "drop", Abandon("\"lead\"") },
        { "drop", Abandon(why: "\" \"") },
        { "drop", Abandon(why: "\"" + new string('w', 201) + "\"") },
        { "drop", Abandon(branch: "\"\"") },
        { "drop", Abandon(tip: "\"abcdef1\"") },
        { "drop", ",\"abandon\":\"stale\"" },
        { "done", ",\"commits\":[\"abcdef1\"]" + Abandon() }, // abandon only on a drop
        { "unship", Rec() + Abandon() },
    };

    [Theory]
    [MemberData(nameof(BadAbandons))]
    public void ABadOrMisplacedAbandonIsRefused(string ev, string extra) => Assert.NotNull(RefuseRow(ev, extra));

    [Fact]
    public void PlanRowWritesBothRecordsAndTheyPassTheValidator()
    {
        var record = new UnshipRecord("ah/x", Sha, [Sha], 1, "paused", "rework", "user", "ah2-59", ["none-recorded"]);
        var unship = ProgressFormat.PlanRow("2026-12-05T10:00:00Z", string.Empty, "s", "b1", "unship", "o", unshipped: record);
        var state = ProgressFormat.FoldPlan(Row("add", ",\"title\":\"T\""));
        Assert.Null(ProgressFormat.RefusePlanRow(unship, state, import: false));
        Assert.Equal(record.Why, ProgressFormat.UnshipOf(unship["unshipped"])!.Why);

        var drop = ProgressFormat.PlanRow("2026-12-05T10:00:00Z", string.Empty, "s", "b1", "drop", "o", note: "n", abandon: new AbandonRecord("stale", "user", "q3", "ah/x", Sha));
        Assert.Null(ProgressFormat.RefusePlanRow(drop, state, import: false));
        Assert.False(ProgressFormat.PlanRow("t", string.Empty, "s", "b1", "drop", "o").ContainsKey("abandon"));
    }

    [Fact]
    public void LimitsAreHeld()
    {
        string Shas(int n) => "[" + string.Join(',', Enumerable.Range(0, n).Select(i => $"\"{i:x40}\"")) + "]";
        string Mism(int n) => "[" + string.Join(',', Enumerable.Range(0, n).Select(i => $"\"not-found:{i:x7}\"")) + "]";
        Assert.Null(Refuse(Rec(shas: Shas(50), count: "50", why: "\"paused: " + new string('w', 200) + "\"", left: "\"" + new string('l', 400) + "\"")));
        Assert.Null(Refuse(Rec(shas: Shas(50), count: "73"))); // more than 50: the first 50 and the full count
        Assert.NotNull(Refuse(Rec(shas: Shas(49), count: "73"))); // more counted than listed under 50
        Assert.NotNull(Refuse(Rec(shas: Shas(51), count: "51")));
        Assert.NotNull(Refuse(Rec(why: "\"paused: " + new string('w', 201) + "\"")));
        Assert.NotNull(Refuse(Rec(left: "\"" + new string('l', 401) + "\"")));
        Assert.Null(Refuse(Rec(more: ",\"mismatches\":" + Mism(9))));
        Assert.NotNull(Refuse(Rec(more: ",\"mismatches\":" + Mism(10))));
    }
}
