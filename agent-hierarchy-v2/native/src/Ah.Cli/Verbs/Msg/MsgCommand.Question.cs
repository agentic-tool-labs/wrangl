using System.Globalization;
using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.Core.Time;
using Ah.Hierarchy;
using Ah.Mesh;

namespace Ah.Cli.Verbs.Msg;

internal sealed partial class MsgCommand
{
    internal const string QuestionAnswerWriter = "decision-answer";

    /// <summary>
    /// The writer of an answer the Orchestrator relayed from a prompt the user typed. It is not <see cref="QuestionAnswerWriter"/>, so
    /// nothing that accepts only the user's own terminal answer (authority grants, member-launch consent) accepts it.
    /// </summary>
    private const string QuestionRelayWriter = "decision-answer-relayed";

    private static bool IsQuestionId(string? id) => ParkedQuestions.IsId(id);

    /// <summary>
    /// <c>decision answer q&lt;k&gt; &lt;option label&gt; [--note &lt;text&gt;] [--pick &lt;n&gt;]...</c>: the user's answer to a question parked while work was in
    /// flight. Only a caller with no Claude harness above it may run it. It writes the row a harness answer would have written to the asks
    /// log, then marks the question answered, then tells the Orchestrator.
    /// </summary>
    /// <summary>The open questions parked for the user, oldest first: id, header, age in minutes, what is assumed meanwhile, and the command that answers it.</summary>
    private JsonArray QuestionsWaiting(string dir)
    {
        _ = ParkedQuestions.MatchRecorded(_graph.Io.Files, Hier.StateCalls, dir);
        var path = ParkedQuestions.PathIn(dir);
        var files = _graph.Io.Files;
        var now = _graph.Io.Clock.UtcNow;
        var waiting = new JsonArray();
        // per-dir-files-to-db §6c G5: one read; a store that cannot be read lists none
        foreach (var q in ParkedQuestions.Fold(files.ReadAskLog(path).TryLines(out var lines) ? string.Join('\n', lines) : string.Empty).Where(q => q.Open))
        {
            var age = DateTimeOffset.TryParse(q.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? Math.Max(0, (now - at).TotalMinutes) : 0;
            waiting.Add(new JsonObject
            {
                ["id"] = q.Id,
                ["header"] = q.Header,
                ["age_minutes"] = Math.Floor(age),
                ["default"] = ParkedQuestions.DefaultText(q.Default),
                ["answer"] = $"ah msg decision answer {q.Id} \"{ParkedQuestions.AnswerLabel(q)}\"",
            });
        }

        return waiting;
    }

    /// <summary>
    /// <c>decision park --header H --question Q --option A --option B --default D</c>: the Orchestrator's question for the user, asked without
    /// holding its turn. The answer paths are those of any parked question; the output says what to do next.
    /// </summary>
    private int QuestionPark(string dir)
    {
        var caller = ResolveDecisionCaller();
        // ah2-32: the user parks too, which is how the admin session (ah admin grant) arrives; deputy-briefs D: so does the deputy on duty
        if (caller.Class.Kind is not (CutoverCallerKind.TopOrchestrator or CutoverCallerKind.User or CutoverCallerKind.DeputyChief))
        {
            return Refuse("park_not_orchestrator", "Only a team's Orchestrator parks a question. A member sends its question to its parent.", "park");
        }

        var header = _opts.Text("header");
        var text = _opts.Text("question");
        var labels = _opts.Texts("option");
        var assumed = _opts.Text("default");
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrWhiteSpace(text) || labels.Count < 2 || string.IsNullOrWhiteSpace(assumed))
        {
            return Refuse("bad_request", "usage: ah msg decision park --header <h> --question <q> --option <label> --option <label>... --default <what you assume until it is answered> [--detail <text>] [--for <name@team>] [--class blocker|soon|eventually]", "park");
        }

        var cls = _opts.Text("class") ?? HierarchyModule.ChecklistClassOf((string?)null);
        if (!HierarchyModule.ChecklistClasses.Contains(cls, StringComparer.Ordinal))
        {
            return Refuse("bad_request", $"--class {cls} is not one of {string.Join(", ", HierarchyModule.ChecklistClasses)}", "park");
        }

        var team = DecisionProof.TeamOf(caller.Class.Detail) ?? string.Empty;
        var askedFor = _opts.Text("for");
        if (askedFor is not null && HierarchyModule.AskerRefusal(askedFor, team, t => _graph.Roster.ReadTeamRecord(dir, t)) is { } notMember)
        {
            return Refuse("not_a_member", notMember, "park");
        }

        var detail = _opts.Text("detail") is { } d && !string.IsNullOrWhiteSpace(d) ? d : null;
        var parked = Park(dir, caller, team, header, text, labels, assumed, askedFor, cls, null, detail);
        if (parked == 0)
        {
            HintPlain(text);
        }

        return parked;
    }

    /// <summary>The wording hint for a question just parked, on stderr.</summary>
    private void HintPlain(string text)
    {
        if (HierarchyModule.PlainQuestionHint(text, WorkRows.Prefix(_graph, _graph.Environment.AhHome, BacklogVerb.DirOf(_graph, _cwd))) is { } hint)
        {
            _stderr.WriteLine(hint);
        }
    }

    /// <summary>
    /// <c>ah adr ask &lt;id&gt;</c> (b195): parks a q&lt;k&gt; asking the user to settle proposed ADR <paramref name="n"/>, options Accept and Reject, stamped
    /// <see cref="ParkedQuestions.AdrAskSource"/> with the ADR number. The caller rule is park's. Refused when an open question already asks it.
    /// <paramref name="question"/> replaces the question built here; <paramref name="detail"/> is shown before <paramref name="record"/>, the ADR's own text by label.
    /// </summary>
    internal static int AdrAsk(CliContext context, ServiceGraph graph, string cwd, long n, string title, IReadOnlyList<(string Label, string? Text)> record, string? question, string? detail, TextWriter stdout, TextWriter stderr)
    {
        var command = new MsgCommand(context, graph, MsgOptions.Parse(["--cwd", cwd]), "adr-ask", new MsgOutput(stdout, stderr), stdout, stderr);
        try
        {
            command._teamArg = command.ResolveTeamArg();
            var caller = command.ResolveDecisionCaller();
            if (caller.Class.Kind is not (CutoverCallerKind.TopOrchestrator or CutoverCallerKind.User or CutoverCallerKind.DeputyChief))
            {
                return command.Refuse("park_not_orchestrator", "Only a team's Orchestrator parks a question. A member sends its question to its parent.", "park");
            }

            var id = AdrVerb.Id(n);
            // needs-you-cards §3.6: a plain question; the ADR's own text and the command go in the detail
            var details = AdrDetail(id, detail, record);
            var text = !string.IsNullOrWhiteSpace(question) ? question : $"The team wants to make this a standing decision for the project: {title}. Should the team follow it? (Reference: {id})";
            var parked = command.Park(
                command.HierarchyDir, caller, DecisionProof.TeamOf(caller.Class.Detail) ?? string.Empty, $"Decision to approve ({id})", text, ["Accept", "Reject"],
                "Nothing is settled until you answer.", null, HierarchyModule.ChecklistClassOf((string?)null), n, details, ["The team follows this from now on.", "The team does not follow this."]);
            if (parked == 0)
            {
                command.HintPlain(text);
                command.TellChief(caller, "adr ask", id, title);
            }

            return parked;
        }
        catch (MsgExit exit)
        {
            return exit.Code;
        }
    }

    /// <summary>
    /// An approval card's detail (adr-card-body): <paramref name="given"/> first, then each part of the record that has text under its label, then the command
    /// that shows the record. Past <see cref="Ah.Watch.WatchModule.QuestionDetailBytes"/> the record's text is cut at a line end (a part's first line at a word end), and says so; <paramref name="given"/>
    /// never is. A record with no text adds nothing; null when there is nothing to show.
    /// </summary>
    private static string? AdrDetail(string id, string? given, IReadOnlyList<(string Label, string? Text)> record)
    {
        var lines = new List<(string Text, bool Label)>();
        foreach (var (label, text) in record)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (lines.Count > 0)
            {
                lines.Add((string.Empty, true));
            }

            lines.Add((label, true));
            lines.AddRange(text.Trim().Split('\n').Select(static l => (l, false)));
        }

        if (string.IsNullOrWhiteSpace(given))
        {
            given = null;
        }

        if (lines.Count == 0)
        {
            return given;
        }

        static int Bytes(string text) => System.Text.Encoding.UTF8.GetByteCount(text);
        static string Joined(IEnumerable<(string Text, bool Label)> some) => string.Concat(some.Select(static l => l.Text + "\n"));
        var head = given is null ? string.Empty : given + "\n\n";
        var end = $"Commands:\nRead the whole decision: ah adr show {id}";
        var whole = head + Joined(lines) + end;
        if (Bytes(whole) <= Ah.Watch.WatchModule.QuestionDetailBytes)
        {
            return whole;
        }

        end = $"Cut here; the rest: ah adr show {id}\n{end}";
        var room = Ah.Watch.WatchModule.QuestionDetailBytes - Bytes(head) - Bytes(end);
        var kept = 0;
        while (kept < lines.Count && Bytes(lines[kept].Text) + 1 <= room)
        {
            room -= Bytes(lines[kept].Text) + 1;
            kept++;
        }

        // a part whose first line does not fit has no line end to cut at
        if (kept > 0 && kept < lines.Count && lines[kept - 1].Label && !lines[kept].Label && Fit(lines[kept].Text, room - 1) is { Length: > 0 } some)
        {
            lines[kept++] = (some, false);
        }

        // a label whose text did not fit goes with it
        while (kept > 0 && lines[kept - 1].Label)
        {
            kept--;
        }

        return head + Joined(lines.Take(kept)) + end;
    }

    /// <summary>The longest start of <paramref name="line"/> within <paramref name="bytes"/> UTF-8 bytes that ends at a word end, or at a whole character when no word does.</summary>
    private static string Fit(string line, int bytes)
    {
        var end = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if ((bytes -= rune.Utf8SequenceLength) < 0)
            {
                break;
            }

            end += rune.Utf16SequenceLength;
        }

        if (end < line.Length && !char.IsWhiteSpace(line[end]) && line[..end].LastIndexOfAny([' ', '\t']) is > 0 and var space)
        {
            end = space;
        }

        return line[..end].TrimEnd();
    }

    /// <summary>
    /// deputy-parity §4.4: whether the caller of <c>ah adr settle … --decided-by user</c> is a deputy on duty and, when it is, the id of the
    /// chief's message since <paramref name="after"/> its settle rests on (null for none). Any other caller, or one that cannot be told: not a deputy.
    /// </summary>
    internal static (bool Deputy, string? Entry) DeputyChiefRelay(CliContext context, ServiceGraph graph, string cwd, string after)
    {
        var command = new MsgCommand(context, graph, MsgOptions.Parse(["--cwd", cwd]), "adr-settle", new MsgOutput(TextWriter.Null, TextWriter.Null), TextWriter.Null, TextWriter.Null);
        try
        {
            command._teamArg = command.ResolveTeamArg();
            var caller = command.ResolveDecisionCaller();
            return caller.Class.Kind == CutoverCallerKind.DeputyChief && DecisionProof.TeamOf(caller.Class.Detail) is { } team
                ? (true, command.ChiefRelayEntry(team, after))
                : (false, null);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            // the settle never fails for this: a caller that cannot be told is no deputy
            return (false, null);
        }
    }

    /// <summary>
    /// deputy-parity §5.2, for a verb outside <c>ah msg</c> (<c>ah adr settle</c>): tells the chief of the act when the caller is its
    /// deputy on duty. Any other caller, or one that cannot be told apart, sends nothing; the act never fails for it.
    /// </summary>
    internal static void TellChiefOfAct(CliContext context, ServiceGraph graph, string cwd, string verb, string target, string what, TextWriter stderr)
    {
        var command = new MsgCommand(context, graph, MsgOptions.Parse(["--cwd", cwd]), "deputy-act", new MsgOutput(TextWriter.Null, stderr), TextWriter.Null, stderr);
        try
        {
            command._teamArg = command.ResolveTeamArg();
            command.TellChief(command.ResolveDecisionCaller(), verb, target, what);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            // a caller that cannot be told apart is no deputy: nothing is owed
        }
    }

    /// <summary>
    /// <c>ah work gate --ask</c> (adr-38 G7): parks a q&lt;k&gt; asking the user to pass gate <paramref name="gate"/> (its id), options Pass and Not yet, class soon. The caller rule is park's.
    /// Returns the exit code, and on success the question id and the team whose store holds it; park's own output is not printed.
    /// </summary>
    internal static (int Code, string? Id, string? Team) GateAsk(CliContext context, ServiceGraph graph, string cwd, string gate, string header, string text, string assumed, TextWriter stderr)
    {
        using var parked = new StringWriter(CultureInfo.InvariantCulture);
        var command = new MsgCommand(context, graph, MsgOptions.Parse(["--cwd", cwd]), "gate-ask", new MsgOutput(parked, stderr), parked, stderr);
        (int Code, string? Id, string? Team) result;
        try
        {
            command._teamArg = command.ResolveTeamArg();
            var caller = command.ResolveDecisionCaller();
            var team = DecisionProof.TeamOf(caller.Class.Detail) ?? string.Empty;
            var code = caller.Class.Kind is CutoverCallerKind.TopOrchestrator or CutoverCallerKind.User or CutoverCallerKind.DeputyChief
                ? command.Park(command.HierarchyDir, caller, team, header, text, ["Pass", "Not yet"], assumed, null, "soon", null,
                    notes: ["The team carries on past this checkpoint.", "The checkpoint is not passed. The team keeps working on what comes before it."])
                : command.Refuse("park_not_orchestrator", "Only a team's Orchestrator parks a question. A member sends its question to its parent.", "park");
            if (code == 0)
            {
                command.TellChief(caller, "work gate --ask", gate, text);
            }

            result = (code, code == 0 && JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(parked.ToString()), out var json) && json.Member("id") is { IsText: true } q ? q.AsString() : null, team);
        }
        catch (MsgExit exit)
        {
            result = (exit.Code, null, null);
        }

        // a refusal is said on stdout as park says it; the work verb shows it on stderr
        if (result.Id is null)
        {
            stderr.Write(parked.ToString());
        }

        return result;
    }

    private int Park(string dir, DecisionCaller caller, string team, string header, string text, IReadOnlyList<string> labels, string assumed, string? askedFor, string cls, long? adr, string? detail = null, IReadOnlyList<string>? notes = null)
    {
        var home = Hier.Messages.TeamHome(dir, null, team) is { Length: > 0 } teamHome ? teamHome : dir;
        var path = ParkedQuestions.PathIn(home);
        var files = _graph.Io.Files;
        _ = ParkedQuestions.MatchRecorded(files, Hier.StateCalls, home, mayMark: true);

        // per-dir-files-to-db §6c G5: one read; an id taken from a store that cannot be read could restart at q1 and collide
        if (!files.ReadAskLog(path).TryLines(out var stored))
        {
            return Refuse("store_unreadable", "the asks store could not be read; no question was parked", "park");
        }

        var folded = ParkedQuestions.Fold(string.Join('\n', stored));
        if (adr is not null && folded.FirstOrDefault(q => q.Open && q.Adr == adr) is { } open)
        {
            return Refuse("adr_already_asked", $"{open.Id} already asks the user to settle {AdrVerb.Id(adr.Value)}", "park");
        }

        var id = ParkedQuestions.NextId(folded);
        var options = new JsonArray();
        for (var i = 0; i < labels.Count; i++)
        {
            var option = new JsonObject { ["label"] = labels[i] };
            if (notes is not null && i < notes.Count)
            {
                option["description"] = notes[i];
            }

            options.Add(option);
        }

        var question = new JsonObject { ["question"] = text, ["header"] = header, ["multiSelect"] = false, ["options"] = options };
        if (detail is not null)
        {
            question["detail"] = detail;
        }

        var at = Timestamps.ToIsoString(_graph.Io.Clock.UtcNow);
        var source = adr is null ? null : ParkedQuestions.AdrAskSource;
        var line = ParkedQuestions.ParkedLine(id, at, team, caller.SessionId, null, 0, question, source, assumed);
        if (askedFor is not null)
        {
            line["asked_for"] = askedFor;
        }

        line["class"] = cls;
        if (adr is not null)
        {
            line["adr"] = (double)adr.Value;
        }

        Hier.StateCalls.AppendParkedQuestion(home, line, new StateCallOptions(OperationId: $"park:{id}"));
        // b517: the append is not a write the daemon serves; the refresh is, and the watch model re-reads the home's parked questions on it
        Hier.Status.RefreshStatus(home);
        var parked = new ParkedQuestion(id, at, team, caller.SessionId, null, 0, question, source, assumed);
        _out.Json(new JsonObject { ["id"] = id, ["parked"] = true, ["next"] = ParkedQuestions.ParkedReason([parked]) });
        return 0;
    }

    private int QuestionAnswer(string dir)
    {
        var id = _opts.Positional[1];
        var caller = ResolveDecisionCaller();
        var byUser = caller.Class.Kind == CutoverCallerKind.User;
        // adr-58: the deputy on duty relays as the chief does, and may also rest on the chief's own message (deputy-parity §4.2)
        var deputy = caller.Class.Kind == CutoverCallerKind.DeputyChief;
        if (caller.Class.Kind is not (CutoverCallerKind.TopOrchestrator or CutoverCallerKind.User or CutoverCallerKind.DeputyChief))
        {
            return Refuse("answer_not_user", $"Only the user can answer {id}. Run this in a terminal: ah msg decision answer {id} \"<label>\"", "answer");
        }

        // b433: --team reads that team's store (where park wrote it) and only that team's questions
        if (_teamArg is not null && Hier.Messages.TeamHome(dir, null, _teamArg) is { Length: > 0 } teamHome)
        {
            dir = teamHome;
        }

        // ah2-377 P5: the one answer core; who may answer and how the answer was typed stay the verb's
        var refusedExit = 0;
        var writer = QuestionAnswerWriter;
        string? proof = null;
        JsonObject? Prove(ParkedQuestion question)
        {
            var stamp = new JsonObject { ["writer"] = QuestionAnswerWriter, ["by_user"] = byUser };
            if (byUser)
            {
                return stamp;
            }

            // The Orchestrator relays the user's answer only when a typed prompt has reached its own session since the question was parked.
            if (DecisionProof.TeamOf(caller.Class.Detail) != question.Team || caller.SessionId is not { Length: > 0 } callerSession)
            {
                refusedExit = Refuse("answer_not_user", $"Only the user can answer {id}. Run this in a terminal: ah msg decision answer {id} \"<label>\"", "answer");
                return null;
            }

            if (ParkedQuestions.IsTerminalOnly(question))
            {
                refusedExit = Refuse("answer_relay_reserved", $"{id} ({question.Header}) can only be answered by the user. Ask them to run in a terminal: ah msg decision answer {id} \"{ParkedQuestions.AnswerLabel(question)}\"", "answer");
                return null;
            }

            // ah2-885: a typed prompt wins; with none, a dialog answer the ask-record hook wrote for this session since the park is the proof
            var promptId = HierarchyModule.RelayPromptId(Hier.Peers.LatestUserPrompt(callerSession), question.At);
            var askAt = promptId is null && _graph.Io.Files.ReadAskLog(dir.TrimEnd('/') + "/asks.jsonl").TryLines(out var asks)
                ? HierarchyModule.RelayAskAt(asks, callerSession, question.At)
                : null;
            // deputy-parity §4.2: the deputy's third proof, tried last, is the chief's own message since the park
            var chiefEntry = deputy && promptId is null && askAt is null ? ChiefRelayEntry(question.Team, question.At) : null;
            if (promptId is null && askAt is null && chiefEntry is null)
            {
                refusedExit = Refuse("answer_no_user_prompt", $"No prompt typed by the user has reached this session since {id} was parked, so it cannot be answered for them. Ask them, or have them run: ah msg decision answer {id} \"<label>\"", "answer");
                return null;
            }

            writer = QuestionRelayWriter;
            stamp["writer"] = writer;
            (var field, proof) = promptId is not null ? ("relayed_prompt", $"relayed from a typed prompt ({promptId})")
                : askAt is not null ? ("relayed_ask", $"relayed from a dialog answer ({askAt})")
                : ("relayed_chief", $"relayed by the chief (entry {chiefEntry})");
            stamp[field] = promptId ?? askAt ?? chiefEntry!;
            return stamp;
        }

        // deputy-parity §4.4: an option answer here to a question ah adr ask parked settles that ADR as the user's, as the daemon's answer route does
        string? Answered(ParkedQuestion question, IReadOnlyList<string> chosen, bool freeText) =>
            AdrVerb.SettleFromOption(_graph, _cwd, question, chosen, freeText, id, writer, proof);

        var now = _graph.Io.Clock.UtcNow;
        string? Notify(string to, string eventName, string text) =>
            _graph.Mailbox.Send(MeshModule.EventRequest(to, "user", _cwd, dir, eventName, text), now).Failure is { } failure ? $"{failure.Code}: {failure.Message}" : null;

        var res = Hier.Decisions.AnswerQuestion(_graph.Io.Files, Hier.StateCalls, Hier.Progress, ChecklistPool, dir, _teamArg, id, Prove, Given, _opts.Text("note"), now, Notify, t => _graph.Roster.ReadTeamRecord(dir, t), Answered, out var notes);
        if (res is null)
        {
            return refusedExit;
        }

        if (res.Get("refused") is { IsMap: true } refused)
        {
            return Refuse(refused.Member("reason")!.Value.AsString(), refused.Member("detail")!.Value.AsString(), "answer");
        }

        foreach (var n in notes)
        {
            _out.Note("ah msg: decision answer recorded; " + n);
        }

        var chosen = string.Join(", ", res["labels"].AsArray().Select(static l => l.AsString()));
        var result = new JsonObject { ["id"] = id, ["team"] = res["team"], ["answered"] = true, ["labels"] = chosen };
        if (_teamArg is null)
        {
            _out.Note($"ah msg: answered {id} of team {res["team"].AsString()} ({res["header"].AsString()})");
        }
        if (res.Get("relayed_prompt") is { } relayedPrompt)
        {
            result["relayed_prompt"] = relayedPrompt;
        }
        else if (res.Get("relayed_ask") is { } relayedAsk)
        {
            result["relayed_ask"] = relayedAsk;
        }
        else if (res.Get("relayed_chief") is { } relayedChief)
        {
            result["relayed_chief"] = relayedChief;
        }

        TellChief(caller, "decision answer", id, proof is null ? chosen : $"{chosen}, {proof}");

        _out.Json(result);
        return 0;
    }

    /// <summary>The answer as the verb was given it, read against <paramref name="question"/>'s options: the labels or option text, and whether it is a free-text answer.</summary>
    private (IReadOnlyList<string> Given, bool FreeText) Given(ParkedQuestion question)
    {
        var options = question.Labels;
        // b431: --choice <letter|other:text>, the form the waiting list prints for d<k> and items, is accepted here too; other:<text> that is no option is a free-text answer
        var choice = _opts.Text("choice")?.Trim();
        var other = choice is not null && choice.StartsWith("other:", StringComparison.OrdinalIgnoreCase) ? choice[6..].Trim() : null;
        var freeText = other is { Length: > 0 } && ParkedQuestions.MatchLabel(question, other) is null;
        var given = choice is not null
            ? [other ?? (choice is [var l] && char.ToLowerInvariant(l) is var c and >= 'a' and <= 'z' && c - 'a' < options.Count ? options[c - 'a'] : choice)]
            : _opts.Texts("pick").Count > 0
            ? _opts.Texts("pick").Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= options.Count ? options[n - 1] : p).ToList()
            : [string.Join(' ', _opts.Positional.Skip(2)).Trim()];
        if (given.Count == 0 || given.Any(g => g.Length == 0))
        {
            throw _out.Fail("usage: ah msg decision answer <q id> (<option label> | --choice <a|b|...|other:<text>>) [--note <text>] [--pick <n>]...");
        }

        return (given, freeText);
    }
}
