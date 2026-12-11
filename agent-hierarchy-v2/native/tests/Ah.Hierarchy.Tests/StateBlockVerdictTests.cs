using Ah.Core.Json;

namespace Ah.Hierarchy.Tests;

/// <summary>The state block's member and workstream words read the member's verdict; an unproven member is never dead.</summary>
public sealed class StateBlockVerdictTests
{
    private const double Now = 1780315200000;

    private static string Block(Func<string, JsonValue, string?>? verdict)
    {
        var fixture = StatusEntriesFixture.Create();
        var dir = StatusEntriesFixture.Pool(fixture.R);
        Directory.CreateDirectory(Path.Combine(dir, "teams"));
        File.WriteAllText(Path.Combine(dir, "teams", "tm.json"), """
            {"team_id":"T1","members":[
            {"name":"found","role":"architect","route":"pane","transport_id":"%1"},
            {"name":"up","role":"architect","route":"pane","transport_id":"%2"},
            {"name":"down","role":"architect","route":"pane","transport_id":"%3"},
            {"name":"blind","role":"architect","route":"pane","transport_id":"%4"}],
            "streams":{"w1":{"sub_orchestrator":"up"},"w2":{"sub_orchestrator":"down"},"w3":{"sub_orchestrator":"blind"},
            "w4":{"state":"done","done_at":"2026-06-01T11:00:00.000Z","sub_orchestrator":"blind"},"w5":{"state":"open"},
            "w6":{"state":"done","closed":"2026-06-01T10:00:00.000Z"},"w7":{"state":"done","done_at":"2026-05-30T12:00:00.000Z"}}}
            """);
        // w1's lane child team, with one open and one answered exchange of its own
        File.WriteAllText(Path.Combine(dir, "teams", "tm-c1.json"), """{"team_id":"C1","parent":{"team":"tm","stream":"w1"},"members":[]}""");
        var msgs = Path.Combine(dir, "msgs");
        Directory.CreateDirectory(msgs);
        foreach (var (id, slug) in new[] { ("20260601-110000-aaaa", "lane-open"), ("20260601-110000-bbbb", "lane-closed") })
        {
            _ = Ah.TestKit.TestMsgStore.Plant(Path.Combine(msgs, $"{id}--implementor--{slug}--request.md"), $"---\nid: {id}\ntype: request\nto: implementor\nfrom: sub-orchestrator\nslug: {slug}\nparent: null\nteam: tm-c1\ncreated: 2026-06-01T11:00:00Z\n---\n\nbody\n");
        }

        _ = Ah.TestKit.TestMsgStore.Plant(Path.Combine(msgs, "20260601-110000-bbbb--sub-orchestrator--lane-closed--response.md"), "---\nid: 20260601-110000-bbbb\ntype: response\nto: sub-orchestrator\nfrom: implementor\nslug: lane-closed\nparent: null\nteam: tm-c1\ncreated: 2026-06-01T11:30:00Z\n---\n\nreply\n");
        fixture.Peers(dir, "{\"type\":\"peer\",\"ts\":\"2026-06-01T11:59:50.000Z\",\"name\":\"found\",\"role\":\"architect\",\"status\":\"up\",\"pid\":1}");
        var resolved = JsonText.Parse("""{"enabled":true,"roles":{"architect":{"model":"opus"}},"cwd":"/x","team":"tm","ownedTeams":[]}""").AsObject();
        return fixture.Services(memberVerdict: verdict).Roster.BuildStateBlock(dir, resolved, "repo", JsonValue.FromString("opus"), null, null, Now);
    }

    private static string? ByName(JsonValue member) => member.Member("name")!.Value.AsString() switch
    {
        "up" => "live",
        "down" => "proven_dead",
        "blind" => "unknown",
        _ => null,
    };

    [Fact]
    public void AMemberLineWithNoRowSaysItsVerdict()
    {
        // A found row keeps busy or idle: the contract cases of lib-hier/buildStateBlock pin those two words.
        var block = Block((_, member) => ByName(member));

        Assert.Contains("architect=up live", block, StringComparison.Ordinal);
        Assert.Contains("architect=down gone", block, StringComparison.Ordinal);
        Assert.Contains("architect=blind not-seen", block, StringComparison.Ordinal);
    }

    [Fact]
    public void AWorkstreamLineSaysDeadOnlyForAProvenDeath()
    {
        var block = Block((_, member) => ByName(member));

        Assert.Contains("workstream w1: up live ", block, StringComparison.Ordinal);
        Assert.Contains("workstream w2: down dead ", block, StringComparison.Ordinal);
        Assert.Contains("workstream w3: blind unknown ", block, StringComparison.Ordinal);
    }

    [Fact]
    public void AFinishedStreamSaysDoneAndAStreamWithNoLeadIsListed()
    {
        var block = Block((_, member) => ByName(member));

        Assert.Contains("workstream w4: done ", block, StringComparison.Ordinal);
        Assert.DoesNotContain("workstream w4: blind", block, StringComparison.Ordinal);
        Assert.Contains("workstream w5: open, no lead", block, StringComparison.Ordinal);
        // negative: an open stream with a lead keeps its lead's verdict, not "done"
        Assert.DoesNotContain("workstream w3: done", block, StringComparison.Ordinal);
        // a record from before done_at falls back to `closed`; one done over 24 h ago is counted, not listed
        Assert.Contains("workstream w6: done 2h", block, StringComparison.Ordinal);
        Assert.DoesNotContain("workstream w7", block, StringComparison.Ordinal);
        Assert.Contains("+1 done: ah roster stream-status", block, StringComparison.Ordinal);
    }

    [Fact]
    public void ALaneChildTeamsOpenExchangeCountsAndItsAnsweredOneDoesNot()
    {
        var block = Block((_, member) => ByName(member));

        Assert.Contains("open exchanges: 1 — 20260601-110000-aaaa implementor lane-open ", block, StringComparison.Ordinal);
        Assert.DoesNotContain("lane-closed", block, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeWithNoVerdictAMemberIsNotSeenAndAWorkstreamIsNotDead()
    {
        var block = Block(null);

        Assert.Contains("architect=up not-seen", block, StringComparison.Ordinal);
        Assert.Contains("workstream w2: down unknown ", block, StringComparison.Ordinal);
        Assert.DoesNotContain(" dead ", block, StringComparison.Ordinal);
    }
}
