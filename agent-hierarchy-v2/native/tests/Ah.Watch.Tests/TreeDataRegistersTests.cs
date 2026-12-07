using Ah.Core.Json;
using Ah.Watch.Model;

namespace Ah.Watch.Tests;

/// <summary>Which registration stands for a member: one that lists the team's file and names the member's address or bare name.</summary>
public sealed class TreeDataRegistersTests
{
    private static readonly TeamEntry Team = new("/d", "/d/teams/t.json", "t", JsonText.Parse("{}"), 0);

    [Theory]
    [InlineData("{\"team_files\":[\"/d/teams/t.json\"],\"address\":\"imp@t\"}", "imp", true)]
    [InlineData("{\"team_files\":[5,\"/d/teams/t.json\"],\"addresses\":[null,\"lead@t\",\"imp@t\"]}", "imp", true)]
    [InlineData("{\"team_files\":[\"/d/teams/t.json\"],\"addresses\":[\"imp\"]}", "imp", true)] // a bare name is still its own
    [InlineData("{\"team_files\":[\"/d/teams/t.json\"],\"addresses\":[\"orchestrator@t\"]}", "@orchestrator", true)]
    [InlineData("{\"team_files\":[\"/d/teams/t.json\"],\"addresses\":[\"imp@t2\",\"imp@\",7]}", "imp", false)]
    [InlineData("{\"team_files\":[\"/d/teams/t.json\"],\"addresses\":[\"@orchestrator\"]}", "@orchestrator", false)] // the lead has no bare-name form
    [InlineData("{\"team_files\":[\"/d/teams/t.json\"],\"addresses\":[\"orchestrator@t\"]}", "orchestrator", false)] // the reserved name is no member
    [InlineData("{\"team_files\":[\"/d/teams/t2.json\",\"/d/teams\"],\"address\":\"imp@t\"}", "imp", false)] // not this team's file
    [InlineData("{\"team_files\":[],\"address\":\"imp@t\"}", "imp", false)]
    [InlineData("{\"address\":\"imp@t\"}", "imp", false)]
    public void ARegistrationStandsForAMemberOnlyByTheTeamsFileAndAnExactAddressAndNegativeANearOneDoesNot(string registration, string member, bool expected) =>
        Assert.Equal(expected, TreeData.Registers(JsonText.Parse(registration), Team, member));

    private sealed class Records(Dictionary<string, LaneRecord> registrations) : IRecordView
    {
        public LaneRecord? Get(string lane, string key) => lane == RegistrationLane.LaneName ? registrations.GetValueOrDefault(key) : null;

        public IReadOnlyList<string> Keys(string lane) => lane == RegistrationLane.LaneName ? [.. registrations.Keys.Order(StringComparer.Ordinal)] : [];
    }

    private static LaneRecord Reg(string pane, long asOfMs, bool ended = false)
    {
        var row = new JsonObject { ["team_files"] = new JsonArray { "/d/teams/t.json" }, ["address"] = "imp@t", ["pane_id"] = pane };
        if (ended)
        {
            row["ended"] = true;
        }

        return new LaneRecord(JsonValue.FromObject(row), asOfMs);
    }

    private static string? PaneOf(Dictionary<string, LaneRecord> registrations) =>
        TreeData.RegistrationOf(new Records(registrations), Team, "imp") is { } r ? LaneParts.Text(r.Value, "pane_id") : null;

    [Fact]
    public void ALiveRegistrationOutranksALaterStampedEndedOneAndNegativesKeepTheNewestWithinARank()
    {
        // ah2-1282 run 4: the ended row is stamped 80 min after the live one
        Assert.Equal("live", PaneOf(new() { ["a-old"] = Reg("ended", 4_800_000, ended: true), ["b-new"] = Reg("live", 0) }));
        Assert.Equal("live", PaneOf(new() { ["z-old"] = Reg("ended", 4_800_000, ended: true), ["b-new"] = Reg("live", 0) }));
        // negative: only ended rows, the newest is served as today
        Assert.Equal("newer", PaneOf(new() { ["a"] = Reg("older", 1, ended: true), ["b"] = Reg("newer", 2, ended: true) }));
        // negative: two live rows, unchanged
        Assert.Equal("newer", PaneOf(new() { ["a"] = Reg("newer", 2), ["b"] = Reg("older", 1) }));
        // negative: a row without the field is not ended, so the later stamp wins as before
        Assert.Equal("later", PaneOf(new() { ["a"] = Reg("later", 4_800_000), ["b"] = Reg("live", 0) }));
    }

    private sealed class OneRegistration(JsonValue ended) : Ah.Watch.IViewStateReader
    {
        public JsonValue Read(string domain, string op, string hierarchyDir, JsonObject args)
        {
            var registration = new JsonObject { ["session_id"] = "s", ["address"] = "imp@t", ["at"] = "2026-12-06T12:00:00Z" };
            if (!ended.IsNull)
            {
                registration["ended"] = ended;
            }

            return domain + "." + op == "mailbox.registration" ? new JsonObject { ["registration"] = registration, ["team_files"] = new JsonArray() } : JsonValue.Null;
        }
    }

    [Fact]
    public void TheRegistrationLaneKeepsTheEndedMarkAndNegativeALiveOrFalseOneHasNone()
    {
        static JsonValue? EndedOf(JsonValue ended) => new RegistrationLane(new OneRegistration(ended), "/h").Reread("s", 0).Record!.Value.Member("ended");

        Assert.True(EndedOf(true) is { IsBool: true } e && e.AsBool());
        Assert.Null(EndedOf(JsonValue.Null));
        Assert.Null(EndedOf(false));
    }
}
