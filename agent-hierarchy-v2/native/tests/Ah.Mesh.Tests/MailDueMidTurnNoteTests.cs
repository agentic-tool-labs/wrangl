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
    public void AnIdleMembersPeerNoteIsHandedOverAtThisPollAndNegativeABusyMembersWaits()
    {
        // ah2-1215: an idle member is prompted with a peer's plain note at once
        var idle = Rig();
        idle.Send("n1", text: "amend step 3");
        // nearest non-match: the same note to a busy member waits for its next tool call or turn
        var busy = Rig();
        busy.Send("n1", text: "amend step 3");

        var idleAnswer = Due(idle, TimeSpan.FromSeconds(5), DoorbellCarrier.Prompt, busy: false);
        var busyAnswer = Due(busy, TimeSpan.FromSeconds(5), DoorbellCarrier.Prompt);

        Assert.Equal(["n1"], idleAnswer.Ids);
        Assert.NotNull(idleAnswer.Prompt);
        Assert.Empty(busyAnswer.Ids);
        Assert.Null(busyAnswer.Prompt);
    }

    [Fact]
    public void ANoteAlreadyShownInAToolDigestIsNotHandedOverAgainOnceIdle()
    {
        var rig = Rig();
        rig.Send("n1", text: "amend step 3");

        var tool = Due(rig, TimeSpan.FromSeconds(5), DoorbellCarrier.Tool);
        var idle = Due(rig, TimeSpan.FromSeconds(10), DoorbellCarrier.Prompt, busy: false);

        Assert.Equal(["n1"], tool.Ids);
        Assert.Empty(idle.Ids);
        Assert.Null(idle.Prompt);
    }

    /// <summary>Review F2: the idle prompt's [ah-entry] marker is acked by the prompt hook before the same turn's digest is built, so the note is shown once.</summary>
    [Fact]
    public void AnIdleMembersPromptedNoteIsAckedByThePromptAndNotShownAgainInTheDigest()
    {
        var rig = Rig();
        rig.Send("n1", text: "amend step 3");

        var answer = Due(rig, TimeSpan.FromSeconds(5), DoorbellCarrier.Prompt, busy: false);
        Assert.Equal(["n1"], answer.Ids);
        Assert.Contains("n1", Digest(rig).Select(d => d.Id));
        _ = rig.Fx.Hooks.AckFromPrompt("s-b", answer.Prompt);

        Assert.True(rig.Fx.Mailbox.IsAcked(rig.BoxB, "n1"));
        Assert.DoesNotContain("n1", Digest(rig).Select(d => d.Id));
    }

    [Fact]
    public void AnIdleMembersNoteFromItsLeadIsHandedOverAtOnce()
    {
        var lead = Rig();
        lead.Send("n1", from: "orchestrator@tm", session: null, text: "go with option B");

        var fromLead = Due(lead, TimeSpan.FromMinutes(1), DoorbellCarrier.Prompt, busy: false);

        Assert.Equal(["n1"], fromLead.Ids);
        Assert.NotNull(fromLead.Prompt);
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
