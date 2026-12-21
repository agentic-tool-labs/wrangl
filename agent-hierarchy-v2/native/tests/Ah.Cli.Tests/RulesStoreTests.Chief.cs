using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>b835: a chief Orchestrator's shell names no team file, so the rules and spend verbs take the one team its live session owns.</summary>
public sealed partial class RulesStoreTests
{
    private const string Decided = "{\"kind\":\"decided\",\"item\":\"x\",\"source\":\"s\",\"question\":\"merge now?\",\"options\":[\"yes\",\"no\"],\"default\":\"a\",\"choice\":null,\"decider\":null,"
        + "\"rationale\":\"r\",\"revert\":\"v\",\"review\":false,\"why_user\":null,\"dangerous\":false,\"exchange\":null}";

    /// <summary>Team <paramref name="team"/>, owned by <paramref name="session"/>, which is this process and registered.</summary>
    private void Own(string team, string session)
    {
        var file = Path.Combine(_dir, "teams", team + ".json");
        TestPlant.Team(_graph.Roster, _graph.Writer, file, $$"""{"version":1,"team_id":"t-{{team}}","orchestrator":{"pid":1,"session_id":"{{session}}"},"members":[{"role":"implementor","name":"{{team}}-impl"}]}""");
        FakeRunner.RegisterSelf(_graph.Mailbox, session, file, "orchestrator@" + team);
    }

    private (int Code, string Out, string Err) Spend(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = SpendVerb.Run(_context, [.. args, "--cwd", _cwd], stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private (int Code, string Text) DecideBy(string rule, params string[] more)
    {
        var context = new CliContext(_context.Env, new RecordingExec(), new FakeRunner(), "ah", _sandbox.Executable("install/ah"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph),
            () => new DecisionCaller(new CutoverCaller(CutoverCallerKind.User, "user"), [], "o", System.Environment.ProcessId, "start", "ttys000"));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = Ah.Cli.Verbs.Msg.MsgVerb.Run(context, ["decision", "add", "--rule", rule, "--json", Decided, .. more, "--cwd", _cwd], stdout, stderr);
        return (code, stdout.ToString() + stderr.ToString());
    }

    [Fact]
    public void TheChiefsOwnTeamAnswersRulesAndSpendAndAnotherSessionsTeamDoesNot()
    {
        Own("tm", "s-chief");
        AddRule("--team", "tm", "--key", "t", "--text", "team text");
        AddRule("--repo", "--key", "r", "--text", "repo text");

        // negative: a session that owns no team is answered as before, and never by tm
        _vars["CLAUDE_CODE_SESSION_ID"] = "s-other";
        Assert.Equal(2, Rules("goal", "--text", "ship v1").Code);
        Assert.Empty(StoredGoals());
        Assert.Null(TextOf(List(), "t"));
        Assert.Contains("\"team\":null", Spend("add", "1", "credits", "--what", "a", "--json").Out, StringComparison.Ordinal);

        _vars["CLAUDE_CODE_SESSION_ID"] = "s-chief";
        var set = Rules("goal", "--text", "ship v1");
        Assert.True(set.Code == 0, set.Err);
        Assert.Equal("tm", Assert.Single(StoredGoals()).Scope);
        Assert.StartsWith("ship v1\n", Rules("goal").Out, StringComparison.Ordinal);
        var listed = List();
        Assert.Equal("team text", TextOf(listed, "t"));
        Assert.Equal("repo text", TextOf(listed, "r"));
        Assert.Contains("\"team\":\"tm\"", Spend("add", "2", "credits", "--what", "a", "--json").Out, StringComparison.Ordinal);

        // an explicit --team still wins over the owned one
        Assert.Equal(0, SetGoal("tn", "other").Code);
        Assert.StartsWith("other\n", Rules("goal", "--team", "tn").Out, StringComparison.Ordinal);
        Assert.Null(TextOf(List("--team", "tn"), "t"));

        // and so does the caller's own team as a member
        _vars["WRANGL_TEAM_FILE"] = Path.Combine(_dir, "teams", "tn.json");
        Assert.StartsWith("other\n", Rules("goal").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void AChiefOfSeveralTeamsIsAskedForOneAndIsStillAnsweredWhereItWas()
    {
        Own("tm", "s-chief");
        Own("tn", "s-chief");
        AddRule("--team", "tm", "--key", "t", "--text", "team text");
        AddRule("--repo", "--key", "r", "--text", "repo text");
        _vars["CLAUDE_CODE_SESSION_ID"] = "s-chief";
        const string Several = "you own 2 teams (\"tm\", \"tn\")";

        var goal = Rules("goal", "--text", "ship v1");
        Assert.Equal(2, goal.Code);
        Assert.Contains(Several + "; name one: --team <name>", goal.Err, StringComparison.Ordinal);
        Assert.Empty(StoredGoals());

        var list = Rules("list");
        Assert.Equal(0, list.Code);
        Assert.Contains("repo text", list.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("team text", list.Out, StringComparison.Ordinal);
        Assert.Contains(Several, list.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(Several, Rules("list", "--team", "tm").Err, StringComparison.Ordinal);

        var spend = Spend("add", "1", "credits", "--what", "a", "--json");
        Assert.Equal(0, spend.Code);
        Assert.Contains("\"team\":null", spend.Out, StringComparison.Ordinal);
        Assert.Contains(Several, spend.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void ATeamsDecisionRuleDecidesForItsChiefAndNotForAnotherTeamsOrSeveral()
    {
        Own("tm", "s-chief");
        Assert.Equal(0, Rules("propose", "--team", "tm", "--key", "merge", "--text", "green CI is enough", "--applies", "a reviewed branch", "--choose", "merge it").Code);
        Assert.Equal(0, Rules("accept", "merge").Code);
        _vars["CLAUDE_CODE_SESSION_ID"] = "s-chief";

        var own = DecideBy("merge");
        Assert.True(own.Code == 0, own.Text);

        var other = DecideBy("merge", "--team", "tn");
        Assert.Equal(2, other.Code);
        Assert.Contains("unknown-rule", other.Text, StringComparison.Ordinal);
        Assert.Contains("unknown-rule", DecideBy("merge", "--team", "@default").Text, StringComparison.Ordinal);

        Own("tn", "s-chief");
        var several = DecideBy("merge");
        Assert.Equal(2, several.Code);
        Assert.Contains("you own 2 teams", several.Text, StringComparison.Ordinal);
    }
}
