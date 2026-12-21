using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.Cli.Verbs.Msg;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Mesh;
using Ah.Platform;
using Ah.StateDb;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary>b195: <c>ah adr ask</c> parks a question for a proposed ADR, and the user's option answer on Needs-you settles it as theirs.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class AdrAskTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly string _hierarchy;
    private readonly string _teamFile;
    private readonly ServiceGraph _graph;
    private readonly FakeEnv _env;
    private readonly string _orchBox;
    private CutoverCallerKind _caller = CutoverCallerKind.TopOrchestrator;

    public AdrAskTests()
    {
        _hierarchy = Path.Combine(_sandbox.Root, "hier");
        _teamFile = Path.Combine(_hierarchy, "teams", "tm.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_teamFile)!);
        File.WriteAllText(
            _teamFile,
            "{\"team_id\":\"t-tm\",\"orchestrator\":{\"pid\":" + System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + ",\"pid_start\":\"" + FakeRunner.SelfStart + "\",\"session_id\":\"o\"},\"members\":[]}\n");
        using (var open = StateDbModule.Open(_sandbox.AhHome, mayCreate: true))
        {
            Assert.Equal(StateDbAvailability.Ready, open.Status.Availability);
        }

        var variables = new Dictionary<string, string?>
        {
            ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home, ["WRANGL_HIERARCHY_DIR"] = _hierarchy,
        };
        _env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        _graph = ServiceGraph.Build(PlatformModule.CreateIo(null), _env, FakeRunner.KnowingSelf(), new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        _orchBox = _graph.Mailbox.BoxDirFor(_teamFile, "orchestrator");
        Assert.True(_graph.Mailbox.WriteRegistration(new RegistrationWrite("o", [new BoxRef("orchestrator@tm", _orchBox)], _teamFile, "stub", System.Environment.ProcessId)));
    }

    public void Dispose() => _sandbox.Dispose();

    private CliContext Context() =>
        new(_env, new RecordingExec(), new FakeRunner(), "ah", _sandbox.Executable("install/ah"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(_graph),
            () => new DecisionCaller(new CutoverCaller(_caller, _caller == CutoverCallerKind.User ? "who" : "orchestrator@tm"), [], "o", System.Environment.ProcessId, "start", "ttys000"));

    private (int Code, string Out, string Err) Adr(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = AdrVerb.Run(Context(), [.. args, "--cwd", _sandbox.Root], stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private (int Exit, string Out, string Err) Msg(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = MsgVerb.Run(Context(), [.. args, "--cwd", _sandbox.Root, "--team", "tm"], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>The body <c>POST /ui/v1/answer</c> takes, through the route's own table (<c>ah msg decision ui-answer</c>).</summary>
    private (int Exit, string Out, string Err) UiAnswer(string answer)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var dirId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_hierarchy)))[..8].ToLowerInvariant();
        var json = $$"""{"dir":"{{dirId}}","team":"tm","id":"q1",{{answer}}}""";
        var exit = MsgVerb.Run(Context() with { UiAnswerCaller = () => true }, ["decision", "ui-answer", "--json", json, "--cwd", _sandbox.Root], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private string Proposed(string title = "Use one table")
    {
        var added = Adr("add", title);
        Assert.True(added.Code == 0, added.Err);
        return added.Out.Trim();
    }

    private JsonValue Shown(string id) => JsonText.Parse(Adr("show", id, "--json").Out);

    private List<ParkedQuestion> Parked() =>
        _graph.Io.Files.ReadAskLog(ParkedQuestions.PathIn(_hierarchy)).TryLines(out var lines) ? [.. ParkedQuestions.Fold(string.Join('\n', lines))] : throw new IOException("store unreadable");

    private string AnsweredText() =>
        _graph.Mailbox.ReadEntries(_orchBox).Entries.Select(static e => e.AsObject()).Single(static e => e["event"].AsString() == "question-answered")["text"].AsString();

    [Fact]
    public void AskParksAQuestionCarryingTheAdrWithAcceptAndReject()
    {
        var id = Proposed();

        var asked = Adr("ask", id);

        Assert.True(asked.Code == 0, asked.Err + asked.Out);
        var q = Assert.Single(Parked());
        Assert.Equal([1], q.Adrs);
        Assert.Equal(ParkedQuestions.AdrAskSource, q.Source);
        Assert.Equal(["Accept", "Reject"], q.Labels);
        Assert.Equal($"Decision to approve ({id})", q.Header);
        Assert.Equal($"The team wants to make this a standing decision for the project: Use one table. Should the team follow it? (Reference: {id})", q.Text);
        Assert.DoesNotContain("hint", asked.Err, StringComparison.Ordinal);

        // negatives: a second ask while q1 is open, and an ADR that is not proposed
        Assert.Contains("adr_already_asked", Adr("ask", id).Err, StringComparison.Ordinal);
        var accepted = Adr("add", "Already decided", "--status", "accepted").Out.Trim();
        Assert.NotEqual(0, Adr("ask", accepted).Code);
        Assert.Single(Parked());
    }

    /// <summary>plain-questions: --question replaces the built one, and --detail is the whole detail of an ADR with no text; the ADR stamp, and so the settle, stays.</summary>
    [Fact]
    public void AskTakesItsOwnQuestionAndDetail()
    {
        var id = Proposed();

        var asked = Adr("ask", id, "--question", "Should all settings live in one place?", "--detail", "Today they are in three files.");

        Assert.True(asked.Code == 0, asked.Err + asked.Out);
        var q = Assert.Single(Parked());
        Assert.Equal("Should all settings live in one place?", q.Text);
        Assert.Equal("Today they are in three files.", q.Question.Member("detail")!.Value.AsString());
        Assert.Equal(0, UiAnswer("\"choice\":\"a\"").Exit);
        Assert.Equal("accepted", Shown(id).Member("status")!.Value.AsString());
    }

    private string? DetailOf(string id, params string[] more)
    {
        var asked = Adr(["ask", id, .. more]);
        Assert.True(asked.Code == 0, asked.Err + asked.Out);
        return Parked().Single(q => AdrVerb.Id(q.Adrs[0]) == id).Question.Member("detail")?.AsString();
    }

    /// <summary>adr-card-body: the card holds the record's text in order under plain labels, an empty part left out with its label, and --detail before it.</summary>
    [Fact]
    public void TheCardsDetailHoldsTheWholeRecord()
    {
        var all = Adr("add", "Full", "--context", "Three files\ndisagree.", "--decision", "One <b>table</b>.", "--consequences", "Old files go.").Out.Trim();
        Assert.Equal(0, Adr("link", all, "--spec", "docs/one.md").Code);
        Assert.Equal(0, Adr("link", all, "--relates", Proposed("Other")).Code);
        var body = $"Why this came up\nThree files\ndisagree.\n\nWhat is decided\nOne <b>table</b>.\n\nWhat follows from it\nOld files go.\n\nFull write-up\ndocs/one.md\nCommands:\nRead the whole decision: ah adr show {all}";
        Assert.Equal(body, DetailOf(all));

        var some = Adr("add", "Some", "--context", "  ", "--decision", "One table.").Out.Trim();
        Assert.Equal($"Read this first.\n\nWhat is decided\nOne table.\nCommands:\nRead the whole decision: ah adr show {some}", DetailOf(some, "--detail", "Read this first."));

        // an outside document is listed beside the linked specs, and alone when the record has no other text
        var both = Adr("add", "Both", "--external", "https://example.com/b").Out.Trim();
        Assert.Equal(0, Adr("link", both, "--spec", "docs/one.md").Code);
        Assert.Equal($"Full write-up\ndocs/one.md\nhttps://example.com/b\nCommands:\nRead the whole decision: ah adr show {both}", DetailOf(both));
        var outside = Adr("add", "Outside", "--external", "https://example.com/a").Out.Trim();
        Assert.Equal($"Full write-up\nhttps://example.com/a\nCommands:\nRead the whole decision: ah adr show {outside}", DetailOf(outside));

        // negative: only a title, so no labels and no detail at all
        Assert.Null(DetailOf(Proposed("Bare")));
    }

    /// <summary>adr-card-body: a detail at the Inbox's limit is whole; one byte more cuts at a line end and says so, the decision last (b829).</summary>
    [Fact]
    public void ADetailOverTheLimitIsCutAtALineEndAndSaysSo()
    {
        const int Limit = Ah.Watch.WatchModule.QuestionDetailBytes;
        static int Bytes(string text) => System.Text.Encoding.UTF8.GetByteCount(text);
        string Record(string last) => Adr("add", "Long", "--context", "Why é.", "--decision", "First line.\n" + last, "--consequences", "Gone.").Out.Trim();
        var frame = Bytes(DetailOf(Record("x"))!) - 1;

        var fits = DetailOf(Record(new string('x', Limit - frame)))!;
        Assert.Equal(Limit, Bytes(fits));
        Assert.DoesNotContain("Cut here", fits, StringComparison.Ordinal);

        var over = Record(new string('x', Limit - frame + 1));
        var end = $"Cut here; the rest: ah adr show {over}\nCommands:\nRead the whole decision: ah adr show {over}";
        // b829: the text around the decision goes, not the decision
        Assert.Equal("What is decided\nFirst line.\n" + new string('x', Limit - frame + 1) + "\n" + end, DetailOf(over));

        // a part that is one long line is cut at a word end, or between characters when it has no space; as much as fits is kept
        static string End(string id) => $"\nCut here; the rest: ah adr show {id}\nCommands:\nRead the whole decision: ah adr show {id}";
        const string Start = "What is decided\n";
        var words = Adr("add", "Words", "--context", "Why.", "--decision", string.Join(' ', Enumerable.Repeat("word", Limit / 4))).Out.Trim();
        var cut = DetailOf(words)!;
        Assert.StartsWith(Start + "word word", cut, StringComparison.Ordinal);
        Assert.EndsWith(" word" + End(words), cut, StringComparison.Ordinal);
        Assert.InRange(Bytes(cut), Limit - 5, Limit);
        var solid = Adr("add", "Solid", "--context", "Why.", "--decision", string.Concat(Enumerable.Repeat("😀", Limit / 4))).Out.Trim();
        cut = DetailOf(solid)!;
        Assert.Equal(Start + string.Concat(Enumerable.Repeat("😀", (Limit - Bytes(Start + End(solid))) / 4)) + End(solid), cut);

        // b829: background over the limit, from the record or --detail, is cut at a line end and the decision after it is whole
        var background = string.Join('\n', Enumerable.Repeat("Some background.", Limit / 8));
        var late = Adr("add", "Late", "--context", background, "--decision", "One table.", "--consequences", "Gone.").Out.Trim();
        cut = DetailOf(late)!;
        Assert.StartsWith("Why this came up\nSome background.\n", cut, StringComparison.Ordinal);
        Assert.EndsWith("\nSome background.\n\nWhat is decided\nOne table." + End(late), cut, StringComparison.Ordinal);
        Assert.InRange(Bytes(cut), Limit - "Some background.\n".Length, Limit);
        // b840: --detail is not in the record, so the notice does not point there for it, and the asker is told
        var told = Record("y");
        var asked = Adr("ask", told, "--detail", background);
        Assert.Contains("--detail was cut to fit the card", asked.Err, StringComparison.Ordinal);
        cut = Parked()[^1].Question.Member("detail")!.Value.AsString();
        Assert.EndsWith($"\nSome background.\n\nWhat is decided\nFirst line.\ny\nCut here; the rest: ah adr show {told}, except the team's added text, which is not in there\nCommands:\nRead the whole decision: ah adr show {told}", cut, StringComparison.Ordinal);
        Assert.InRange(Bytes(cut), Limit - "Some background.\n".Length, Limit);

        // negative: --detail fits and only the record is cut
        var whole = Adr("add", "Whole", "--context", background, "--decision", "One table.").Out.Trim();
        asked = Adr("ask", whole, "--detail", "Read this first.");
        Assert.DoesNotContain("--detail was cut", asked.Err, StringComparison.Ordinal);
        cut = Parked()[^1].Question.Member("detail")!.Value.AsString();
        Assert.StartsWith("Read this first.\n\nWhy this came up\n", cut, StringComparison.Ordinal);
        Assert.EndsWith(End(whole), cut, StringComparison.Ordinal);

        // negative: a record with no decision has none to keep, so a --detail over the limit is kept whole
        var given = new string('g', Limit);
        var none = Adr("add", "None", "--context", "Why.").Out.Trim();
        Assert.Equal($"{given}\n{End(none)}", DetailOf(none, "--detail", given));
    }

    /// <summary>adr-58: the deputy on duty asks as the chief does; off duty it is classified a member and refused (the nearest non-match).</summary>
    [Fact]
    public void ADeputyOnDutyAsksAndAMemberIsRefused()
    {
        var id = Proposed();

        _caller = CutoverCallerKind.Member;
        Assert.Contains("park_not_orchestrator", Adr("ask", id).Err, StringComparison.Ordinal);
        Assert.Empty(Parked());

        _caller = CutoverCallerKind.DeputyChief;
        var asked = Adr("ask", id);
        Assert.True(asked.Code == 0, asked.Err + asked.Out);
        Assert.Equal([1], Assert.Single(Parked()).Adrs);
    }

    [Fact]
    public void AcceptByOptionThroughTheUiRouteSettlesAcceptedAsTheUser()
    {
        var id = Proposed();
        Assert.Equal(0, Adr("ask", id).Code);

        var (exit, stdout, stderr) = UiAnswer("\"choice\":\"a\"");

        Assert.True(exit == 0, stderr + stdout);
        var shown = Shown(id);
        Assert.Equal("accepted", shown.Member("status")!.Value.AsString());
        Assert.Equal("user", shown.Member("decided_by")!.Value.AsString());
        var history = shown.Member("history")!.Value.AsArray();
        var settled = history[^1];
        Assert.Equal("ui-answer", settled.Member("by")!.Value.AsString());
        Assert.Contains("q1", settled.Member("note")!.Value.AsString(), StringComparison.Ordinal);
    }

    [Fact]
    public void RejectByOptionSettlesRejected()
    {
        var id = Proposed();
        Assert.Equal(0, Adr("ask", id).Code);

        Assert.Equal(0, UiAnswer("\"choice\":\"Reject\"").Exit);

        Assert.Equal("rejected", Shown(id).Member("status")!.Value.AsString());
    }

    [Fact]
    public void TheOrchestratorsTextNamesTheSettle()
    {
        var id = Proposed();
        Assert.Equal(0, Adr("ask", id).Code);

        Assert.Equal(0, UiAnswer("\"choice\":\"a\"").Exit);

        Assert.EndsWith($"; {id} settled accepted", AnsweredText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnOtherAnswerSettlesNothingAndIsStillDelivered()
    {
        var id = Proposed();
        Assert.Equal(0, Adr("ask", id).Code);

        Assert.Equal(0, UiAnswer("\"choices\":[\"other: accept it next week\"]").Exit);

        Assert.Equal("proposed", Shown(id).Member("status")!.Value.AsString());
        Assert.False(Assert.Single(Parked()).Open);
        Assert.Contains($"{id} not settled", AnsweredText(), StringComparison.Ordinal);
    }

    [Fact]
    public void BothOptionsAtOnceSettleNothing()
    {
        var id = Proposed();
        Assert.Equal(0, Adr("ask", id).Code);

        Assert.Equal(0, UiAnswer("\"choices\":[\"a\",\"b\"]").Exit);

        Assert.Equal("proposed", Shown(id).Member("status")!.Value.AsString());
    }

    [Fact]
    public void ParkWithTheAdrIdInItsTextSettlesNothing()
    {
        var id = Proposed();
        Assert.Equal(0, Msg("decision", "park", "--header", id, "--question", $"Settle {id}?", "--option", "Accept", "--option", "Reject", "--default", "d").Exit);
        Assert.Empty(Assert.Single(Parked()).Adrs);

        Assert.Equal(0, UiAnswer("\"choice\":\"a\"").Exit);

        Assert.Equal("proposed", Shown(id).Member("status")!.Value.AsString());
    }

    /// <summary>deputy-parity §4.4: the CLI answer path settles the ADR as the daemon's does; the history note names the question and the proof.</summary>
    [Fact]
    public void AnOrchestratorRelayedAnswerSettlesTheAdrAsTheUsersAndNamesItsProof()
    {
        var id = Proposed();
        Assert.Equal(0, Adr("ask", id).Code);
        _graph.Hierarchy.Peers.AppendUserPromptRecord("o", "p1");

        var (exit, stdout, stderr) = Msg("decision", "answer", "q1", "Accept");

        Assert.True(exit == 0, stderr + stdout);
        Assert.Equal("p1", JsonText.Parse(stdout).Member("relayed_prompt")!.Value.AsString());
        var shown = Shown(id);
        Assert.Equal(("accepted", "user"), (shown.Member("status")!.Value.AsString(), shown.Member("decided_by")!.Value.AsString()));
        Assert.Equal("the user's answer to q1, relayed from a typed prompt (p1)", shown.Member("history")!.Value.AsArray()[^1].Member("note")!.Value.AsString());
    }

    /// <summary>Negative: a relayed answer that is neither option settles nothing.</summary>
    [Fact]
    public void NegativeARelayedOtherAnswerSettlesNothing()
    {
        var id = Proposed();
        Assert.Equal(0, Adr("ask", id).Code);
        _graph.Hierarchy.Peers.AppendUserPromptRecord("o", "p1");

        Assert.Equal(0, Msg("decision", "answer", "q1", "--choice", "other: next week").Exit);

        Assert.Equal("proposed", Shown(id).Member("status")!.Value.AsString());
    }

    [Fact]
    public void AnAdrFieldOnALineFromAnotherSourceIsIgnored()
    {
        var id = Proposed();
        var options = new JsonArray { new JsonObject { ["label"] = "Accept" }, new JsonObject { ["label"] = "Reject" } };
        var question = new JsonObject { ["question"] = $"Settle {id}?", ["header"] = id, ["multiSelect"] = false, ["options"] = options };
        var line = ParkedQuestions.ParkedLine("q1", "2026-11-22T00:00:00.000Z", "tm", "o", null, 0, question, "ah:other", "d");
        line["adr"] = 1.0;
        line["adrs"] = new JsonArray { 1.0, 2.0 };
        _graph.Hierarchy.StateCalls.AppendParkedQuestion(_hierarchy, line);
        Assert.Empty(Assert.Single(Parked()).Adrs);

        Assert.Equal(0, UiAnswer("\"choice\":\"a\"").Exit);

        Assert.Equal("proposed", Shown(id).Member("status")!.Value.AsString());
    }

    private string StatusOf(string id) => Shown(id).Member("status")!.Value.AsString();

    /// <summary>fewer-questions §4: one question for several ADRs, whose first option accepts each as the user's.</summary>
    [Fact]
    public void AskingTwoAdrsParksOneQuestionAndAcceptAllSettlesBoth()
    {
        var one = Proposed("Use one table");
        var two = Adr("add", "Keep the old files", "--context", "Why.", "--decision", "They stay a year.").Out.Trim();

        var asked = Adr("ask", one, two, one, "--detail", "Read this first.");

        Assert.True(asked.Code == 0, asked.Err + asked.Out);
        Assert.DoesNotContain("hint", asked.Err, StringComparison.Ordinal);
        var q = Assert.Single(Parked());
        Assert.Equal([1, 2], q.Adrs);
        Assert.Equal(["Accept all", "Reject all", "Ask me one at a time"], q.Labels);
        Assert.Equal("Decisions to approve (2)", q.Header);
        Assert.Equal($"The team made 2 decisions it wants the project to keep to. They are listed below. Should the team follow them? (References: {one}, {two})", q.Text);
        Assert.Equal(
            $"Read this first.\n\n- Use one table ({one})\n- Keep the old files ({two})\n\nKeep the old files ({two})\nThey stay a year.\n"
            + $"Commands:\nRead the whole decision: ah adr show {one}\nRead the whole decision: ah adr show {two}",
            q.Question.Member("detail")!.Value.AsString());
        Assert.True(_graph.Io.Files.ReadAskLog(ParkedQuestions.PathIn(_hierarchy)).TryLines(out var lines));
        Assert.DoesNotContain("\"adr\":", Assert.Single(lines, static l => l.Contains("\"parked\"", StringComparison.Ordinal)), StringComparison.Ordinal);

        Assert.Equal(0, UiAnswer("\"choice\":\"a\"").Exit);

        Assert.Equal(("accepted", "accepted"), (StatusOf(one), StatusOf(two)));
        Assert.Equal("user", Shown(two).Member("decided_by")!.Value.AsString());
        Assert.EndsWith($"; {one} settled accepted; {two} settled accepted", AnsweredText(), StringComparison.Ordinal);
    }

    /// <summary>One settled before the answer stays as it is and does not stop the other; until both are, the question stays open.</summary>
    [Fact]
    public void AnAdrSettledBeforeTheAnswerStaysAndTheOtherStillSettles()
    {
        var one = Proposed("One");
        var two = Proposed("Two");
        Assert.Equal(0, Adr("ask", one, two).Code);
        Assert.Equal(0, Adr("settle", one, "rejected").Code);
        Assert.True(Assert.Single(Parked()).Open);

        Assert.Equal(0, UiAnswer("\"choice\":\"a\"").Exit);

        Assert.Equal(("rejected", "accepted"), (StatusOf(one), StatusOf(two)));
        Assert.Contains($"; {one} not settled: ", AnsweredText(), StringComparison.Ordinal);
        Assert.EndsWith($"; {two} settled accepted", AnsweredText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheQuestionClosesByItselfOnceEveryListedAdrIsSettled()
    {
        var one = Proposed("One");
        var two = Proposed("Two");
        Assert.Equal(0, Adr("ask", one, two).Code);

        Assert.Equal(0, Adr("settle", one, "accepted").Code);
        Assert.True(Assert.Single(Parked()).Open);
        Assert.Equal(0, Adr("settle", two, "rejected").Code);

        var closed = Assert.Single(Parked());
        Assert.True(closed.IsClosed);
        Assert.Contains($"{one} was accepted", closed.ClosedReason, StringComparison.Ordinal);
        Assert.Contains($"{two} was rejected", closed.ClosedReason, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectAllRejectsEachListedAdr()
    {
        var one = Proposed("One");
        var two = Proposed("Two");
        Assert.Equal(0, Adr("ask", one, two).Code);

        Assert.Equal(0, UiAnswer("\"choice\":\"b\"").Exit);

        Assert.Equal(("rejected", "rejected"), (StatusOf(one), StatusOf(two)));
    }

    /// <summary>Negative: any other answer settles none, and each ADR can be asked again.</summary>
    [Theory]
    [InlineData("\"choice\":\"c\"", "on its own: ah adr ask adr-1, ah adr ask adr-2")]
    [InlineData("\"choices\":[\"other: yes to the first\"]", "not the Accept all or Reject all option")]
    [InlineData("\"choices\":[\"a\",\"b\"]", "not the Accept all or Reject all option")]
    public void NegativeAnyOtherAnswerToSeveralAdrsSettlesNone(string answer, string told)
    {
        var one = Proposed("One");
        var two = Proposed("Two");
        Assert.Equal(0, Adr("ask", one, two).Code);

        Assert.Equal(0, UiAnswer(answer).Exit);

        Assert.Equal(("proposed", "proposed"), (StatusOf(one), StatusOf(two)));
        Assert.Contains($"; {one}, {two} not settled: ", AnsweredText(), StringComparison.Ordinal);
        Assert.Contains(told, AnsweredText(), StringComparison.Ordinal);
        Assert.Equal(0, Adr("ask", one).Code);
    }

    /// <summary>Negatives of what a question for several takes: settled or already asked ones are left out, a lone rest is a single, none or too many is refused.</summary>
    [Fact]
    public void NegativeSettledAndAskedAdrsAreLeftOutAndALoneRestIsASingle()
    {
        var settled = Adr("add", "Decided", "--status", "accepted").Out.Trim();
        var one = Proposed("One");
        var two = Proposed("Two");

        var first = Adr("ask", one, settled);
        Assert.True(first.Code == 0, first.Err);
        Assert.Contains($"{settled} is left out: it is accepted", first.Err, StringComparison.Ordinal);
        Assert.Equal(["Accept", "Reject"], Assert.Single(Parked()).Labels);

        var second = Adr("ask", one, two);
        Assert.True(second.Code == 0, second.Err);
        Assert.Contains($"{one} is left out: q1 already asks", second.Err, StringComparison.Ordinal);
        Assert.Equal($"Decision to approve ({two})", Parked()[1].Header);

        Assert.Contains("adr_already_asked", Adr("ask", one, two).Err, StringComparison.Ordinal);
        Assert.Contains("only a proposed ADR is asked", Adr("ask", settled, settled).Err, StringComparison.Ordinal);
        Assert.Contains("no such ADR adr-99", Adr("ask", Proposed("Three"), "adr-99").Err, StringComparison.Ordinal);
        Assert.Equal(2, Adr(["ask", .. Enumerable.Range(1, 9).Select(static n => $"adr-{n}")]).Code);
        Assert.Equal(2, Parked().Count);
    }

    /// <summary>Titles are never cut: over the limit only the decisions' own text goes.</summary>
    [Fact]
    public void ALongDetailOfSeveralAdrsKeepsEveryTitleAndCommand()
    {
        var ids = Enumerable.Range(1, 3).Select(n => Adr("add", $"Title {n}", "--decision", new string('x', 1500)).Out.Trim()).ToList();

        var detail = DetailOf(ids[0], ids[1], ids[2])!;

        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(detail), 1, Ah.Watch.WatchModule.QuestionDetailBytes);
        Assert.StartsWith(string.Join('\n', ids.Select(static (id, i) => $"- Title {i + 1} ({id})")) + "\n\n", detail, StringComparison.Ordinal);
        Assert.EndsWith("\nCut here; the rest: the commands below\nCommands:\n" + string.Join('\n', ids.Select(static id => $"Read the whole decision: ah adr show {id}")), detail, StringComparison.Ordinal);
    }
}
