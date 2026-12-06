namespace Ah.Cli.Tests;

/// <summary>ah2-1194 E4 (spec unshipped-tracking A3.3 row 13): the user's close of a member that is not clean mails the unshipped commits of its tree.</summary>
public sealed partial class RosterTeamVerbTests
{
    /// <summary>A live implementor working in the project's real repository, released ready at its HEAD; <paramref name="unpushed"/> adds a commit origin lacks.</summary>
    private string ArrangeUserDismiss(FullMail mail, bool unpushed)
    {
        WriteCleanTeam(CleanMember(Impl, "%1", "s1").TrimEnd('}') + $",\"worktree\":\"{Project}\"}}");
        PeerUp(Impl, "%1");
        _ = ArrangeCleanRepo();
        if (unpushed)
        {
            File.WriteAllText(Path.Combine(Project, "b.txt"), "b");
            RealGit("add", "b.txt");
            RealGit("commit", "-q", "-m", "two: not pushed");
        }
        else
        {
            File.WriteAllText(Path.Combine(Project, "dirty.txt"), "uncommitted");
        }

        var head = RealGit("rev-parse", "HEAD");
        AskRelease("20261016-010000-aaaa");
        Answer("20261016-010000-aaaa", StatusSection(ReadyLine(head)));
        _plainUser = true;
        _eventMail = mail;
        return head;
    }

    [Fact]
    public void TheUsersCloseOfAMemberWithUnpushedWorkMailsItsUnshippedCommitsToTheOrchestrator()
    {
        var mail = new FullMail();
        var head = ArrangeUserDismiss(mail, unpushed: true);

        var (code, stdout, stderr) = Roster("dismiss", Impl, "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        var sent = Assert.Single(mail.Sent, s => s.Event == "unshipped-orphans");
        Assert.Equal(["orchestrator@proj"], sent.To);
        Assert.StartsWith($"ah: unshipped orphans after dismiss of {Impl}", sent.Text, StringComparison.Ordinal);
        Assert.Equal(head, sent.Data.Get("tip")!.Value.AsString());
        Assert.Equal(1, sent.Data.Get("unshipped_count")!.Value.AsNumber());
        Assert.Equal(head, Assert.Single(sent.Data.Get("unshipped")!.Value.AsArray()).AsString());
    }

    [Fact]
    public void NegativeTheUsersCloseOfAMemberWhoseCommitsAreAllOnGoldenMailsNothing()
    {
        var mail = new FullMail();
        _ = ArrangeUserDismiss(mail, unpushed: false);

        var (code, stdout, stderr) = Roster("dismiss", Impl, "--team", "proj");

        Assert.True(code == 0, stdout + stderr);
        Assert.True(Killed("%1"));
        Assert.Contains("is not clean", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(mail.Sent, static s => s.Event == "unshipped-orphans");
    }
}
