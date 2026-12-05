using Ah.Core.Json;
using Ah.Watch.Model;

namespace Ah.Watch.Tests;

/// <summary>A <c>fresh</c> <c>view:</c> token on the long-poll stands for every held slice it covers (desk-stream P1).</summary>
public sealed class PollFreshTokenTests
{
    private static string[] Ids(byte[] reply) =>
        [.. JsonText.Parse(reply).Member("slices")!.Value.AsArray().Select(static s => s.Member("id")!.Value.AsString())];

    private static async Task<(ReadModel Model, long Cursor)> HeldBeforeTheCursor()
    {
        var model = new ReadModel([], new ModelOptions { SeedAtStart = false }, () => 5_000_000, epoch: "e1");
        _ = model.Store.Publish([new SliceChange("activity:d/s1", "{}"u8.ToArray()), new SliceChange("team:d/t", "{}"u8.ToArray())], 5_000_000);
        var first = JsonText.Parse(await model.PollAsync(0, "e1", ["team:d/t"], TimeSpan.Zero, TestContext.Current.CancellationToken));
        return (model, (long)first.Member("seq")!.Value.AsNumber());
    }

    [Fact]
    public async Task AFreshViewTokenSendsAHeldSliceOlderThanTheCursor()
    {
        var (model, cursor) = await HeldBeforeTheCursor();
        using var owner = model;

        var reply = await model.PollAsync(cursor, "e1", ["team:d/t", "view:members"], TimeSpan.Zero, TestContext.Current.CancellationToken, ["view:members"]);

        Assert.Equal(["activity:d/s1"], Ids(reply));
    }

    [Fact]
    public async Task AFreshViewTokenOutsideTheSubscriptionSendsNothing()
    {
        var (model, cursor) = await HeldBeforeTheCursor();
        using var owner = model;

        var reply = await model.PollAsync(cursor, "e1", ["team:d/t"], TimeSpan.Zero, TestContext.Current.CancellationToken, ["view:members"]);

        Assert.Empty(Ids(reply));
    }

    [Fact]
    public async Task WithoutFreshTheSameSubscriptionSendsNothingOlderThanTheCursor()
    {
        var (model, cursor) = await HeldBeforeTheCursor();
        using var owner = model;

        var reply = await model.PollAsync(cursor, "e1", ["team:d/t", "view:members"], TimeSpan.Zero, TestContext.Current.CancellationToken);

        Assert.Empty(Ids(reply));
    }
}
