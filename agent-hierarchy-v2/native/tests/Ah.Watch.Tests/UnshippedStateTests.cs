using Ah.Core.Json;
using Ah.Watch.Model;

namespace Ah.Watch.Tests;

/// <summary>ah2-1194 A5.5 (S2 review F3): the watch counts the <c>unshipped</c> state and reads a stream holding one as open, never done.</summary>
public sealed class UnshippedStateTests
{
    [Fact]
    public void AStreamWithAnUnshippedItemIsInProgressAndNegativeNoneIsNotStarted()
    {
        Assert.Contains("unshipped", ProgressLane.CountStateNames);
        Assert.Equal("in_progress", PlanSummaryComposer.StatusOf(JsonText.Parse("{\"counts\":{\"unshipped\":1}}")));
        Assert.Equal("not_started", PlanSummaryComposer.StatusOf(JsonText.Parse("{\"counts\":{}}")));
    }

    /// <summary>ah2-1194 S9: a plan with one unshipped item puts it on the Board's Unshipped column at checklist rank 7; the nearest open state, next, stays in Next at 8.</summary>
    [Theory]
    [InlineData("unshipped", "unshipped", 7)]
    [InlineData("next", "next", 8)]
    public void AnUnshippedItemIsOnTheBoardsUnshippedColumnAtRankSevenAndNegativeANextItemIsNot(string state, string column, int rank)
    {
        var now = DateTimeOffset.Parse("2026-12-05T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        var item = PlanItemsLane.Placed(
            JsonValue.FromObject(new JsonObject { ["stream"] = "s", ["items"] = new JsonArray { JsonValue.FromObject(new JsonObject { ["key"] = "a", ["state"] = state, ["owner"] = "impl-1", ["updated_at"] = "2026-12-04T23:00:00Z" }) }, ["truncated"] = false }), null, now).Member("items")!.Value.AsArray()[0];
        Assert.Equal(column, item.Member("column")!.Value.AsString());
        Assert.Equal(rank, (int)item.Member("checklist_rank")!.Value.AsNumber());
    }

    /// <summary>ah2-1194 S9: an unshipped item is never handed out as next work, and holds its backlog parent; negative: the same item at next is handed out.</summary>
    [Fact]
    public void AnUnshippedItemIsNeverNextAndHoldsItsParentAndNegativeANextItemIsNext()
    {
        Ah.Hierarchy.WorkItemView View(long n, string item, string state, string? parent = null) =>
            new(new Ah.Hierarchy.WorkRow(n, "", "backlog", item, null, null, null, 0),
                new Ah.Hierarchy.PlanItem(item, item, state, "2026-12-01T00:00:00Z", null, null, [], null, null, null, Wave: "now") { Parent = parent });

        Assert.Null(new Ah.Hierarchy.WorkBoard([View(1, "b1", "unshipped")], []).Next(["b1"], null));
        Assert.Equal("b1", new Ah.Hierarchy.WorkBoard([View(1, "b1", "next")], []).Next(["b1"], null)?.Row.Item);
        Assert.Null(new Ah.Hierarchy.WorkBoard([View(1, "b1", "next"), View(2, "b2", "unshipped", parent: "b1")], []).Next(["b1"], null));
    }
}
