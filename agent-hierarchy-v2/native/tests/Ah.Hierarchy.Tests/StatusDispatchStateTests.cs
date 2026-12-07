using Ah.Core.Json;
using Ah.Core.Time;

namespace Ah.Hierarchy.Tests;

/// <summary>
/// ah2-1319 (adr-101): a dispatch's <c>states</c> is a schedule, with entries the clock has not reached yet; <c>state</c> is the
/// entry reached at the document's <c>written_at</c>.
/// </summary>
public sealed class StatusDispatchStateTests
{
    private const string Id = "20260528-000010-wimp";

    private sealed class Live : IMemberLiveness
    {
        public MemberRegistrationLiveness? ForMember(string memberName, string team) =>
            $"{memberName}@{team}" == "t-implementor@t" ? new MemberRegistrationLiveness("s-impl", true, "running") : null;

        public bool PidIdentityLive(int pid, string? recordedStart) => true;
    }

    private static JsonObject DispatchAt(StatusEntriesFixture fixture, long nowMs)
    {
        var services = fixture.Services();
        services.Core.Liveness = new Live();
        var doc = ((HierLib)services.Status).ReadStatus(fixture.StatusDirs[1], nowMs, fixture.StatusDirs[1]);
        return doc["teams"].AsArray().SelectMany(t => t.Prop("dispatches").AsArray()).Single(d => d.Prop("id").AsString() == Id).AsObject();
    }

    [Fact]
    public void ANewDispatchToALiveMemberReadsWorkingWithItsScheduleIntactAndStalledOnceTheClockPassesTheStalledInstant()
    {
        var fixture = StatusEntriesFixture.Create();
        Assert.True(Timestamps.TryParseMs(DispatchAt(fixture, StatusEntriesFixture.T0)["sent_at"].AsString(), out var sent));

        var fresh = DispatchAt(fixture, (long)sent);

        Assert.Equal("medium", fresh["eta"].AsString());
        Assert.Equal(["working", "overdue", "stalled"], fresh["states"].AsArray().Select(s => s.Prop("state").AsString()));
        Assert.Equal("working", fresh["state"].AsString());

        var tMs = (long)fresh["eta_ms"].AsNumber();
        var later = DispatchAt(fixture, (long)sent + (tMs * 3 / 2) + 1_000);

        Assert.Equal("stalled", later["state"].AsString());
        Assert.Equal(["working", "overdue", "stalled"], later["states"].AsArray().Select(s => s.Prop("state").AsString()));
    }

    // negative: one second before the stalled instant the dispatch is overdue, not stalled (a reached overdue still shows)
    [Fact]
    public void NegativeJustBeforeTheStalledInstantTheDispatchReadsOverdue()
    {
        var fixture = StatusEntriesFixture.Create();
        Assert.True(Timestamps.TryParseMs(DispatchAt(fixture, StatusEntriesFixture.T0)["sent_at"].AsString(), out var sent));
        var tMs = (long)DispatchAt(fixture, (long)sent)["eta_ms"].AsNumber();

        Assert.Equal("overdue", DispatchAt(fixture, (long)sent + (tMs * 3 / 2) - 1_000)["state"].AsString());
    }
}
