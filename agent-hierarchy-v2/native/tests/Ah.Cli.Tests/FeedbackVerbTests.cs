using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Commands;
using Ah.Config;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Launch;
using Ah.Platform;
using Ah.Roster;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>
/// <c>ah feedback</c> (ah2-1561) over the real libraries, a sandbox and a scripted <c>gh</c>: the most-restrictive combine of the mode
/// layers, and a draft whose sensitive text never reaches the recorded <c>gh issue create</c> body. Nothing here reaches GitHub.
/// </summary>
[Collection("RosterServices")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class FeedbackVerbTests : IDisposable
{
    private const string Sha = "851843730a48c60915f077951fc6d674fa112f6d";
    private const string Token = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
    private const string Email = "pat.reporter@example.org";
    private const string TeamName = "zebracorn";

    private readonly Sandbox _sandbox = new();
    private readonly FakeRunner _runner = FakeRunner.KnowingSelf();
    private string? _postedBody;

    public FeedbackVerbTests()
    {
        Directory.CreateDirectory(Path.Combine(Project, ".git"));
        Directory.CreateDirectory(Path.Combine(Project, ".claude", "ah2", "teams"));
    }

    private string Project => Path.Combine(_sandbox.Root, "proj");

    private string RepoFile => Path.Combine(Project, ".claude", "ah2", "agent-hierarchy.json");

    private string GlobalFile => Path.Combine(_sandbox.Home, ".claude", "ah2", "agent-hierarchy.json");

    public void Dispose()
    {
        CommandsModule.ComposeRoster(() => null!);
        CommandsModule.Compose(Console.OpenStandardInput);
        _sandbox.Dispose();
    }

    private sealed class Services(ServiceGraph graph, IFileReader files, IClock clock, IAhEnvironment environment, string cwd) : IRosterCliServices
    {
        public IConfigCore Config => graph.Config;

        public IRosterCore Roster => graph.Roster;

        public HierarchyServices Hierarchy => graph.Hierarchy;

        public IAhEnvironment Environment => environment;

        public IClock Clock => clock;

        public IFileReader Files => files;

        public string CurrentDirectory => cwd;

        public int ParentPid => 4242;

        public ITeardown? Teardown => graph.Launch.Teardown;

        public IRosterLaunch? Launch => graph.Launch;

        public IRosterCallerRegistry? Callers => null;

        public IRosterOwnerProof? OwnerProof => new SessionAncestorProof(System.Environment.ProcessId);
    }

    private string Hier => Path.Combine(Project, ".claude", "ah2");

    private FakeEnv Env() => new(_sandbox.Home, _sandbox.AhHome, new Dictionary<string, string?>
    {
        ["AH_TEST"] = "1",
        ["AH_HOME"] = _sandbox.AhHome,
        ["HOME"] = _sandbox.Home,
        // a short user name the template itself contains (`### Expected`): the send must not scrub the template
        ["USER"] = "ted",
        ["WRANGL_HIERARCHY_DIR"] = Hier,
    }, new PluginInfo(_sandbox.PluginRoot, "wrangl", "0.134.10", "1"));

    private ServiceGraph Graph() => ServiceGraph.Build(PlatformModule.CreateIo(null), Env(), _runner, new FakeDaemonClient());

    /// <summary>Parks <paramref name="qid"/> naming <c>feedback:<paramref name="draft"/></c> where `msg decision park` would (the team's home) and records the user's Send.</summary>
    private void ParkAndSend(string qid, string draft)
    {
        var graph = Graph();
        var calls = graph.Hierarchy.StateCalls;
        var home = graph.Hierarchy.Messages.TeamHome(Hier, null, TeamName) is { Length: > 0 } teamHome ? teamHome : Hier;
        var question = new JsonObject
        {
            ["question"] = $"Send feedback:{draft} \"x\" to agentic-tool-labs/wrangl?",
            ["header"] = "Wrangl feedback",
            ["options"] = new JsonArray { new JsonObject { ["label"] = "Send" }, new JsonObject { ["label"] = "Don't send" } },
        };
        calls.AppendParkedQuestion(home, ParkedQuestions.ParkedLine(qid, "2026-12-11T08:00:00.000Z", TeamName, null, null, 0, question, null, "not sent"));
        ParkedQuestions.Answer(calls, home, qid, "2026-12-11T08:01:00.000Z", ["Send"], "test", "none");
    }

    private (int Code, JsonObject Out) Feedback(string? stdin, params string[] args)
    {
        var env = Env();
        var io = PlatformModule.CreateIo(null);
        var graph = ServiceGraph.Build(io, env, _runner, new FakeDaemonClient());
        // the graph's files, as RosterComposition gives a verb: the asks store is read through them
        CommandsModule.ComposeRoster(() => new Services(graph, graph.Io.Files, io.Clock, env, Project));
        CommandsModule.Compose(() => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(stdin ?? string.Empty)));
        var stdout = new StringWriter(CultureInfo.InvariantCulture);
        var code = CommandsModule.Registry.Verbs.Single(v => v.Name == "roster").Run(["feedback", .. args, "--cwd", Project], stdout, new StringWriter(CultureInfo.InvariantCulture));
        return (code, JsonText.Parse(System.Text.Encoding.UTF8.GetBytes(stdout.ToString())).AsObject());
    }

    private static void WriteMode(string path, string? raw)
    {
        if (raw is null)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, raw == "unreadable" ? "{not json" : "{\"feedback\":{\"mode\":" + raw + "}}");
    }

    // §4's layer rows: the least permissive valid value wins; a bad value or an unreadable file leaves its layer unset
    [Theory]
    [InlineData(null, null, null, "unset")]
    [InlineData("\"auto\"", null, null, "auto")]
    [InlineData("\"auto\"", "\"ask\"", null, "ask")]
    [InlineData("\"ask\"", "\"auto\"", null, "ask")]
    [InlineData(null, "\"off\"", null, "off")]
    [InlineData("\"off\"", "\"auto\"", null, "off")]
    [InlineData("\" Auto\"", null, null, "auto")]
    [InlineData("\"sometimes\"", "\"auto\"", null, "unset")]
    [InlineData("42", null, null, "unset")]
    [InlineData("true", null, null, "unset")]
    [InlineData("false", null, null, "off")]
    [InlineData("\"auto\"", "unreadable", null, "auto")]
    [InlineData(null, "\"ask\"", "\"auto\"", "unset")]
    [InlineData("\"auto\"", null, "\"off\"", "off")]
    public void TheModeIsTheMostRestrictiveValidLayer(string? user, string? project, string? repoUser, string expected)
    {
        WriteMode(GlobalFile, user);
        WriteMode(RepoFile, project);
        WriteMode(Graph().Config.RosterLevelPaths(Project).Get("repo-user")!.Value.AsString(), repoUser);

        var (code, output) = Feedback(null, "mode");

        Assert.Equal(0, code);
        Assert.Equal(expected, output["mode"].AsString());
    }

    [Fact]
    public void ADraftReachesGhOnlyScrubbedAndOnlyOnceApproved()
    {
        _sandbox.PlantTeam(Path.Combine(Project, ".claude", "ah2", "teams", TeamName + ".json"), "{\"team_id\":\"t-" + TeamName + "\",\"members\":[]}");
        _runner.Output = argv => argv switch
        {
            [.., "config", "--get", "user.email"] => Email + "\n",
            [.., "config", "--get", "user.name"] => "Patreporter\n",
            [.., "for-each-ref", _, "refs/heads"] => "main\n",
            ["gh", "issue", "list", ..] => "[]",
            ["gh", "issue", "create", ..] => Posted(argv),
            _ => string.Empty,
        };
        var input = new JsonObject
        {
            ["component"] = "ah",
            ["summary"] = "roster dismiss refuses a clean member",
            ["command"] = $"ah roster dismiss {TeamName}-architect --team {TeamName} --force",
            ["happened"] = $"Under {_sandbox.Home}/work/a.cs and {Project}/src/AcmeBilling/Pay.cs the {TeamName} team saw {Sha}, then {Token} and {Email} in the domain of main, as Patreporter146.",
            ["error_text"] = $"ah roster: refused at {_sandbox.Home}/.claude/ah2/state/x.json, not ~/.claude/ah2/../../work/escape.cs",
            ["repo_name"] = "secret-proj",
            ["expected"] = "no refusal",
            ["workaround"] = "asked @octocat, see other-org/tool#12",
        };

        Feedback(null, "mode", "ask");
        var (draftCode, draft) = Feedback(JsonText.Stringify(JsonValue.FromObject(input), 0), "draft", "--json", "-");
        var id = draft["id"].AsString();
        // an edit: send re-scrubs the caller text, never the template (`### Expected` holds the user name `ted`)
        File.AppendAllText(draft["path"].AsString(), "seen by ted\n");
        var (_, unapproved) = Feedback(null, "send", id);
        ParkAndSend("q1", "fb-00000000");
        var (_, otherDraft) = Feedback(null, "send", id, "--answer", "q1");
        Assert.DoesNotContain(_runner.Calls, argv => argv is ["gh", "issue", "create", ..]);
        ParkAndSend("q2", id);
        var (sendCode, sent) = Feedback(null, "send", id, "--answer", "q2");
        Feedback(null, "mode", "auto");
        var (_, again) = Feedback(null, "send", id);

        Assert.Equal(0, draftCode);
        Assert.Equal("drafted", draft["status"].AsString());
        Assert.Equal("repo_name", Assert.Single(draft["dropped"].AsArray()).AsString());
        Assert.Equal("awaiting-approval", unapproved["reason"].AsString());
        Assert.Equal("awaiting-approval", otherDraft["reason"].AsString());
        Assert.Equal(0, sendCode);
        Assert.Equal("sent", sent["status"].AsString());
        Assert.True(sent["rescrubbed"].AsBool());
        // auto needs no answer; the ledger then makes a second send of the id a duplicate of the first URL
        Assert.Equal("duplicate", again["status"].AsString());
        Assert.Equal("https://github.com/agentic-tool-labs/wrangl/issues/999", again["url"].AsString());
        var create = Assert.Single(_runner.Calls, argv => argv is ["gh", "issue", "create", ..]);
        Assert.Equal("[feedback] ah: roster dismiss refuses a clean member", create[Array.IndexOf(create, "--title") + 1]);
        Assert.NotNull(_postedBody);
        foreach (var secret in new[] { _sandbox.Home, Email, TeamName, Sha, Token, "secret-proj", "repo_name", "AcmeBilling", "Patreporter", "escape.cs" })
        {
            Assert.DoesNotContain(secret, _postedBody, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("`ah roster dismiss <v> --team <v> --force`", _postedBody, StringComparison.Ordinal);
        Assert.Contains("### Expected", _postedBody, StringComparison.Ordinal);
        Assert.Contains("seen by <user>", _postedBody, StringComparison.Ordinal);
        Assert.Contains("~/.claude/ah2/state/x.json", _postedBody, StringComparison.Ordinal);
        // names match whole tokens only (branch `main` goes, `domain` stays); the user name matches inside a word too
        Assert.Contains("in the domain of <branch>, as <user>146.", _postedBody, StringComparison.Ordinal);
        Assert.Contains("and <path> the", _postedBody, StringComparison.Ordinal);
        Assert.Contains(draft["signature"].AsString(), _postedBody, StringComparison.Ordinal);
        // Amendment 4: neither a mention nor a cross-repo reference reaches GitHub unquoted
        Assert.Contains("asked `@octocat`, see `other-org/tool#12`", _postedBody, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnsetModeAsksOnceAndNeverAskDropsTheDraft()
    {
        var input = JsonText.Stringify(JsonValue.FromObject(new JsonObject { ["component"] = "ah", ["summary"] = "a refusal" }), 0);
        IReadOnlyList<ParkedQuestion> Questions() =>
            ParkedQuestions.Fold(Graph().Io.Files.ReadAskLog(ParkedQuestions.PathIn(Hier)).TryLines(out var lines) ? string.Join('\n', lines) : string.Empty);

        var (_, first) = Feedback(input, "draft", "--json", "-");
        var (_, second) = Feedback(input, "draft", "--json", "-");
        var asked = Assert.Single(Questions());
        ParkedQuestions.Answer(Graph().Hierarchy.StateCalls, Hier, asked.Id, "2026-12-11T08:01:00.000Z", ["Never ask and don't send"], "test", "none");
        var (_, sent) = Feedback(null, "send", first["id"].AsString());

        Assert.Equal("drafted", second["status"].AsString());
        Assert.Contains(asked.Id, second["next"].AsString(), StringComparison.Ordinal);
        Assert.Equal("mode-off", sent["reason"].AsString());
        Assert.Contains("\"off\"", File.ReadAllText(GlobalFile), StringComparison.Ordinal);
        Assert.Contains($"\"applied\": \"{asked.Id}\"", File.ReadAllText(GlobalFile), StringComparison.Ordinal);
        Assert.False(File.Exists(first["path"].AsString()));
        Assert.DoesNotContain(_runner.Calls, argv => argv is ["gh", ..]);
    }

    // b775: a mode question no store holds is explained, and an explicit mode drops the question whose answer came while it was set
    [Fact]
    public void ALostQuestionIsExplainedAndAnExplicitModeOutlivesAnOldAnswer()
    {
        var input = JsonText.Stringify(JsonValue.FromObject(new JsonObject { ["component"] = "ah", ["summary"] = "a refusal" }), 0);
        IReadOnlyList<ParkedQuestion> Questions() =>
            ParkedQuestions.Fold(Graph().Io.Files.ReadAskLog(ParkedQuestions.PathIn(Hier)).TryLines(out var lines) ? string.Join('\n', lines) : string.Empty);
        Directory.CreateDirectory(Path.GetDirectoryName(GlobalFile)!);
        File.WriteAllText(GlobalFile, "{\"feedback\":{\"asked\":\"q999\"}}");
        // an unrelated question with the same id: ids are numbered per store
        ParkAndSend("q999", "fb-00000000");

        var (_, lost) = Feedback(input, "draft", "--json", "-");
        File.WriteAllText(GlobalFile, "{}");
        var (_, asks) = Feedback(input, "draft", "--json", "-");
        var asked = Assert.Single(Questions(), q => q.UnshippedKey is not null);
        // negative: a question this team's store holds gets no such note
        var (_, held) = Feedback(input, "draft", "--json", "-");
        Feedback(null, "mode", "ask");
        ParkedQuestions.Answer(Graph().Hierarchy.StateCalls, Hier, asked.Id, "2026-12-11T08:01:00.000Z", ["Automatically send feedback"], "test", "none");
        // the user clears the mode by hand
        File.WriteAllText(GlobalFile, File.ReadAllText(GlobalFile).Replace("\"mode\": \"ask\"", "\"mode\": null", StringComparison.Ordinal));
        var (_, cleared) = Feedback(null, "mode");

        Assert.Contains("q999 is not among this team's questions", lost["next"].AsString(), StringComparison.Ordinal);
        Assert.Contains("ah feedback mode auto|ask|off", lost["next"].AsString(), StringComparison.Ordinal);
        Assert.DoesNotContain("not among", asks["next"].AsString(), StringComparison.Ordinal);
        Assert.DoesNotContain("not among", held["next"].AsString(), StringComparison.Ordinal);
        Assert.Equal("unset", cleared["mode"].AsString());
    }

    // b775: in an edited draft only the header as it was drafted is left alone; a hand-edited one is scrubbed as caller text
    [Theory]
    [InlineData("**Component:** ah ", "**Component:** " + TeamName + " ", "**Component:** <team> ")]
    [InlineData("", "", "**Harness:** other (")] // negative: the drafted header stays, though a team is named `other`
    public void AnEditedHeaderIsScrubbedAndTheDraftedOneIsNot(string from, string to, string expected)
    {
        foreach (var team in new[] { TeamName, "other" })
        {
            _sandbox.PlantTeam(Path.Combine(Project, ".claude", "ah2", "teams", team + ".json"), "{\"team_id\":\"t-" + team + "\",\"members\":[]}");
        }

        _runner.Output = argv => argv switch
        {
            ["gh", "issue", "list", ..] => "[]",
            ["gh", "issue", "create", ..] => Posted(argv),
            _ => string.Empty,
        };
        Feedback(null, "mode", "auto");
        var (_, draft) = Feedback(JsonText.Stringify(JsonValue.FromObject(new JsonObject { ["component"] = "ah", ["summary"] = "a refusal" }), 0), "draft", "--json", "-");
        var path = draft["path"].AsString();
        var text = File.ReadAllText(path) + "seen by other\n";
        File.WriteAllText(path, from.Length > 0 ? text.Replace(from, to, StringComparison.Ordinal) : text);

        var (_, sent) = Feedback(null, "send", draft["id"].AsString());

        Assert.Equal("sent", sent["status"].AsString());
        Assert.Contains(expected, _postedBody, StringComparison.Ordinal);
        Assert.Contains("seen by <team>", _postedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(TeamName, _postedBody, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownComponentDraftsAsOtherAndIsListedInDropped()
    {
        string Input(string component) => JsonText.Stringify(JsonValue.FromObject(new JsonObject { ["component"] = component, ["summary"] = "a refusal" }), 0);
        Feedback(null, "mode", "ask");

        var (_, unknown) = Feedback(Input($"ah msg {Email}"), "draft", "--json", "-");
        var (_, known) = Feedback(Input("Ahd"), "draft", "--json", "-");

        Assert.StartsWith("[feedback] other: ", unknown["title"].AsString(), StringComparison.Ordinal);
        var entry = Assert.Single(unknown["dropped"].AsArray()).AsObject();
        Assert.Equal("component", entry["field"].AsString());
        Assert.Equal("ah msg <email>", entry["value"].AsString());
        Assert.Equal("unknown component; used other", entry["reason"].AsString());
        // negative: a known component, in any case, adds nothing
        Assert.StartsWith("[feedback] ahd: ", known["title"].AsString(), StringComparison.Ordinal);
        Assert.Empty(known["dropped"].AsArray());
    }

    private string Posted(string[] argv)
    {
        _postedBody = File.ReadAllText(argv[Array.IndexOf(argv, "--body-file") + 1]);
        return "https://github.com/agentic-tool-labs/wrangl/issues/999\n";
    }
}
