using Ah.Core.Json;
using Ah.Watch.Model;

namespace Ah.Watch.Tests;

/// <summary>ah2-960: a member's display name on its status row reaches the status slice and the member view body as it is, and a row without one adds no key.</summary>
public sealed class DisplayNamePassThroughTests
{
    private const string Dir = "/h/.ah";

    private sealed class Reader(JsonObject member) : IViewStateReader
    {
        public JsonValue Read(string domain, string op, string hierarchyDir, JsonObject args) => (domain + "." + op) switch
        {
            "status.stamp" => new JsonObject { ["stamp"] = "1:10" },
            "status.read" => new JsonObject { ["schema"] = 1, ["teams"] = JsonValue.FromArray([new JsonObject { ["team"] = "t", ["members"] = JsonValue.FromArray([member]) }]) },
            _ => JsonValue.Null,
        };
    }

    private static JsonValue SliceMember(JsonObject member)
    {
        var change = Assert.Single(new StatusLane(new Reader(member), () => [Dir]).Reread(Dir, 0).Changes);
        return JsonText.Parse(System.Text.Encoding.UTF8.GetString(change.Body!)).Member("teams")!.Value.AsArray()[0].Member("members")!.Value.AsArray()[0];
    }

    [Fact]
    public void TheStatusSliceCarriesAMembersDisplayName()
    {
        var served = SliceMember(new JsonObject { ["name"] = "t-dev", ["display_name"] = "Winston" });

        Assert.Equal(("t-dev", "Winston"), (served.Member("name")!.Value.AsString(), served.Member("display_name")!.Value.AsString()));
    }

    [Fact]
    public void NegativeTheStatusSliceAddsNoDisplayNameToARowWithoutOneAndDropsAKeyThatIsNotListed()
    {
        var served = SliceMember(new JsonObject { ["name"] = "t-dev", ["display_name_note"] = "x" });

        Assert.Equal("{\"name\":\"t-dev\"}", JsonText.Stringify(served, 0));
    }

    [Fact]
    public void TheMemberViewBodyCarriesTheStatusRowsDisplayName()
    {
        var src = new ModelSource { TeamName = "alpha" }.Member("impl");
        src.Status["impl"]["display_name"] = "Winston";

        Assert.Equal("Winston", src.Build(src.Paths().Member).Obj("body")!.Str("display_name"));
    }

    [Fact]
    public void NegativeTheMemberViewBodyHasNoDisplayNameKeyForARowWithoutOne()
    {
        var src = new ModelSource { TeamName = "alpha" }.Member("impl");

        Assert.False(src.Build(src.Paths().Member).Obj("body")!.TryGetValue("display_name", out _));
    }
}
