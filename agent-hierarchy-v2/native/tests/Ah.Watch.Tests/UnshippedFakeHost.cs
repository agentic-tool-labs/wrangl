using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Launch;

namespace Ah.Watch.Tests;

/// <summary>A bare host for the unshipped pass alone: its git, facts, slug lookup and write log; every other member throws.</summary>
internal sealed class UnshippedFakeHost(IProcessRunner git) : IBareHost
{
    public List<JsonObject> Journalled { get; } = [];

    public List<UnshippedWrite> Writes { get; } = [];

    public UnshippedFacts? Facts { get; set; }

    public string? Slug { get; set; }

    public List<WatchMail> Mails { get; } = [];

    /// <summary>The settings the pass reads; legacy (<c>all</c>, <c>needs-you</c>) so the tests written before adr-120 keep their meaning.</summary>
    public UnshippedSettings Settings { get; set; } = new("all", "needs-you", true);

    public UnshippedSettings UnshippedSettings(string dir) => Settings;

    public IProcessRunner? UnshippedGit => git;

    public UnshippedFacts? UnshippedFacts(string dir, string? team) => Facts;

    public ShipBranchHints? UnshippedHints(string dir, WorkRow row, PlanItem plan) => new(null, Slug, null);

    public IReadOnlyList<UnshippedApplied> ApplyUnshipped(IReadOnlyList<UnshippedWrite> writes)
    {
        Writes.AddRange(writes);
        return [.. writes.Select(static w => new UnshippedApplied(w, w.Item ?? "q1", null))];
    }

    public IReadOnlyList<StallTeam> Teams() => throw new NotImplementedException();

    public void Journal(JsonObject row) => Journalled.Add(row);

    public bool Owner() => throw new NotImplementedException();

    public IReadOnlyList<BareRow> Rows(StallTeam team) => throw new NotImplementedException();

    public BareVerdict Check(StallTeam team, BareRow row, BareSighting? earlier) => throw new NotImplementedException();

    public void SetMark(StallTeam team, string member, BareMark? mark) => throw new NotImplementedException();

    public void Mail(WatchMail mail) => Mails.Add(mail);

    public JsonValue? ReadRecord(StallTeam team, string member) => throw new NotImplementedException();

    public void WriteRecord(StallTeam team, string member, JsonObject record) => throw new NotImplementedException();

    public bool RecoveryEnabled => throw new NotImplementedException();

    public void DisableRecovery(StallTeam team, string member, string reason) => throw new NotImplementedException();

    public JsonValue? ReadControl(StallTeam team, string member) => throw new NotImplementedException();

    public string? AgentStatus(StallTeam team, BareRow row) => throw new NotImplementedException();

    public IReadOnlyList<string> OpenWork(StallTeam team, BareRow row) => throw new NotImplementedException();

    public int BackgroundOpen(StallTeam team, string? sessionId) => throw new NotImplementedException();

    public string? ReBrief(StallTeam team, BareRow row) => throw new NotImplementedException();

    public bool Terminate(int pid, string? pidStart) => throw new NotImplementedException();

    public bool WaitExit(int pid, string? pidStart, TimeSpan wait) => throw new NotImplementedException();

    public string? Relaunch(StallTeam team, BareRow row, string sessionId) => throw new NotImplementedException();

    public bool Verified(StallTeam team, BareRow row, int oldPid, string sessionId) => throw new NotImplementedException();
}
