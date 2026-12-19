using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs.Msg;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary><c>ah msg decision answer q&lt;k&gt;</c>: the user's answer to a question parked while work was in flight, recorded as a harness answer would be.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class MsgQuestionAnswerTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly string _hierarchy;
    private readonly ServiceGraph _graph;
    private readonly FakeEnv _env;
    private readonly string _teamFile;

    public MsgQuestionAnswerTests()
    {
        _hierarchy = Path.Combine(_sandbox.Root, "hier");
        _teamFile = Path.Combine(_hierarchy, "teams", "tm.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_teamFile)!);
        File.WriteAllText(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"members\":[]}\n");
        var variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1",
            ["AH_HOME"] = _sandbox.AhHome,
            ["HOME"] = _sandbox.Home,
            ["WRANGL_HIERARCHY_DIR"] = _hierarchy,
        };
        _env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), _env, FakeRunner.KnowingSelf(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
    }

    public void Dispose() => _sandbox.Dispose();

    private CutoverCallerKind _caller = CutoverCallerKind.User;

    private string _detail = "who";

    private CliContext Context(ServiceGraph graph) =>
        new(_env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(graph),
            () => new DecisionCaller(new CutoverCaller(_caller, _detail), [], "o", System.Environment.ProcessId, "start", "ttys000"));

    private void AsOrchestrator(string team = "tm")
    {
        _caller = CutoverCallerKind.TopOrchestrator;
        _detail = "orchestrator@" + team;
    }

    private (int Exit, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = MsgVerb.Run(Context(_graph), [.. args, "--cwd", _sandbox.Root, "--team", "tm"], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private string StorePath => ParkedQuestions.PathIn(_hierarchy);

    private string AsksPath => Path.Combine(_hierarchy, "asks.jsonl");

    private static JsonObject Question(string text, string header, params string[] labels)
    {
        var options = new JsonArray();
        foreach (var label in labels)
        {
            options.Add(new JsonObject { ["label"] = label, ["description"] = "d" });
        }

        return new JsonObject { ["question"] = text, ["header"] = header, ["multiSelect"] = false, ["options"] = options };
    }

    private void Park(string id, string source = "ah:bootstrap:autonomous-pipeline:authority", string session = "o", string at = "2026-10-26T01:09:00.000Z", string header = "Authority")
    {
        var line = ParkedQuestions.ParkedLine(id, at, "tm", session, "toolu_1", 0, Question("Who decides?", header, "Orchestrator acts for me (this run)", "Members ask me"), source, "authority");
        _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, line);
    }

    /// <summary>An asks log's text as the graph reads it (per-dir-files-to-db S10: the asks table once a database exists), a line each.</summary>
    private string Log(string path) =>
        _graph.Io.Files.ReadAskLog(path).TryLines(out var lines) ? string.Concat(lines.Select(static l => l + "\n")) : throw new IOException($"{path} could not be read");

    private bool Logged(string path) => Log(path).Length > 0;

    private List<JsonValue> Asks() => [.. Log(AsksPath).Split('\n').Where(l => l.Length > 0).Select(l => JsonText.Parse(l))];

    /// <summary>deputy-briefs D: the deputy on duty parks as the chief does; off duty it is classified a member and refused (the nearest non-match).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeputyOnDutyParksAQuestionAndOffDutyIsRefused(bool onDuty)
    {
        (_caller, _detail) = onDuty ? (CutoverCallerKind.DeputyChief, "orchestrator@tm") : (CutoverCallerKind.Member, "the record of tm does not name this process as its Orchestrator");

        var (exit, stdout, _) = Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d", "--class", "soon");

        Assert.Equal(onDuty, exit == 0);
        Assert.Equal(!onDuty, stdout.Contains("park_not_orchestrator", StringComparison.Ordinal));
    }

    [Fact]
    public void AParkedQuestionTellsTheOrchestratorToCarryOnAndTheUsersAnswerClosesIt()
    {
        AsOrchestrator();

        var (exit, stdout, stderr) = Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "it waits on the branch");

        Assert.True(exit == 0, stderr);
        Assert.Equal("q1", JsonText.Parse(stdout).Member("id")!.Value.AsString());
        Assert.Contains("Until it is answered: it waits on the branch", JsonText.Parse(stdout).Member("next")!.Value.AsString(), StringComparison.Ordinal);
        _caller = CutoverCallerKind.User;
        Assert.Equal(0, Run("decision", "answer", "q1", "Yes").Exit);
        Assert.False(Assert.Single(ParkedQuestions.Fold(Log(StorePath))).Open);
    }

    /// <summary>fewer-questions §3: each park's `next` gives one push for everything pending; after a recent push only a blocker asks for another.</summary>
    [Fact]
    public void ParkGivesOnePushForEverythingPendingAndNoneWithinTheHourUnlessABlocker()
    {
        AsOrchestrator();
        string Next(string header, string cls)
        {
            var (exit, stdout, stderr) = Run("decision", "park", "--header", header, "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d", "--class", cls);
            Assert.True(exit == 0, stderr);
            return JsonText.Parse(stdout).Member("next")!.Value.AsString();
        }

        const string Send = "send ONE PushNotification, with the text the last park gave: ";
        Assert.Contains(Send + "\"One: Ship it? Options: Yes | No. Answer in a terminal: ah msg decision answer q1 ", Next("One", "soon"), StringComparison.Ordinal);
        foreach (var header in new[] { "Two", "Three", "Four" })
        {
            _ = Next(header, "soon");
        }

        Assert.Contains(Send + "\"5 questions wait for you: One, Two, Three, Four, +1 more. ", Next("Five", "soon"), StringComparison.Ordinal);

        foreach (var q in ParkedQuestions.Fold(Log(StorePath)))
        {
            _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, ParkedQuestions.PushedLine(q.Id, Ah.Core.Time.Timestamps.ToIsoString(DateTimeOffset.UtcNow.AddMinutes(-10))));
        }

        var held = Next("Six", "soon");
        Assert.Contains("No push is needed now", held, StringComparison.Ordinal);
        Assert.DoesNotContain("PushNotification", held, StringComparison.Ordinal);
        Assert.Contains(Send + "\"2 questions wait for you: Six, Seven. ", Next("Seven", "blocker"), StringComparison.Ordinal);
    }

    /// <summary>Negative: a question with no session id takes no other question into its push, and no push holds it back.</summary>
    [Fact]
    public void NegativeWithNoSessionNothingIsPendingAndAPushIsDue()
    {
        Park("q1");

        var (pending, due) = ParkedQuestions.PushDue(ParkedQuestions.Fold(Log(StorePath)), null, DateTimeOffset.UtcNow);

        Assert.Empty(pending);
        Assert.True(due);
    }

    [Fact]
    public void ParkStoresItsDetail()
    {
        AsOrchestrator();

        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d", "--detail", "It has been tested.").Exit);

        Assert.Equal("It has been tested.", Assert.Single(ParkedQuestions.Fold(Log(StorePath))).Question.Member("detail")!.Value.AsString());
    }

    /// <summary>plain-questions: an internal id in the question's prose prints one hint line; the same id in parentheses prints none. Both park as written, exit 0.</summary>
    [Theory]
    [InlineData("Should we follow adr-12 now?", true)]
    [InlineData("Should we keep one settings file (see adr-12)?", false)]
    public void AnIdInTheQuestionsProseHintsAndOneInParenthesesDoesNot(string question, bool hints)
    {
        AsOrchestrator();

        var (exit, stdout, stderr) = Run("decision", "park", "--header", "Scope", "--question", question, "--option", "Yes", "--option", "No", "--default", "d");

        Assert.Equal(0, exit);
        Assert.Equal("q1", JsonText.Parse(stdout).Member("id")!.Value.AsString());
        Assert.Equal(question, Assert.Single(ParkedQuestions.Fold(Log(StorePath))).Text);
        Assert.Equal(hints, stderr.Contains("ah: hint — the question names adr-12 outside parentheses.", StringComparison.Ordinal));
    }

    /// <summary>The ids the hint knows, and the nearest texts that are none of them.</summary>
    [Theory]
    [InlineData("Merge ah2-12 today?", "ah2-12")]
    [InlineData("Is q7 settled (ask b3)?", "q7")]
    [InlineData("Drop b3?", "b3")]
    [InlineData("Take d4?", "d4")]
    [InlineData("Follow ADR-12?", "ADR-12")]
    [InlineData("Ready for Q4 and AH2-12?", null)]
    [InlineData("Merge (the fix (ah2-12) and more) today?", null)]
    [InlineData("Use other-12, sub2, b3x or web3?", null)]
    public void TheHintKnowsTheProjectsIds(string question, string? id)
    {
        var hint = HierarchyModule.PlainQuestionHint(question, "ah2");

        Assert.Equal(id is null, hint is null);
        Assert.Contains(id ?? string.Empty, hint ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary><c>ah msg decision ui-answer</c>, the request table <c>POST /ui/v1/answer</c> shares, with a body of <paramref name="json"/>.</summary>
    private (int Exit, string Out, string Err) UiAnswer(string json)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = MsgVerb.Run(Context(_graph), ["decision", "ui-answer", "--json", json, "--cwd", _sandbox.Root], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private string HierId() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_hierarchy)))[..8].ToLowerInvariant();

    [Fact]
    public void ANoRunUiBodyForAnOpenParkedQuestionIsAcceptedAndTheQuestionReadsAsAnswered()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);

        var (exit, stdout, stderr) = UiAnswer($$"""{"dir":"{{HierId()}}","team":"tm","id":"q1","choice":"b"}""");

        Assert.True(exit == 0, stderr + stdout);
        var reply = JsonText.Parse(stdout).AsObject();
        Assert.True(reply["ok"].AsBool());
        Assert.Equal("q1", reply["id"].AsString());
        Assert.Equal(["No"], reply["answers"].AsArray().Select(static a => a.AsString()));
        var q1 = Assert.Single(ParkedQuestions.Fold(Log(StorePath)));
        Assert.False(q1.Open);
        Assert.Equal(["No"], q1.AnsweredLabels);

        // the negative: the same body again is the core's already_answered, a 409, and writes nothing more
        var again = UiAnswer($$"""{"dir":"{{HierId()}}","team":"tm","id":"q1","choice":"a"}""");
        Assert.Equal(2, again.Exit);
        Assert.Equal("already_answered", JsonText.Parse(again.Out).Member("reason")!.Value.AsString());
        Assert.Equal(["No"], Assert.Single(ParkedQuestions.Fold(Log(StorePath))).AnsweredLabels);
    }

    [Fact]
    public void AUiPickPastTheOptionsBesideOtherIsRefusedUnmatchedAndTheQuestionStaysOpen()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);

        var bad = UiAnswer($$"""{"dir":"{{HierId()}}","team":"tm","id":"q1","choices":["c","other: stale"]}""");

        Assert.Equal(2, bad.Exit);
        Assert.Equal("unmatched_label", JsonText.Parse(bad.Out).Member("reason")!.Value.AsString());
        Assert.True(Assert.Single(ParkedQuestions.Fold(Log(StorePath))).Open);

        // the negative: a pick that is an option beside other: is stored as before
        var good = UiAnswer($$"""{"dir":"{{HierId()}}","team":"tm","id":"q1","choices":["b","other: stale"]}""");
        Assert.True(good.Exit == 0, good.Err + good.Out);
        Assert.Equal(["No", "stale"], Assert.Single(ParkedQuestions.Fold(Log(StorePath))).AnsweredLabels);
    }

    [Fact]
    public void ANoRunUiBodyForATerminalOnlyQuestionIsRefusedAndTheQuestionStaysOpen()
    {
        Park("q1");
        Assert.True(ParkedQuestions.IsTerminalOnly(Assert.Single(ParkedQuestions.Fold(Log(StorePath)))));

        var answer = UiAnswer($$"""{"dir":"{{HierId()}}","team":"tm","id":"q1","choice":"a"}""");
        var dismiss = UiAnswer($$"""{"dir":"{{HierId()}}","team":"tm","id":"q1","dismiss":"Already done"}""");

        Assert.Equal((2, 2), (answer.Exit, dismiss.Exit));
        Assert.Equal("answer_relay_reserved", JsonText.Parse(answer.Out).Member("reason")!.Value.AsString());
        Assert.Equal("answer_relay_reserved", JsonText.Parse(dismiss.Out).Member("reason")!.Value.AsString());
        Assert.True(Assert.Single(ParkedQuestions.Fold(Log(StorePath))).Open);
        Assert.Empty(Asks());
    }

    [Fact]
    public void NegativeANoRunUiBodyForADecisionIdIsStillABadRequest()
    {
        var (exit, stdout, _) = UiAnswer($$"""{"dir":"{{HierId()}}","team":"tm","id":"d1","choice":"a"}""");

        Assert.Equal(2, exit);
        Assert.Equal("run must be a non-empty string", JsonText.Parse(stdout).Member("detail")!.Value.AsString());
    }

    [Fact]
    public void AChoiceAnswersAParkedQuestionAsTheWaitingListPrintsIt()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        Assert.Equal(0, Run("decision", "park", "--header", "Name", "--question", "Rename it?", "--option", "A", "--option", "B", "--default", "d").Exit);
        _caller = CutoverCallerKind.User;

        // the negative: a letter past the options is no option, and answers nothing
        Assert.Contains("unmatched_label", Run("decision", "answer", "q1", "--choice", "c").Out, StringComparison.Ordinal);

        Assert.Equal(0, Run("decision", "answer", "q1", "--choice", "other:closed as stale").Exit);
        Assert.Equal(0, Run("decision", "answer", "q2", "--choice", "b").Exit);
        var folded = ParkedQuestions.Fold(Log(StorePath)).ToDictionary(q => q.Id);
        Assert.Equal(["closed as stale"], folded["q1"].AnsweredLabels);
        Assert.Equal(["B"], folded["q2"].AnsweredLabels);
    }

    [Fact]
    public void TeamScopesTheQuestionAndWithoutItTheResultNamesTheTeam()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        _caller = CutoverCallerKind.User;
        (int Exit, string Out, string Err) Bare(params string[] args)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exit = MsgVerb.Run(Context(_graph), [.. args, "--cwd", _sandbox.Root], stdout, stderr);
            return (exit, stdout.ToString(), stderr.ToString());
        }

        // the negative: another team's q1 is not found under --team
        Assert.Contains("unknown_question", Bare("decision", "answer", "q1", "--choice", "A", "--team", "zz").Out, StringComparison.Ordinal);

        var (exit, stdout, stderr) = Bare("decision", "answer", "q1", "--choice", "A");
        Assert.True(exit == 0, stderr);
        Assert.Equal("tm", JsonText.Parse(stdout).Member("team")!.Value.AsString());
        Assert.Contains("of team tm", stderr, StringComparison.Ordinal);
        Assert.Equal(["Yes"], Assert.Single(ParkedQuestions.Fold(Log(StorePath))).AnsweredLabels);
    }

    [Fact]
    public void ADialogAnswerRecordedButNeverMatchedIsMatchedByTheNextQuestionVerb()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        Assert.Equal(0, Run("decision", "park", "--header", "Name", "--question", "Rename it?", "--option", "A", "--option", "B", "--default", "d").Exit);

        // the hook recorded these answers while the store could not be read, so it matched neither to its question
        JsonValue Dialog(string question, string label, string option, TimeSpan offset) => HookRow(question, label, option, DateTimeOffset.UtcNow + offset);
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, Dialog("Ship it?", "No", "Yes", TimeSpan.FromMinutes(1)));
        // the negative: an answer given before the question was parked is no answer to it
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, Dialog("Rename it?", "A", "B", TimeSpan.FromHours(-1)));

        _caller = CutoverCallerKind.User;
        var again = Run("decision", "answer", "q1", "Yes");

        Assert.Contains("already_answered", again.Out + again.Err, StringComparison.Ordinal);
        var folded = ParkedQuestions.Fold(Log(StorePath)).ToDictionary(q => q.Id);
        Assert.Equal(["No"], folded["q1"].AnsweredLabels);
        Assert.True(folded["q2"].Open);
    }

    [Fact]
    public void OneRecordedAnswerMarksOnlyOneOfTwoSameTextQuestions()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, HookRow("Ship it?", "No", "Yes", DateTimeOffset.UtcNow.AddMinutes(1)));

        // two sweeps: the second must not spend the same answer on the other question
        Assert.Equal(0, Run("decision", "list", "--waiting", "--json").Exit);
        Assert.Equal(0, Run("decision", "list", "--waiting", "--json").Exit);

        Assert.Single(ParkedQuestions.Fold(Log(StorePath)), static q => !q.Open);
    }

    [Fact]
    public void AnAnswerRecordedBeforeTheFirstSweepIsNeverReplayed()
    {
        // a question and its unmatched answer, both written before any sweep ran (an upgrade from before the sweep existed)
        var now = DateTimeOffset.UtcNow;
        _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, ParkedQuestions.ParkedLine(
            "q1", Ah.Core.Time.Timestamps.ToIsoString(now.AddMinutes(-5)), "tm", "s", null, 0, Question("Ship it?", "Scope", "Yes", "No"), null, "d"));
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, HookRow("Ship it?", "No", "Yes", now.AddMinutes(-1)));

        // the next park is the first sweep that may record the watermark; it and every sweep after it leave that answer alone
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Name", "--question", "Rename it?", "--option", "A", "--option", "B", "--default", "d").Exit);
        Assert.Equal(0, Run("decision", "list", "--waiting", "--json").Exit);

        Assert.True(ParkedQuestions.Fold(Log(StorePath)).Single(q => q.Id == "q1").Open);
    }

    /// <summary>A dialog answer row as the ask-record hook writes it; <paramref name="sweep"/> false is an older build's row.</summary>
    private static JsonValue HookRow(string question, string label, string other, DateTimeOffset at, bool sweep = true)
    {
        var row = AskRecord.Row(
            Ah.Core.Time.Timestamps.ToIsoString(at), Ah.Config.ConfigModule.AskRecordWriter, "s",
            JsonText.Parse("[" + JsonText.Stringify(Question(question, "H", label, other), 0) + "]"),
            JsonValue.FromObject(new JsonObject { ["answers"] = new JsonObject { [question] = label } }), null);
        if (sweep)
        {
            row[ParkedQuestions.SweepField] = 1.0;
        }

        return row;
    }

    [Fact]
    public void AnOlderBuildsRowAfterTheMarkIsNeverMatched()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, HookRow("Ship it?", "No", "Yes", DateTimeOffset.UtcNow.AddMinutes(1), sweep: false));

        Assert.Equal(0, Run("decision", "list", "--waiting", "--json").Exit);

        // the negative is ADialogAnswerRecordedButNeverMatchedIsMatchedByTheNextQuestionVerb: the same row with the field is matched
        Assert.True(Assert.Single(ParkedQuestions.Fold(Log(StorePath))).Open);
    }

    [Fact]
    public void ASweepOnAWritePathAdvancesTheMarkToTheNewestRowItConsidered()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        var at = DateTimeOffset.UtcNow.AddMinutes(1);
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, HookRow("Unrelated?", "A", "B", at));
        string LastMark() => Log(StorePath).Split('\n').Last(static l => l.Contains("\"swept\"", StringComparison.Ordinal));

        // the negative: a listing verb does not move it
        var before = LastMark();
        Assert.Equal(0, Run("decision", "list", "--waiting", "--json").Exit);
        Assert.Equal(before, LastMark());

        Assert.Equal(0, Run("decision", "park", "--header", "Name", "--question", "Rename it?", "--option", "A", "--option", "B", "--default", "d").Exit);
        Assert.Contains(Ah.Core.Time.Timestamps.ToIsoString(at), LastMark(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAnswerAppendedAfterTheMarkWithAnOlderTimeIsStillMatched()
    {
        AsOrchestrator();
        Assert.Equal(0, Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d").Exit);
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, HookRow("Unrelated?", "A", "B", DateTimeOffset.UtcNow.AddMinutes(5)));
        // this park sweeps the unrelated row, so the mark is past it
        Assert.Equal(0, Run("decision", "park", "--header", "Name", "--question", "Rename it?", "--option", "A", "--option", "B", "--default", "d").Exit);
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, HookRow("Ship it?", "No", "Yes", DateTimeOffset.UtcNow.AddMinutes(1)));

        Assert.Equal(0, Run("decision", "list", "--waiting", "--json").Exit);

        var folded = ParkedQuestions.Fold(Log(StorePath)).ToDictionary(q => q.Id);
        Assert.Equal(["No"], folded["q1"].AnsweredLabels);
        Assert.True(folded["q2"].Open);
    }

    [Fact]
    public void NegativeAMemberOrAParkWithOneOptionParksNothing()
    {
        _caller = CutoverCallerKind.Member;
        var member = Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d");
        AsOrchestrator();
        var oneOption = Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--default", "d");

        Assert.NotEqual(0, member.Exit);
        Assert.NotEqual(0, oneOption.Exit);
        Assert.False(Logged(StorePath));
    }

    [Fact]
    public void NegativeAParkForAnotherTeamsMemberParksNothing()
    {
        AsOrchestrator();

        var (exit, stdout, stderr) = Run("decision", "park", "--header", "Scope", "--question", "Ship it?", "--option", "Yes", "--option", "No", "--default", "d", "--for", "alice@otherteam");

        Assert.NotEqual(0, exit);
        Assert.Contains("not a member of team tm", stdout + stderr, StringComparison.Ordinal);
        Assert.False(Logged(StorePath));
    }

    [Fact]
    public void TheUsersAnswerWritesTheHarnessShapedAsksRowMarksTheQuestionAnsweredAndMailsTheOrchestrator()
    {
        Park("q1");

        var (exit, stdout, stderr) = Run("decision", "answer", "q1", "Orchestrator acts for me (this run)");

        Assert.True(exit == 0, stderr);
        Assert.True(JsonText.Parse(stdout).Member("answered")!.Value.AsBool());
        var row = Assert.Single(Asks());
        Assert.Equal(["at", "writer", "session_id", "questions", "response", "metadata"], row.AsObject().Keys.Take(6));
        Assert.Equal("ans:q1", row.Member("op_id")!.Value.AsString());
        Assert.Equal("decision-answer", row.Member("writer")!.Value.AsString());
        Assert.Equal("o", row.Member("session_id")!.Value.AsString());
        Assert.Equal("Who decides?", row.Member("questions")!.Value.AsArray()[0].Member("question")!.Value.AsString());
        Assert.Equal("Orchestrator acts for me (this run)", row.Member("response")!.Value.Member("answers")!.Value.Member("Who decides?")!.Value.AsString());
        Assert.Equal("ah:bootstrap:autonomous-pipeline:authority;ref=q1", row.Member("metadata")!.Value.Member("source")!.Value.AsString());
        var folded = Assert.Single(ParkedQuestions.Fold(Log(StorePath)));
        Assert.False(folded.Open);
        Assert.Equal(["Orchestrator acts for me (this run)"], folded.AnsweredLabels);
    }

    /// <summary>
    /// lane-run4-frictions B: an unshipped question's answer mails the command that applies it. Negative: no <c>unshipped_key</c>, a typed answer
    /// that only resembles a label, or a command too long for the event mails the plain text.
    /// </summary>
    [Fact]
    public void AnUnshippedAnswersEventCarriesItsCommandAndNegativeAnyOtherAnswerMailsThePlainText()
    {
        const string Abandon = "Abandon it (archive)";
        string Mailed(string id, string choice, bool keyed = true, string note = "<text>", params string[] branches)
        {
            var question = Question("Merge it?", "Work", "Merge it", "Keep it for later", Abandon);
            question["detail"] = "Commands:\nAbandon it: from the item's text\nCommands:\nKeep it for later: ah work hold w-1 --branch b\n"
                + $"Abandon it: ah work drop w-1 --note \"{note}\" --answer <this question's id>";
            var line = ParkedQuestions.ParkedLine(id, "2026-10-26T01:09:00.000Z", "tm", "o", null, 0, question, HierarchyModule.UnshippedSource, "none");
            if (keyed)
            {
                line["unshipped_key"] = "unshipped:/r/.git:b:abc1234";
            }

            var listed = new JsonArray();
            listed.AddRange(branches.Select(static b => (JsonValue)b));
            line["unshipped_branches"] = listed;
            _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, line);
            var (exit, stdout, stderr) = Run("decision", "answer", id, "--choice", choice);
            Assert.True(exit == 0, stdout + stderr);
            return _graph.Mailbox.ReadEntries(_graph.Mailbox.BoxDirFor(_teamFile, "orchestrator")).Entries
                .Select(static e => e.Member("text")!.Value.AsString()).Single(t => t.StartsWith(id + " answered: ", StringComparison.Ordinal));
        }

        const string Plain = " answered: Work = " + Abandon;
        const string Command = "\nTo apply it: ah work drop w-1 --note \"<text>\" --answer ";
        Assert.Equal($"q1{Plain}{Command}q1", Mailed("q1", Abandon));
        Assert.Equal($"q2{Plain}{Command}q2\nThe command names the first branch only; run it for each branch.", Mailed("q2", Abandon, branches: ["b", "c"]));

        Assert.Equal("q3" + Plain, Mailed("q3", Abandon, keyed: false));
        Assert.Equal("q4 answered: Work = Merge it", Mailed("q4", "Merge it"));
        Assert.Equal("q5 answered: Work = Abandon it", Mailed("q5", "other:Abandon it"));
        Assert.Equal("q6" + Plain, Mailed("q6", Abandon, note: new string('x', 1000)));
    }

    [Fact]
    public void AnAuthorityAnswerGivenAfterTheRunStartedIsReadAsSurrogateByTheAnchorCheck()
    {
        Park("q1");
        _ = Run("decision", "answer", "q1", "Orchestrator acts for me (this run)");
        var recorded = string.Join('\n', Log(AsksPath), Log(StorePath));

        Assert.Equal("surrogate", HierarchyModule.RecordedAuthority(recorded, "o", null, "2026-10-26T01:10:00.000Z"));
    }

    [Fact]
    public void AnUnansweredAuthorityQuestionLeavesTheAnchorCheckWithNothingRecorded()
    {
        Park("q1");

        Assert.Null(HierarchyModule.RecordedAuthority(Log(StorePath), "o", null, "2026-10-26T01:10:00.000Z"));
    }

    [Fact]
    public void ALabelThatDiffersOnlyInCaseOrSurroundingSpaceIsAccepted()
    {
        Park("q1");

        var (exit, _, stderr) = Run("decision", "answer", "q1", "  MEMBERS ASK ME ");

        Assert.True(exit == 0, stderr);
        Assert.Equal("Members ask me", Asks().Single().Member("response")!.Value.Member("answers")!.Value.Member("Who decides?")!.Value.AsString());
    }

    [Fact]
    public void ASecondAnswerIsRefusedWithTheEarlierOneShownAndNothingIsWritten()
    {
        Park("q1");
        _ = Run("decision", "answer", "q1", "Members ask me");

        var again = Run("decision", "answer", "q1", "Orchestrator acts for me (this run)");

        Assert.Equal(2, again.Exit);
        Assert.Contains("q1 was already answered \"Members ask me\" at ", again.Err, StringComparison.Ordinal);
        Assert.Single(Asks());
    }

    [Fact]
    public void AnUnmatchedLabelIsRefusedWithTheOptionsListedAndNothingIsWritten()
    {
        Park("q1");

        var refused = Run("decision", "answer", "q1", "Maybe");

        Assert.Equal(2, refused.Exit);
        Assert.Contains("\"Maybe\" is not an option for q1. Options: Orchestrator acts for me (this run) | Members ask me.", refused.Err, StringComparison.Ordinal);
        Assert.Empty(Asks());
        Assert.True(ParkedQuestions.Fold(Log(StorePath)).Single().Open);
    }

    [Fact]
    public void AnUnknownQuestionIsRefused()
    {
        Park("q1");

        var refused = Run("decision", "answer", "q9", "Members ask me");

        Assert.Equal(2, refused.Exit);
        Assert.Contains("No parked question q9 for this team.", refused.Err, StringComparison.Ordinal);
        Assert.Empty(Asks());
    }

    [Fact]
    public void ACallerThatIsAnAgentSessionIsRefusedAndNothingIsWritten()
    {
        Park("q1");
        _caller = CutoverCallerKind.TopOrchestrator;

        var refused = Run("decision", "answer", "q1", "Members ask me");

        Assert.Equal(2, refused.Exit);
        Assert.Contains("Only the user can answer q1. Run this in a terminal: ah msg decision answer q1 \"<label>\"", refused.Err, StringComparison.Ordinal);
        Assert.Empty(Asks());
        Assert.True(ParkedQuestions.Fold(Log(StorePath)).Single().Open);
    }

    private const string Label = "Members ask me";

    private void UserTyped(string session = "o", string id = "p1") => _graph.Hierarchy.Peers.AppendUserPromptRecord(session, id);

    private void AssertRelayRefused(int exit, string err, string code)
    {
        Assert.Equal(2, exit);
        Assert.Contains(code, err, StringComparison.Ordinal);
        Assert.Empty(Asks());
        Assert.True(ParkedQuestions.Fold(Log(StorePath)).Single().Open);
    }

    [Fact]
    public void TheOrchestratorRelaysTheUsersAnswerWhenATypedPromptArrivedSinceThePark()
    {
        Park("q1", header: "Plan");
        UserTyped();
        AsOrchestrator();

        var (exit, stdout, stderr) = Run("decision", "answer", "q1", "members ask me");

        Assert.True(exit == 0, stderr);
        Assert.Equal("p1", JsonText.Parse(stdout).Member("relayed_prompt")!.Value.AsString());
        var row = Assert.Single(Asks());
        Assert.Equal("decision-answer-relayed", row.Member("writer")!.Value.AsString());
        Assert.Contains(";relayed-prompt=p1", row.Member("metadata")!.Value.Member("source")!.Value.AsString(), StringComparison.Ordinal);
        var folded = Assert.Single(ParkedQuestions.Fold(Log(StorePath)));
        Assert.False(folded.Open);
        Assert.Equal([Label], folded.AnsweredLabels);
        Assert.Contains("\"writer\":\"decision-answer-relayed\"", Log(StorePath), StringComparison.Ordinal);
    }

    /// <summary>A row as the ask-record hook writes it for a dialog answer: another question's text, so it resolves no parked question itself.</summary>
    private void DialogAnswered(string session = "o", string at = "2026-10-26T01:10:00.000Z")
    {
        var questions = new JsonArray();
        questions.Add(Question("Which lane first?", "Lane", "A", "B"));
        var response = new JsonObject { ["answers"] = new JsonObject { ["Which lane first?"] = "A" } };
        _graph.Hierarchy.StateCalls.AppendAsk(_hierarchy, AskRecord.Row(at, Ah.Config.ConfigModule.AskRecordWriter, session, questions, response, null));
    }

    private List<JsonValue> RelayRows() => [.. Asks().Where(r => r.Member("writer")!.Value.AsString() == "decision-answer-relayed")];

    /// <summary>ah2-885 S2: the chief (classified TopOrchestrator of tm, S1) relays on a dialog answer in its own session since the park, with no typed prompt.</summary>
    [Fact]
    public void TheOrchestratorRelaysTheUsersAnswerOnADialogAnswerSinceTheParkWithNoTypedPrompt()
    {
        Park("q1", header: "Plan");
        DialogAnswered();
        AsOrchestrator();

        var (exit, stdout, stderr) = Run("decision", "answer", "q1", "members ask me");

        Assert.True(exit == 0, stderr);
        Assert.Equal("2026-10-26T01:10:00.000Z", JsonText.Parse(stdout).Member("relayed_ask")!.Value.AsString());
        Assert.Null(JsonText.Parse(stdout).Member("relayed_prompt"));
        var row = Assert.Single(RelayRows());
        Assert.Contains(";relayed-ask=2026-10-26T01:10:00.000Z", row.Member("metadata")!.Value.Member("source")!.Value.AsString(), StringComparison.Ordinal);
        var folded = Assert.Single(ParkedQuestions.Fold(Log(StorePath)));
        Assert.False(folded.Open);
        Assert.Contains("\"writer\":\"decision-answer-relayed\"", Log(StorePath), StringComparison.Ordinal);
    }

    /// <summary>
    /// ah2-885 S1 item 3, with no stubbed caller: a session holding only chief@tm, named by the record's Orchestrator pid and start while
    /// the record's duty names a deputy row, is resolved to its own session and team directory and its relay is recorded.
    /// </summary>
    [Fact]
    public void AChiefHoldingOnlyTheChiefBoxIsResolvedAsTheTeamsOrchestratorAndRelays()
    {
        // the record is the store's, not the file's: it is changed through the state call and read back
        void Record(string json)
        {
            _graph.Hierarchy.StateCalls.UpdateTeam(_hierarchy, "tm", _ => Ah.Hierarchy.StateCalls.TeamFileOutcome.Write(JsonText.Parse(json).AsObject()));
            Assert.Equal(JsonText.Stringify(JsonText.Parse(json).Member("orchestrator")!.Value, 0), JsonText.Stringify(_graph.Roster.ReadTeamFileAt(_teamFile).Member("orchestrator")!.Value, 0));
        }

        Record(
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"duty\":{\"deputy\":\"tm-dep\",\"since\":\"2026-10-26T00:00:00.000Z\"},"
            + "\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-dep\",\"pid\":999999,\"pid_start\":\"x\"}]}");
        Assert.Equal("tm-dep", _graph.Roster.ReadTeamFileAt(_teamFile).Member("duty")!.Value.Member("deputy")!.Value.AsString());
        // as the CLI registers: the team file keyed by the address held
        Assert.True(_graph.Mailbox.WriteRegistration(new Ah.Mesh.RegistrationWrite(
            "o", [new Ah.Mesh.BoxRef("chief@tm", _graph.Mailbox.BoxDirFor(_teamFile, "chief"))], _teamFile, "claude", System.Environment.ProcessId,
            PidStart: FakeRunner.SelfStart, Bound: true, TeamFiles: new Dictionary<string, string> { ["chief@tm"] = _teamFile })));
        Park("q1", header: "Plan");
        UserTyped();
        var real = new CliContext(_env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));
        (int Exit, string Out, string Err) Answer(CliContext context, string id)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            return (MsgVerb.Run(context, ["decision", "answer", id, Label, "--cwd", _sandbox.Root, "--team", "tm"], stdout, stderr), stdout.ToString(), stderr.ToString());
        }

        var relayed = Answer(real, "q1");

        Assert.True(relayed.Exit == 0, relayed.Out + relayed.Err);
        Assert.Equal("p1", JsonText.Parse(relayed.Out).Member("relayed_prompt")!.Value.AsString());

        // negative: the same registration when the record names another process as its Orchestrator is refused
        Record("{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":999998,\"pid_start\":\"x\",\"session_id\":\"o\"},\"members\":[]}");
        Park("q2", header: "Plan");
        var refused = Answer(real, "q2");
        Assert.Equal(2, refused.Exit);
        Assert.Contains("answer_not_user", refused.Out + refused.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// deputy-parity §4.2: a deputy on duty with no prompt and no dialog answer of its own relays on the chief's message since the park,
    /// recorded as <c>relayed_chief</c>. Negative: a chief message older than the park proves nothing (<c>answer_no_user_prompt</c>).
    /// </summary>
    [Theory]
    [InlineData("2026-10-26T01:10:00.000Z", true)]
    [InlineData("2026-10-26T01:08:00.000Z", false)]
    public void ADeputyOnDutyRelaysOnTheChiefsMessageSinceTheParkAndNotOnAnOlderOne(string created, bool proves)
    {
        var self = System.Environment.ProcessId;
        _graph.Hierarchy.StateCalls.UpdateTeam(_hierarchy, "tm", _ => Ah.Hierarchy.StateCalls.TeamFileOutcome.Write(JsonText.Parse(
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":999998,\"pid_start\":\"x\",\"session_id\":\"o\"},\"duty\":{\"deputy\":\"tm-dep\",\"since\":\"2026-10-26T00:00:00.000Z\"},"
            + "\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-dep\",\"session_id\":\"d\",\"pid\":" + self.ToString(CultureInfo.InvariantCulture) + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\"}]}").AsObject()));
        var box = _graph.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        Assert.True(_graph.Mailbox.WriteRegistration(new Ah.Mesh.RegistrationWrite(
            "d", [new Ah.Mesh.BoxRef("orchestrator@tm", box), new Ah.Mesh.BoxRef("tm-dep@tm", _graph.Mailbox.BoxDirFor(_teamFile, "tm-dep"))], _teamFile, "claude", self,
            PidStart: FakeRunner.SelfStart, Bound: true)));
        Assert.True(_graph.Mailbox.AppendEntry(box, new JsonObject { ["v"] = 1, ["id"] = "c-1", ["kind"] = "note", ["from"] = "chief@tm", ["to"] = "orchestrator@tm", ["created"] = created, ["text"] = "the user says: members ask", ["route"] = "fallback" }).Ok);
        Park("q1", header: "Plan");
        (_caller, _detail) = (CutoverCallerKind.DeputyChief, "orchestrator@tm");

        var (exit, stdout, stderr) = Run("decision", "answer", "q1", Label);

        if (proves)
        {
            Assert.True(exit == 0, stdout + stderr);
            Assert.Equal("c-1", JsonText.Parse(stdout).Member("relayed_chief")!.Value.AsString());
            Assert.Contains("\"writer\":\"decision-answer-relayed\"", Log(StorePath), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(2, exit);
            Assert.Contains("answer_no_user_prompt", stdout + stderr, StringComparison.Ordinal);
            Assert.True(Assert.Single(ParkedQuestions.Fold(Log(StorePath))).Open);
        }
    }

    /// <summary>The team record as the store holds it, naming <paramref name="pid"/> as its Orchestrator, with a deputy on duty.</summary>
    private void RecordWithDeputyOnDuty(string pid, string pidStart) =>
        _graph.Hierarchy.StateCalls.UpdateTeam(_hierarchy, "tm", _ => Ah.Hierarchy.StateCalls.TeamFileOutcome.Write(JsonText.Parse(
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + pid + ",\"pid_start\":\"" + pidStart + "\",\"session_id\":\"o\"},"
            + "\"duty\":{\"deputy\":\"tm-dep\",\"since\":\"2026-10-26T00:00:00.000Z\"},"
            + "\"members\":[{\"role\":\"deputy-chief\",\"name\":\"tm-dep\",\"pid\":999999,\"pid_start\":\"x\"}]}").AsObject()));

    /// <summary>This process registered as session <c>o</c> holding only <c>chief@tm</c>, as the CLI registers a chief beside its deputy.</summary>
    private void RegisterAsChiefOnly() =>
        Assert.True(_graph.Mailbox.WriteRegistration(new Ah.Mesh.RegistrationWrite(
            "o", [new Ah.Mesh.BoxRef("chief@tm", _graph.Mailbox.BoxDirFor(_teamFile, "chief"))], _teamFile, "claude", System.Environment.ProcessId,
            PidStart: FakeRunner.SelfStart, Bound: true, TeamFiles: new Dictionary<string, string> { ["chief@tm"] = _teamFile })));

    /// <summary>
    /// ah2-885 S2a: the ask-record hook's gate (<c>SessionDeciderBoxes</c>) keeps the team for a session holding only chief@tm that the record
    /// names, so the chief's dialog answer has a row; written to the directory that gate returned, it is the proof the relay rests on.
    /// The row is appended with the hook's writer call, not by the hook unit itself, which this project cannot run on the fixture's process table.
    /// </summary>
    [Fact]
    public void TheHooksGateKeepsAChiefBesideADeputySoItsDialogAnswerIsTheRelayProof()
    {
        RecordWithDeputyOnDuty(System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture), FakeRunner.SelfStart);
        RegisterAsChiefOnly();
        Park("q1", header: "Plan");

        var box = Assert.Single(_graph.Callers.SessionDeciderBoxes(_sandbox.Root, "o"));
        Assert.Equal("tm", box.Team);
        var questions = new JsonArray();
        questions.Add(Question("Which lane first?", "Lane", "A", "B"));
        _graph.Hierarchy.StateCalls.AppendAsk(box.Dir!, AskRecord.Row("2026-10-26T01:10:00.000Z", Ah.Config.ConfigModule.AskRecordWriter, "o", questions, new JsonObject { ["answers"] = new JsonObject { ["Which lane first?"] = "A" } }, null));
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var real = new CliContext(_env, new RecordingExec(), new FakeRunner(), "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph));

        var exit = MsgVerb.Run(real, ["decision", "answer", "q1", Label, "--cwd", _sandbox.Root, "--team", "tm"], stdout, stderr);

        Assert.True(exit == 0, stdout.ToString() + stderr);
        Assert.Equal("2026-10-26T01:10:00.000Z", JsonText.Parse(stdout.ToString()).Member("relayed_ask")!.Value.AsString());
    }

    /// <summary>Negative (S2a): a chief@tm holder the record does not name, by pid or by start time, is no decider, so the hook writes no row for it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NegativeAChiefBoxHolderTheRecordDoesNotNameIsNoDecider(bool samePid)
    {
        RecordWithDeputyOnDuty(samePid ? System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture) : "999998", samePid ? "another start" : FakeRunner.SelfStart);
        RegisterAsChiefOnly();

        Assert.Empty(_graph.Callers.SessionDeciderBoxes(_sandbox.Root, "o"));
    }

    [Fact]
    public void ATypedPromptWinsOverADialogAnswerAsTheRelayProof()
    {
        Park("q1", header: "Plan");
        DialogAnswered();
        UserTyped();
        AsOrchestrator();

        var (exit, stdout, stderr) = Run("decision", "answer", "q1", Label);

        Assert.True(exit == 0, stderr);
        Assert.Equal("p1", JsonText.Parse(stdout).Member("relayed_prompt")!.Value.AsString());
        Assert.Null(JsonText.Parse(stdout).Member("relayed_ask"));
    }

    /// <summary>Negative: a dialog answer in another session, or one older than the park, is no proof.</summary>
    [Theory]
    [InlineData("other", "2026-10-26T01:10:00.000Z")]
    [InlineData("o", "2026-10-26T01:08:00.000Z")]
    public void NegativeADialogAnswerOfAnotherSessionOrFromBeforeTheParkRelaysNothing(string session, string at)
    {
        Park("q1", header: "Plan");
        DialogAnswered(session, at);
        AsOrchestrator();

        var r = Run("decision", "answer", "q1", Label);

        Assert.Equal(2, r.Exit);
        Assert.Contains("answer_no_user_prompt", r.Err, StringComparison.Ordinal);
        Assert.Empty(RelayRows());
        Assert.True(ParkedQuestions.Fold(Log(StorePath)).Single().Open);
    }

    /// <summary>Negative: a terminal-only question accepts no dialog-answer relay either.</summary>
    [Fact]
    public void NegativeADialogAnswerDoesNotRelayATerminalOnlyQuestion()
    {
        Park("q1");
        DialogAnswered();
        AsOrchestrator();

        var r = Run("decision", "answer", "q1", "Orchestrator acts for me (this run)");

        Assert.Equal(2, r.Exit);
        Assert.Contains("answer_relay_reserved", r.Err, StringComparison.Ordinal);
        Assert.Empty(RelayRows());
    }

    [Theory]
    [InlineData("Authority", "ah:bootstrap:autonomous-pipeline:authority")]
    [InlineData("Member rules", "ah:R7;consent=member-launch-rules;cv=1")]
    public void ARelayToAQuestionOnlyTheUsersTerminalAnswerGrantsIsRefusedAndTheUserCanStillAnswerIt(string header, string source)
    {
        Park("q1", source: source, header: header);
        UserTyped();
        AsOrchestrator();
        var parked = Log(StorePath);

        var r = Run("decision", "answer", "q1", "Orchestrator acts for me (this run)");

        AssertRelayRefused(r.Exit, r.Err, "answer_relay_reserved");
        Assert.Contains("can only be answered by the user", r.Err, StringComparison.Ordinal);
        Assert.Equal(parked, Log(StorePath));

        _caller = CutoverCallerKind.User;
        var byUser = Run("decision", "answer", "q1", "Orchestrator acts for me (this run)");

        Assert.True(byUser.Exit == 0, byUser.Err);
        Assert.DoesNotContain("relayed_prompt", byUser.Out, StringComparison.Ordinal);
        Assert.Equal("decision-answer", Assert.Single(Asks()).Member("writer")!.Value.AsString());
    }

    [Fact]
    public void TheAwayParkTextInvitesAChatAnswerOnlyForQuestionsARelayCanAnswer()
    {
        Park("q1", header: "Plan");
        Park("q2", header: "Authority");
        var folded = ParkedQuestions.Fold(Log(StorePath));

        var ordinary = ParkedQuestions.ParkedReason([folded[0]], 30);
        var reserved = ParkedQuestions.ParkedReason([folded[1]], 30);

        Assert.Contains("relay: ah msg decision answer q1", ordinary, StringComparison.Ordinal);
        Assert.DoesNotContain("relay:", reserved, StringComparison.Ordinal);
        Assert.Contains("Only the user can answer it, from a terminal", reserved, StringComparison.Ordinal);
    }

    [Fact]
    public void ARelayToAQuestionAlreadyAnsweredIsReportedAsAnsweredBeforeTheReservedCheck()
    {
        Park("q1");
        _ = Run("decision", "answer", "q1", "Members ask me");
        UserTyped();
        AsOrchestrator();

        var r = Run("decision", "answer", "q1", "Members ask me");

        Assert.Contains("already_answered", r.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void OneTypedPromptRelaysTwoQuestionsAndEachSuccessNamesThePrompt()
    {
        Park("q1", header: "Plan");
        Park("q2", header: "Plan");
        UserTyped();
        AsOrchestrator();

        const string OtherLabel = "Orchestrator acts for me (this run)";
        var first = Run("decision", "answer", "q1", Label);
        var second = Run("decision", "answer", "q2", OtherLabel);

        Assert.True(first.Exit == 0 && second.Exit == 0, first.Err + second.Err);
        Assert.Equal("p1", JsonText.Parse(first.Out).Member("relayed_prompt")!.Value.AsString());
        Assert.Equal("p1", JsonText.Parse(second.Out).Member("relayed_prompt")!.Value.AsString());
        var folded = ParkedQuestions.Fold(Log(StorePath)).ToDictionary(q => q.Id);
        Assert.All(folded.Values, q => Assert.False(q.Open));
        Assert.Equal([Label], folded["q1"].AnsweredLabels);
        Assert.Equal([OtherLabel], folded["q2"].AnsweredLabels);
        var answers = Asks().ToDictionary(
            r => r.Member("metadata")!.Value.Member("source")!.Value.AsString().Split(';').Single(p => p.StartsWith("ref=", StringComparison.Ordinal)),
            r => r.Member("response")!.Value.Member("answers")!.Value.Member("Who decides?")!.Value.AsString());
        Assert.Equal(2, answers.Count);
        Assert.Equal(Label, answers["ref=q1"]);
        Assert.Equal(OtherLabel, answers["ref=q2"]);
    }

    [Fact]
    public void TheOrchestratorWithNoTypedPromptIsRefused()
    {
        Park("q1", header: "Plan");
        AsOrchestrator();

        var r = Run("decision", "answer", "q1", Label);

        AssertRelayRefused(r.Exit, r.Err, "No prompt typed by the user");
    }

    [Fact]
    public void ATypedPromptOlderThanTheParkDoesNotCount()
    {
        Park("q1", at: "2099-01-01T00:00:00.000Z", header: "Plan");
        UserTyped();
        AsOrchestrator();

        var r = Run("decision", "answer", "q1", Label);

        AssertRelayRefused(r.Exit, r.Err, "No prompt typed by the user");
    }

    [Fact]
    public void ATypedPromptInAnotherSessionDoesNotCount()
    {
        Park("q1", header: "Plan");
        UserTyped(session: "someone-else");
        AsOrchestrator();

        var r = Run("decision", "answer", "q1", Label);

        AssertRelayRefused(r.Exit, r.Err, "No prompt typed by the user");
    }

    [Fact]
    public void ALabelNotAmongTheOptionsIsRefusedEvenWithATypedPrompt()
    {
        Park("q1", header: "Plan");
        UserTyped();
        AsOrchestrator();

        var r = Run("decision", "answer", "q1", "Maybe");

        AssertRelayRefused(r.Exit, r.Err, "is not an option for q1");
    }

    [Theory]
    [InlineData("Member")]
    [InlineData("SubOrchestrator")]
    [InlineData("Unknown")]
    public void AMemberASubOrchestratorOrAnUnknownCallerIsRefusedEvenWithATypedPrompt(string kind)
    {
        Park("q1");
        UserTyped();
        _caller = Enum.Parse<CutoverCallerKind>(kind);
        _detail = "orchestrator@tm";

        var r = Run("decision", "answer", "q1", Label);

        AssertRelayRefused(r.Exit, r.Err, "Only the user can answer q1");
    }

    [Fact]
    public void AnOrchestratorOfAnotherTeamIsRefusedEvenWithATypedPrompt()
    {
        Park("q1");
        UserTyped();
        AsOrchestrator("other");

        var r = Run("decision", "answer", "q1", Label);

        AssertRelayRefused(r.Exit, r.Err, "Only the user can answer q1");
    }

    [Fact]
    public void TheSuggestedAnswerLabelIsTheDefaultOptionElseTheRecommendedOneElseAPlaceholder()
    {
        static string Label(string defaultKey, params string[] labels) =>
            ParkedQuestions.AnswerLabel(new ParkedQuestion("q1", "2026-10-26T01:09:00.000Z", "tm", null, null, 0, Question("Go?", "Scope", labels), null, defaultKey));

        string[] unshipped = ["Merge it", "Keep it held (say why)", "Abandon it (archive)", "Attach to item <id>"];
        Assert.Equal("Keep it held (say why)", Label("Keep it held (say why)", unshipped));
        Assert.Equal("Keep it held (say why)", Label(" keep it HELD (say why) ", unshipped));
        Assert.Equal("B (Recommended)", Label("none", "A", "B (Recommended)"));
        Assert.Equal("A", Label("a", "A", "B (Recommended)"));
        Assert.Equal("<label>", Label("none", "A", "B"));
        // nearest non-matches: a default that is only a prefix of an option, and "(Recommended)" not at the end
        Assert.Equal("<label>", Label("Keep it held", "Merge it", "Keep it held (say why)"));
        Assert.Equal("<label>", Label("auto-merge", "A (Recommended) later", "B [Recommended]"));
    }

    [Fact]
    public void TheSummaryListsOpenQuestionsWithNoRunAnchorAndDropsThemOnceAnswered()
    {
        Park("q1");

        var open = JsonText.Parse(Run("decision", "list", "--summary").Out).Member("questions_waiting")!.Value.AsArray();

        var item = Assert.Single(open);
        Assert.Equal("q1", item.Member("id")!.Value.AsString());
        Assert.Equal("Authority", item.Member("header")!.Value.AsString());
        Assert.Equal("members ask you through the orchestrator (authority: user).", item.Member("default")!.Value.AsString());
        // the default key "authority" names no option and none is "(Recommended)": the line names no option
        Assert.Equal("ah msg decision answer q1 \"<label>\"", item.Member("answer")!.Value.AsString());
        _ = Run("decision", "answer", "q1", "Members ask me");
        Assert.Empty(JsonText.Parse(Run("decision", "list", "--summary").Out).Member("questions_waiting")!.Value.AsArray());
    }

    [Fact]
    public void TheDecisionLineCountsAnOpenQuestionAsWaiting()
    {
        Park("q1");

        Assert.Contains("1 waiting", Run("decision", "list", "--line", "--since", "2026-01-01T00:00:00Z").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void ADecisionIdStillGoesToTheRunDecisionAnswer()
    {
        Park("q1");

        var routed = Run("decision", "answer", "d1", "--choice", "a");

        Assert.DoesNotContain("parked question", routed.Err, StringComparison.Ordinal);
        Assert.Empty(Asks());
    }

    /// <summary>
    /// needs-you-cards §3.1–3.4, §3.7: a settled card closes once with its reason, an unsettled or uncovered one never does, a dry sweep writes
    /// nothing, and the user's answer to a closed card is taken and wins, with no "not a member" note for <c>orchestrator@tm</c>.
    /// </summary>
    [Fact]
    public void ASettledCardClosesOnceAndTheUsersAnswerStillWins()
    {
        void Card(string id, long adr)
        {
            var line = ParkedQuestions.ParkedLine(id, "2026-10-26T01:09:00.000Z", "tm", "o", null, 0, Question($"Settle adr-{adr}?", $"adr-{adr}", "Accept", "Reject"), ParkedQuestions.AdrAskSource, "none");
            line["adr"] = (double)adr;
            line["asked_for"] = "orchestrator@tm";
            _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, line);
        }

        Card("q1", 7);
        Card("q2", 8);
        // negative: a plain park no rule covers, and a closed line for an unknown id or with no reason
        Park("q3", source: "ah:other", header: "Scope");
        _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, ParkedQuestions.ClosedLine("q9", "2026-10-27T00:00:00.000Z", "x", "r"));
        _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, new JsonObject { ["kind"] = "closed", ["id"] = "q3", ["at"] = "2026-10-27T00:00:00.000Z", ["by"] = "x", ["reason"] = "" });
        var facts = new CardFacts(null, null, null, static _ => null, static n => n == 7 ? new CardAdr("superseded", null, 0, 9) : n == 8 ? new CardAdr("proposed", null, 0, null) : null, static _ => null);
        int Lines() => Log(StorePath).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        var before = Lines();

        var dry = HierarchyModule.CardSweep(_graph.Io.Files, _graph.Hierarchy, _hierarchy, facts, null, "2026-10-28T00:00:00.000Z");
        Assert.Equal(before, Lines());
        Assert.Equal(["q1 True", "q2 False"], dry.Select(static r => $"{r.Question.Id} {r.Outcome.Settled}"));

        var swept = HierarchyModule.CardSweep(_graph.Io.Files, _graph.Hierarchy, _hierarchy, facts, "ah:sweep", "2026-10-28T00:00:00.000Z");
        Assert.Equal(["q1"], swept.Where(static r => r.Closed).Select(static r => r.Question.Id));
        Assert.Equal(before + 1, Lines());
        Assert.DoesNotContain(HierarchyModule.CardSweep(_graph.Io.Files, _graph.Hierarchy, _hierarchy, facts, "ah:sweep", "2026-10-28T00:00:00.000Z"), static r => r.Closed);
        Assert.Equal(before + 1, Lines());
        var folded = ParkedQuestions.Fold(Log(StorePath)).ToDictionary(static q => q.Id);
        Assert.Equal((false, true, null, "adr-7 was superseded by adr-9 on 1970-01-01"), (folded["q1"].Open, folded["q1"].IsClosed, folded["q1"].AnsweredAt, folded["q1"].ClosedReason));
        Assert.True(folded["q2"].Open);
        Assert.True(folded["q3"].Open);

        // the answer to a closed card is taken and wins; the close API then writes nothing
        var answered = Run("decision", "answer", "q1", "Reject");
        Assert.True(answered.Exit == 0, answered.Out + answered.Err);
        Assert.DoesNotContain("not a member", answered.Out + answered.Err, StringComparison.Ordinal);
        var after = ParkedQuestions.Fold(Log(StorePath)).Single(static q => q.Id == "q1");
        Assert.Equal((true, false, (string?)null), (after.Answered, after.IsClosed, after.ClosedReason));
        Assert.False(ParkedQuestions.Close(_graph.Io.Files, _graph.Hierarchy, _hierarchy, "q1", "2026-10-29T00:00:00.000Z", "ah:sweep", "again"));

        // Amendments 1–2: a waiting-user item under a done parent is dropped; one under an open parent is not
        var progress = _graph.Hierarchy.Progress;
        Assert.Null(progress.RecordChecklist(_hierarchy, "tm", "_run", "o@tm", [new PlanInput("w1", "add", "W1"), new PlanInput("w1", "parent") { Parent = "b1" }, new PlanInput("w1", "wait-user", Note: "which way?")]).Refused);
        Assert.Null(progress.RecordChecklist(_hierarchy, "tm", "_run", "o@tm", [new PlanInput("w2", "add", "W2"), new PlanInput("w2", "parent") { Parent = "b2" }, new PlanInput("w2", "wait-user", Note: "which way?")]).Refused);
        Func<string, string?> parents = static p => p == "b1" ? "done" : "next";
        Assert.DoesNotContain(HierarchyModule.ChecklistCloseUnderFinished(progress, _hierarchy, ["tm"], parents, null, DateTimeOffset.UnixEpoch), static e => e.Closed);
        var dropped = Assert.Single(HierarchyModule.ChecklistCloseUnderFinished(progress, _hierarchy, ["tm"], parents, "ah:sweep", DateTimeOffset.UnixEpoch));
        Assert.Equal(("w1", "parent b1 done", true), (dropped.Item, dropped.Reason, dropped.Closed));
        var states = HierarchyModule.ChecklistEntries(progress, _hierarchy, "tm").ToDictionary(static e => e.Item.Item, static e => e.Item.State);
        Assert.Equal(("dropped", "waiting_user"), (states["w1"], states["w2"]));

        // the close-time text, new and legacy, still names its branches
        Assert.Equal(["a", "b"], HierarchyModule.CloseBranchesInText("tm closed with 2 branch(es) whose work is not on main: a (1 commits), b (not classified). Keep them, merge them, or abandon them?"));
        Assert.Equal(["a"], HierarchyModule.CloseBranchesInText("tm is closing with 1 branch(es) not on main: a (1 commits). Keep, merge, or abandon?"));
    }

    private static string Line(JsonObject o) => JsonText.Stringify(o, 0);

    /// <summary>needs-you-cards Amendment 3 (F2): an answer wins over a close in either order; two closers race and the first wins.</summary>
    [Fact]
    public void AnAnswerWinsOverACloseInEitherOrder()
    {
        var parked = Line(ParkedQuestions.ParkedLine("q1", "t", "tm", null, null, 0, Question("x", "h", "A", "B"), null, "none"));
        var answered = Line(ParkedQuestions.AnsweredLine("q1", "t1", ["A"], "w", "op"));
        var closed = Line(ParkedQuestions.ClosedLine("q1", "t2", "x", "first"));

        foreach (var order in new[] { new[] { parked, answered, closed }, [parked, closed, answered] })
        {
            var q = ParkedQuestions.Fold(string.Join('\n', order)).Single();
            Assert.Equal((true, false, false, (string?)null, (string?)null, (string?)null), (q.Answered, q.IsClosed, q.Open, q.ClosedReason, q.ClosedAt, q.ClosedBy));
        }

        // negative: with no answer the close holds, and the first of two closers wins
        var raced = ParkedQuestions.Fold(string.Join('\n', parked, closed, Line(ParkedQuestions.ClosedLine("q1", "t3", "y", "second")))).Single();
        Assert.Equal((false, true, "first"), (raced.Open, raced.IsClosed, raced.ClosedReason));
    }

    /// <summary>needs-you-cards Amendment 3 (F1): rule (b) closes a watch card without git or a repository, as <c>ah work done|drop</c> calls it.</summary>
    [Fact]
    public void AWatchCardWhoseItemsAreAllFinishedSettlesWithNoGit()
    {
        var watch = ParkedQuestions.ParkedLine("q1", "t", "tm", null, null, 0, Question("x", "ah2-5", "Merge it"), HierarchyModule.UnshippedSource, "none");
        watch["unshipped_key"] = "unshipped:/r/.git:feat:abc1234";
        watch["unshipped_items"] = new JsonArray { "ah2-5", "ah2-6" };
        var card = ParkedQuestions.Fold(Line(watch)).Single();
        CardFacts Items(string sixth) => new(null, null, null, id => id == "ah2-5" ? "done" : sixth, static _ => null, static _ => null);

        Assert.Equal((true, "ah2-5, ah2-6 done"), HierarchyModule.CardSettled(card, Items("done")) is { } s ? (s.Settled, s.Reason) : default);
        // negative: one item still open leaves it open
        Assert.False(HierarchyModule.CardSettled(card, Items("next"))!.Settled);
    }
}
