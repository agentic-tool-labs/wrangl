using Ah.Commands;
using Ah.Core.Json;

namespace Ah.Cli.Tests;

/// <summary>ah2-1326 (adr-107): a spent lane child team record is removed with its lead, by stream-done or by the lead's dismiss.</summary>
public sealed partial class RosterTeamVerbTests
{
    private (int Code, string Stdout, string Stderr) DismissLead(string name = "so-1")
    {
        var token = TokenOf(Roster("dismiss", name, "--plan", "--ignore-release", "--team", "proj").Stdout);
        return Roster("dismiss", name, "--close", "--confirm", "--ignore-release", "--plan-token", token, "--team", "proj");
    }

    private bool TeamListed(string name)
    {
        var (code, stdout, stderr) = Roster("teams");
        Assert.True(code == 0, stdout + stderr);
        return JsonText.Parse(stdout).Member("teams")!.Value.AsArray().Any(t => t.Member("name")?.AsString() == name);
    }

    private static string? LaneRemoved(string stdout) =>
        JsonText.Parse(stdout).Member("lane_team_removed") is { IsText: true } t ? t.AsString() : null;

    [Fact]
    public void B1326StreamDoneThenDismissOfTheLeadRemovesTheEmptyLaneTeam()
    {
        _ = TransferTeam();
        _eventMail = new RecordingMail();

        var done = Roster("stream-done", "s1", "--team", "proj");
        Assert.True(done.Code == 0, done.Stdout + done.Stderr);
        Assert.Null(LaneRemoved(done.Stdout));
        Assert.True(TeamListed(Lane));

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Lane, LaneRemoved(stdout));
        Assert.False(TeamListed(Lane));
    }

    [Fact]
    public void B1326ALeadDismissedFirstThenStreamDoneRemovesTheEmptyLaneTeam()
    {
        _ = TransferTeam();
        _eventMail = new RecordingMail();
        var dismissed = DismissLead();
        Assert.True(dismissed.Code == 0, dismissed.Stdout + dismissed.Stderr);
        Assert.Null(LaneRemoved(dismissed.Stdout));
        Assert.True(TeamListed(Lane));

        var (code, stdout, stderr) = Roster("stream-done", "s1", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Lane, LaneRemoved(stdout));
        Assert.False(TeamListed(Lane));
    }

    [Fact]
    public void B1326NegativeStreamDoneDryRunRemovesNothing()
    {
        _ = TransferTeam();
        _eventMail = new RecordingMail();
        Assert.Equal(0, DismissLead().Code);

        var (code, stdout, stderr) = Roster("stream-done", "s1", "--dry-run", "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));
    }

    [Fact]
    public void B1326NegativeALaneTeamThatStillHasAMemberRowIsKept()
    {
        var (_, home) = TransferTeam();
        var differing = "{\"role\":\"reviewer\",\"name\":\"other\",\"route\":\"peer\",\"transport_id\":\"%77\",\"model\":\"sonnet\"}";
        _ = LaneWithOwnMember(home, "proj", "s1", differing);
        _eventMail = new RecordingMail();
        Assert.Equal(0, Roster("stream-done", "s1", "--team", "proj").Code);

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));
    }

    /// <summary>run6 AM1.2: a member rehomed into the manager at stream-done keeps its stream and may still use the child file.</summary>
    [Fact]
    public void B1326NegativeALaneTeamIsKeptWhileARehomedMemberStandsAndAStreamDoneReRunClearsItAfter()
    {
        var (_, home) = TransferTeam();
        var kid = "{\"role\":\"reviewer\",\"name\":\"kid\",\"route\":\"peer\",\"transport_id\":\"%3\",\"model\":\"sonnet\",\"stream\":\"s1\"}";
        _ = LaneWithOwnMember(home, "proj", "s1", kid);
        _eventMail = new RecordingMail();
        var done = Roster("stream-done", "s1", "--team", "proj");
        Assert.True(done.Code == 0, done.Stdout + done.Stderr);
        Assert.Contains("kid", JsonText.Parse(done.Stdout).Member("reverted")!.Value.AsArray().Select(v => v.AsString()));

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));

        var gone = DismissLead("kid");
        Assert.True(gone.Code == 0, gone.Stdout + gone.Stderr);
        Assert.Null(LaneRemoved(gone.Stdout));
        var again = Roster("stream-done", "s1", "--team", "proj");
        Assert.True(again.Code == 0, again.Stdout + again.Stderr);
        Assert.Equal(Lane, LaneRemoved(again.Stdout));
        Assert.False(TeamListed(Lane));
    }

    /// <summary>run6 AM2.3: a child member on the child's own sub-stream is rehomed with a stream other than the lane's; its stamp keeps the child.</summary>
    [Fact]
    public void B1326NegativeALaneTeamIsKeptWhileAMemberRehomedFromItOnAnotherStreamStands()
    {
        var (path, home) = TransferTeam();
        var kid = "{\"role\":\"reviewer\",\"name\":\"kid\",\"route\":\"peer\",\"transport_id\":\"%3\",\"model\":\"sonnet\",\"stream\":\"sub1\"}";
        _ = LaneWithOwnMember(home, "proj", "s1", kid);
        _eventMail = new RecordingMail();
        var done = Roster("stream-done", "s1", "--team", "proj");
        Assert.True(done.Code == 0, done.Stdout + done.Stderr);
        Assert.Equal(Lane, RowOf(path, "kid").Member("rehomed_from")!.Value.AsString());

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));
    }

    /// <summary>Plants a manager row named <c>kid</c> while Rehome tells it, between the manager read and the manager write.</summary>
    private sealed class PlantingMail(Action plant) : IRosterEventMail
    {
        public IReadOnlyList<string> SendEvent(string cwd, string hierarchyDir, string id, string eventName, string text, JsonObject data, IReadOnlyList<string> recipients)
        {
            plant();
            return recipients;
        }
    }

    /// <summary>ah2-1354: a rehome whose manager write wrote nothing leaves the child row, so the lane child is kept.</summary>
    [Fact]
    public void B1354NegativeAChildRowWhoseManagerCopyFailedStaysAndKeepsTheLaneTeam()
    {
        var (path, home) = TransferTeam();
        var kid = "{\"role\":\"reviewer\",\"name\":\"kid\",\"route\":\"peer\",\"transport_id\":\"%3\",\"model\":\"sonnet\",\"stream\":\"s1\"}";
        var lanePath = LaneWithOwnMember(home, "proj", "s1", kid);
        _eventMail = new PlantingMail(() =>
        {
            var manager = JsonText.Parse(_sandbox.TeamText(path)).AsObject().Clone();
            var rows = new JsonArray();
            foreach (var row in manager["members"].AsArray())
            {
                rows.Add(row);
            }

            rows.Add(JsonText.Parse("{\"role\":\"reviewer\",\"name\":\"kid\",\"route\":\"peer\",\"transport_id\":\"%44\",\"model\":\"sonnet\"}"));
            manager["members"] = rows;
            _sandbox.PlantTeam(path, JsonText.Stringify(manager, 0));
        });

        var done = Roster("stream-done", "s1", "--team", "proj");

        Assert.True(done.Code == 0, done.Stdout + done.Stderr);
        Assert.Single(JsonText.Parse(_sandbox.TeamText(lanePath)).Member("members")!.Value.AsArray(), m => m.Member("name")!.Value.AsString() == "kid");
        Assert.Equal("%44", RowOf(path, "kid").Member("transport_id")!.Value.AsString());
        Assert.False(JsonText.Parse(done.Stdout).Member("reverted") is { IsArray: true } reverted && reverted.AsArray().Any(v => v.AsString() == "kid"));
        _eventMail = new RecordingMail();

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));
    }

    [Fact]
    public void B1326NegativeAUserClosedLaneTeamIsKept()
    {
        var (_, home) = TransferTeam();
        var lanePath = Path.Combine(home, "teams", Lane + ".json");
        var closed = JsonText.Parse(_sandbox.TeamText(lanePath)).AsObject().Clone();
        closed["closed"] = new JsonObject { ["at"] = "2026-12-01T00:00:00.000Z", ["by"] = "user" };
        _sandbox.PlantTeam(lanePath, JsonText.Stringify(closed, 0));
        _eventMail = new RecordingMail();
        Assert.Equal(0, Roster("stream-done", "s1", "--team", "proj").Code);

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.NotNull(_sandbox.TeamText(lanePath));
    }

    [Fact]
    public void B1326NegativeTheLeadOfAStreamNotDoneLeavesItsLaneTeam()
    {
        _ = TransferTeam();
        _eventMail = new RecordingMail();

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));
    }

    [Fact]
    public void B1326NegativeALeadWhoseCloseIsNotVerifiedLeavesItsLaneTeam()
    {
        _ = TransferTeam();
        _eventMail = new RecordingMail();
        Assert.Equal(0, Roster("stream-done", "s1", "--team", "proj").Code);
        _runner.Output = argv => argv.Contains("list-panes") ? "%9\n" : string.Empty;

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 1, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));
    }

    [Fact]
    public void B1326NegativeATeamWhoseParentNamesAnotherStreamIsNeverTouched()
    {
        var (_, home) = TransferTeam(withChild: false);
        _sandbox.PlantTeam(
            Path.Combine(home, "teams", Lane + ".json"),
            $"{{\"version\":1,\"team_id\":\"t\",\"orchestrator\":{{\"session_id\":\"so\",\"pid\":{Self},\"pid_start\":\"{FakeRunner.SelfStart}\"}},\"members\":[],\"parent\":{{\"team\":\"proj\",\"stream\":\"s9\"}},\"workstream\":{{\"state\":\"dissolved\"}}}}");
        _eventMail = new RecordingMail();
        Assert.Equal(0, Roster("stream-done", "s1", "--team", "proj").Code);

        var (code, stdout, stderr) = DismissLead();

        Assert.True(code == 0, stdout + stderr);
        Assert.Null(LaneRemoved(stdout));
        Assert.True(TeamListed(Lane));
    }
}
