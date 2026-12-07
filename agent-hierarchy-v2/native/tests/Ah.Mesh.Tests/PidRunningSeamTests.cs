using System.Reflection;
using System.Runtime.Versioning;
using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Core.Time;
using Ah.Hierarchy;
using Ah.TestKit;

namespace Ah.Mesh.Tests;

/// <summary>The process seam of one-liveness.md §3: each reading's answer under both policies, and the core member over JSON.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class PidRunningSeamTests
{
    private const string Start = "Wed Nov  4 11:00:00 2026";

    /// <summary>A mailbox any call to fails: the seam must never read registrations (the doorbell holds its lock).</summary>
    public class NoMailbox : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new InvalidOperationException("the seam read the mailbox: " + targetMethod?.Name);
    }

    private sealed class Procs : IProcessTable, IProcessInspector
    {
        private readonly Dictionary<int, (string Start, string Command, bool Owned)> _running = new()
        {
            [101] = (Start, "claude", true),
            [103] = ("Thu Nov  5 15:00:00 2026", "claude", true),
            [104] = (Start, "/bin/zsh", true),
            [105] = (Start, "claude", false),
        };

        public IReadOnlyList<int>? Ancestors(int pid) => null;

        public bool? HasAncestor(int pid, int candidate) => null;

        public string? StartTime(long pid) => _running.TryGetValue((int)pid, out var p) ? p.Start : null;

        public string? Command(int pid) => CommandLine(pid);

        public bool PidAlive(int pid) => _running.ContainsKey(pid);

        public bool PidOwned(int pid) => _running.TryGetValue(pid, out var p) && p.Owned;

        public string? CommandLine(int pid) => _running.TryGetValue(pid, out var p) ? p.Command : null;
    }

    private static readonly Procs Processes = new();

    private static Ah.Hierarchy.IMemberLiveness Seam(DateTimeOffset? boot = null) =>
        MeshModule.CreateMemberLiveness(DispatchProxy.Create<IMailbox, NoMailbox>(), Processes, Processes, () => boot);

    [Theory]
    [InlineData(0, Start, true, false, false)] // no reading
    [InlineData(200, Start, true, false, false)] // absent, and the mailbox is never read to find a reference
    [InlineData(105, Start, true, false, false)] // another user's process
    [InlineData(101, Start, true, true, true)] // same start
    [InlineData(103, Start, true, false, false)] // reused: started after the record
    [InlineData(101, "not a start", true, false, true)] // start can't be compared
    [InlineData(101, "local", true, true, true)] // an older record's local-time form of the same start
    [InlineData(101, null, true, true, true)] // no start, harness command line
    [InlineData(104, null, true, false, true)] // no start, command line not the harness
    [InlineData(104, null, false, true, true)] // not a claude harness: no command-line test
    public void EachReadingGivesEachPolicysAnswer(int pid, string? start, bool claude, bool proven, bool runningOrUnknown)
    {
        if (start == "local")
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(new DateTime(2026, 11, 4, 11, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Local);
            start = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{local:ddd MMM} {local.Day,2} {local:HH:mm:ss yyyy}");
        }

        Assert.Equal(proven, Seam().PidRunning(pid, start, LivenessPolicy.ProvenRunning, claude));
        Assert.Equal(runningOrUnknown, Seam().PidRunning(pid, start, LivenessPolicy.RunningOrUnknown, claude));
    }

    [Fact]
    public void ARecordFromBeforeTheBootIsNotRunningUnderEitherPolicyAndOneFromAfterIs()
    {
        var rebooted = Seam(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
        var running = Seam(new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.Zero));

        Assert.False(rebooted.PidRunning(101, Start, LivenessPolicy.ProvenRunning));
        Assert.False(rebooted.PidRunning(101, Start, LivenessPolicy.RunningOrUnknown));
        Assert.True(running.PidRunning(101, Start, LivenessPolicy.ProvenRunning));
        Assert.True(running.PidRunning(101, Start, LivenessPolicy.RunningOrUnknown));
    }

    /// <summary>A mailbox that holds no registrations and calls none live.</summary>
    public class EmptyMailbox : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.ReturnType == typeof(bool) ? false : targetMethod?.ReturnType == typeof(IReadOnlyList<JsonObject>) ? Array.Empty<JsonObject>() : null;
    }

    [Fact]
    public void AMemberIsFoundOnlyByAnExactAddressInARegistrationsAddressListAndNegativeANearAddressIsNot()
    {
        var seam = MeshModule.CreateMemberLiveness(DispatchProxy.Create<IMailbox, EmptyMailbox>(), Processes, Processes, () => null);
        static JsonObject Reg(string session, JsonArray addresses) =>
            new() { ["session_id"] = session, ["pid"] = 101, ["pid_start"] = Start, ["at"] = "2026-11-04T11:00:00Z", ["addresses"] = addresses };

        var near = Reg("near", [5, "imp@tm2", "xmp@tm", JsonValue.Null]);
        var exact = Reg("exact", ["lead@tm", "imp@tm"]);

        Assert.Equal("exact", seam.ForMember("imp", "tm", [near, exact])?.SessionId);
        Assert.Null(seam.ForMember("imp", "tm", [near]));
        Assert.Null(seam.ForMember("imp", "tm", [Reg("empty", [])]));
    }

    private static JsonObject AddressReg(string session, int pid, DateTimeOffset at, bool ended = false)
    {
        var row = new JsonObject { ["session_id"] = session, ["pid"] = pid, ["pid_start"] = Start, ["at"] = at.ToString("O"), ["addresses"] = new JsonArray { "x@t" } };
        if (ended)
        {
            row["ended"] = true;
        }

        return row;
    }

    private static IMemberLiveness Seam() => MeshModule.CreateMemberLiveness(DispatchProxy.Create<IMailbox, EmptyMailbox>(), Processes, Processes, () => null);

    [Fact]
    public void ALaterStampedEndedRegistrationLosesToTheLiveOneAndNegativeTwoLiveRowsStillGoByNewestAt()
    {
        var now = DateTimeOffset.UtcNow;
        var ended = AddressReg("old", 102, now.AddMinutes(80), ended: true);
        var live = AddressReg("new", 101, now);
        var seam = Seam();

        // ah2-1282 run 4: the ended row's at is 80 min ahead of the live one's
        var picked = seam.ForMember("x", "t", [ended, live]);
        Assert.Equal("new", picked?.SessionId);
        Assert.True(picked?.Live);
        Assert.Equal("new", seam.ForMember("x", "t", [live, ended])?.SessionId);

        // negative: two live rows naming the address, the later at still wins within the rank
        var later = AddressReg("later", 101, now.AddMinutes(1));
        Assert.Equal("later", seam.ForMember("x", "t", [live, later])?.SessionId);
        // negative: only ended rows name it, at still orders them
        Assert.Equal("old", seam.ForMember("x", "t", [ended, AddressReg("older", 102, now, ended: true)])?.SessionId);
        // negative: a row without the field is not ended, so two such rows go by at as before (errs toward today)
        Assert.Equal("old", seam.ForMember("x", "t", [AddressReg("old", 102, now.AddMinutes(80)), live])?.SessionId);
    }

    [Fact]
    public void ALiveRegistrationStampedInTheFutureWithItsPidRunningReadsLive()
    {
        var future = AddressReg("future", 101, DateTimeOffset.UtcNow.AddMinutes(80));

        Assert.True(Seam().ForMember("x", "t", [future])?.Live);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(80)]
    public void AnEndedRegistrationWhosePidIsAliveIsNotLiveNotProvenDeadAndHoldsNoClaim(int aheadMinutes)
    {
        var now = DateTimeOffset.UtcNow;
        var closed = Seam().ForMember("x", "t", [AddressReg("closed", 101, now.AddMinutes(aheadMinutes), ended: true)]);

        Assert.NotNull(closed);
        Assert.False(closed.Live);
        Assert.False(closed.ProvenDead);
        Assert.True(closed.Ended);
        Assert.False(closed.HoldsClaim(now));
        Assert.Equal("its session was closed (registration ended)", closed.Why);
    }

    [Fact]
    public void AnEndedRowHoldsNoClaimAndNegativeANotEndedUnknownRowTenMinutesOldStillHolds()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(new MemberRegistrationLiveness("s", false, "unknown", now.AddMinutes(-10)).HoldsClaim(now));
        Assert.False(new MemberRegistrationLiveness("s", false, "unknown", now.AddMinutes(-10), Ended: true).HoldsClaim(now));
        Assert.True(new MemberRegistrationLiveness("s", true, "live").HoldsClaim(now));
    }

    [Fact]
    public void TheCoreGuardsThePidDelegatesWhenWiredAndIsKillZeroWhenNot()
    {
        var sandbox = UnitSandbox.Create();
        var fx = MeshFixture.Create(new Dictionary<string, string> { ["HOME"] = sandbox.Home, ["AH_HOME"] = sandbox.Root + "/ah" }, DateTimeOffset.UtcNow, sandbox.Root);
        var core = fx.Hierarchy.Core;
        var self = JsonValue.FromNumber(Environment.ProcessId);
        JsonValue? reused = JsonValue.FromString("Thu Jan  1 00:00:00 2015");

        core.Liveness = null;
        Assert.True(core.PidRunning(self, reused, LivenessPolicy.ProvenRunning)); // today's kill-0
        Assert.False(core.PidRunning(JsonValue.FromNumber(0), null, LivenessPolicy.RunningOrUnknown));

        core.Liveness = Seam();
        JsonValue? start = JsonValue.FromString(Start);
        Assert.True(core.PidRunning(JsonValue.FromNumber(101), start, LivenessPolicy.ProvenRunning));
        Assert.False(core.PidRunning(JsonValue.FromNumber(103), start, LivenessPolicy.RunningOrUnknown));
        foreach (var bad in new[] { JsonValue.FromNumber(101.5), JsonValue.FromNumber(-101), JsonValue.FromString("101"), JsonValue.FromNumber(2147483648d), JsonValue.Null })
        {
            Assert.False(core.PidRunning(bad, start, LivenessPolicy.RunningOrUnknown));
        }
    }
}
