using Ah.Core.Json;

namespace Ah.Mesh.Tests;

/// <summary>ah2-998: a queued check-in or silence alarm is not delivered once a follow-up replaced its request.</summary>
public sealed class ReplacedRevalidationTests
{
    private static bool Applies(string name, Func<string, bool>? replaced) =>
        EventRevalidation.Applies(
            JsonValue.FromObject(new JsonObject { ["id"] = "e1", ["event"] = name, ["data"] = new JsonObject { ["request_id"] = "r1" } }),
            static (_, _) => false, static _ => false, static _ => false, static _ => false, static _ => false, static _ => true, static _ => true, static _ => true, null, replaced);

    [Theory]
    [InlineData("check-in-due")]
    [InlineData("peer-silent")]
    [InlineData("idle-without-report")]
    public void AnAlarmOfAReplacedRequestIsNotDeliveredAndNegativeOfAnotherRequestIs(string name)
    {
        Assert.False(Applies(name, static id => id == "r1"));
        Assert.True(Applies(name, static id => id == "r2"));
        Assert.True(Applies(name, null));
    }

    [Fact]
    public void NegativeAnAlarmOfAnotherKindOfAReplacedRequestIsStillDelivered()
    {
        Assert.True(Applies("stalled-after-compact", static _ => true));
    }
}
