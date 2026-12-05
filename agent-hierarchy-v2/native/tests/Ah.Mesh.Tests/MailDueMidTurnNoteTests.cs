using System.Runtime.Versioning;

namespace Ah.Mesh.Tests;

/// <summary>b478: a member's own digest notes reach a busy turn at its next tool call, once; every other kind keeps its carrier.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class MailDueMidTurnNoteTests
{
    private static readonly DateTimeOffset Instant = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static MailClaimTests.Rig Rig()
    {
        var rig = MailClaimTests.Create();
        // a live mail poll on b's box: a peer's plain note to b is then a pull-routed digest note
        rig.Fx.Mailbox.WriteHeartbeat(rig.BoxB, "claude-mod", "s-b", 5000);
        return rig;
    }

    private static DueAnswer Due(MailClaimTests.Rig rig, TimeSpan after, DoorbellCarrier carrier, bool busy = true)
    {
        var due = MeshModule.CreateMailDue(rig.Fx.Mailbox, rig.Fx.Core, rig.Fx.Files, rig.Fx.Environment);
        var now = Instant + after;
        rig.Fx.Clock.UtcNow = now;
        double? busyAt = busy ? (Instant + TimeSpan.FromSeconds(1)).ToUnixTimeMilliseconds() : null;
        return due.Compute(new DueRequest("s-b", now.ToUnixTimeMilliseconds(), busyAt, 15000, new Dictionary<string, HandedState>(), null) { Carrier = carrier });
    }

    private static IReadOnlyList<DigestEntry> Digest(MailClaimTests.Rig rig) =>
        MeshModule.CreateMailDoorbell(rig.Fx.Mailbox, rig.Fx.Core, rig.Fx.Files, rig.Fx.Environment).DigestEntries("s-b", rig.Fx.Clock.UtcNow.ToUnixTimeMilliseconds());

    [Fact]
    public void ADigestNoteSentMidTurnShowsInTheNextToolCallOnceAndTheNextDigestDoesNotRepeatIt()
    {
        var rig = Rig();
        rig.Send("n1", text: "amend step 3");
        Assert.True(rig.Fx.Mailbox.IsMemberDigestNote(rig.Fx.Mailbox.ReadEntries(rig.BoxB).Entries.Single(), "b@tm", Instant.ToUnixTimeMilliseconds()));

        var prompted = Due(rig, TimeSpan.FromSeconds(5), DoorbellCarrier.Prompt);
        var first = Due(rig, TimeSpan.FromSeconds(10), DoorbellCarrier.Tool);
        var second = Due(rig, TimeSpan.FromSeconds(15), DoorbellCarrier.Tool);

        Assert.Empty(prompted.Ids);
        Assert.Equal(["n1"], first.Ids);
        Assert.StartsWith("[ah note, delivered mid-turn]\nah digest (1):\n- note from a@tm: amend step 3", first.Prompt, StringComparison.Ordinal);
        Assert.False(first.Ring);
        Assert.Empty(second.Ids);
        Assert.Null(second.Prompt);
        Assert.Empty(Digest(rig));
        Assert.True(rig.Fx.Mailbox.IsAcked(rig.BoxB, "n1"));
    }

    [Fact]
    public void AnIdleMembersPeerNoteIsHandedOverOnceItIsFiveMinutesUnreadAndNotBefore()
    {
        var rig = Rig();
        rig.Send("n1", text: "amend step 3");

        // nearest non-match: the same note one minute old still waits for the member's next turn
        var young = Due(rig, TimeSpan.FromMinutes(1), DoorbellCarrier.Prompt, busy: false);
        var aged = Due(rig, TimeSpan.FromMinutes(6), DoorbellCarrier.Prompt, busy: false);

        Assert.Empty(young.Ids);
        Assert.Null(young.Prompt);
        Assert.Equal(["n1"], aged.Ids);
        Assert.NotNull(aged.Prompt);
    }

    [Fact]
    public void AnIdleMembersNoteFromItsLeadIsHandedOverAtOnceAndNegativeAPeersIsNot()
    {
        var lead = Rig();
        lead.Send("n1", from: "orchestrator@tm", session: null, text: "go with option B");
        var peer = Rig();
        peer.Send("n1", text: "amend step 3");

        var fromLead = Due(lead, TimeSpan.FromMinutes(1), DoorbellCarrier.Prompt, busy: false);
        var fromPeer = Due(peer, TimeSpan.FromMinutes(1), DoorbellCarrier.Prompt, busy: false);

        Assert.Equal(["n1"], fromLead.Ids);
        Assert.NotNull(fromLead.Prompt);
        Assert.Empty(fromPeer.Ids);
        Assert.Null(fromPeer.Prompt);
    }

    [Fact]
    public void WithNoNoteTheToolCallGetsNoContext()
    {
        var rig = Rig();

        var answer = Due(rig, TimeSpan.FromSeconds(10), DoorbellCarrier.Tool);

        Assert.Empty(answer.Ids);
        Assert.Null(answer.Prompt);
    }

    [Fact]
    public void AQuestionNoteIsNotADigestNoteAndIsNotInToolContext()
    {
        var rig = Rig();
        rig.Send("q1", text: "QUESTION: which file?");

        var answer = Due(rig, TimeSpan.FromSeconds(10), DoorbellCarrier.Tool);

        Assert.Empty(answer.Ids);
        Assert.Null(answer.Prompt);
        Assert.False(rig.Fx.Mailbox.IsAcked(rig.BoxB, "q1"));
    }
}
