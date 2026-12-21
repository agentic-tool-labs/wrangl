using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Ah.Abstractions;
using Ah.Config;
using Ah.Core.Json;
using Ah.Core.Text;
using Ah.Core.Time;
using Ah.Hierarchy;

namespace Ah.Commands;

/// <summary>
/// <c>ah feedback mode|draft|send</c> (ah2-1561): the Wrangl friction self-report. Code builds what leaves the machine from the
/// allow-listed fields (<see cref="FeedbackReport"/>); the caller supplies only field values. Declines are <c>not-sent</c>, exit 0;
/// only malformed usage exits 2.
/// </summary>
internal static partial class FeedbackVerb
{
    internal const string Usage =
        "usage: ah feedback mode [auto|ask|off] [--project] [--cwd <dir>]\n" +
        "       ah feedback draft --json - [--cwd <dir>]      (stdin: {component, summary, command, happened, expected, error_text, repro[], workaround})\n" +
        "       ah feedback send <fb-id> [--answer q<k>] [--cwd <dir>]\n" +
        "  component: one of ah, ahd, plugin, hooks, herdr, web, tui, docs, other; any other value drafts as other and is listed in `dropped`.\n" +
        "  mode: auto sends itself, ask sends only on the user's yes, off never drafts or sends; the most restrictive layer wins.\n" +
        "  unset (the default): the first draft asks the user once which mode to use; the answer sets the user's mode.\n" +
        "  " + Scope + "\n" +
        "  To report one: pipe the facts as JSON to `ah feedback draft --json -` and do exactly what its `next` says.\n" +
        "  Issues are filed on " + FeedbackReport.Repo + " through gh, so they are posted under your own GitHub account.";

    /// <summary>What counts as Wrangl friction (spec §2.8, Amendment 2): printed in the usage and in every draft's <c>next</c>.</summary>
    internal const string Scope =
        "Report only friction whose fix would land in Wrangl (ah, ahd, plugin, hooks, Herdr integration, web/TUI, docs), not in the user's project, and never when this project is Wrangl itself: " +
        "a wrong or unclear ah/ahd refusal or error, a crash, a hook or gate denying correct work, misleading directive/skill/agent text, Herdr integration breakage, web UI/TUI defects, docs that disagree with the CLI, a missing verb that forces a workaround. " +
        "Not: the user's build, tests or code, Claude Code harness bugs, model mistakes, git/gh/network failures outside Wrangl, a gate correctly refusing. " +
        "Send only the friction's facts: no code, file contents, message bodies, names or paths.";

    private const string GhNote = "issues are posted under your GitHub account (gh auth)";

    private static readonly string[] Modes = ["auto", "ask", "off"];

    [Verb("roster:feedback")]
    internal static int Feedback(string[] rest, TextWriter stdout, TextWriter stderr) =>
        RosterCli.Execute(rest, stdout, stderr, Run);

    private static int Run(RosterContext c)
    {
        var words = c.Opts.Positionals;
        return words.Count == 0 ? UsageError(c, "name a subcommand: mode, draft or send")
            : words[0] switch
            {
                "mode" => Mode(c),
                "draft" => Draft(c),
                "send" => Send(c),
                _ => UsageError(c, $"unknown subcommand {LevelFiles.Quote(words[0])}"),
            };
    }

    private static int UsageError(RosterContext c, string detail, string refused = "usage")
    {
        c.Out(JsonValue.FromObject(new JsonObject { ["refused"] = refused, ["detail"] = detail }));
        c.Stderr.Write(Usage + "\n");
        return 2;
    }

    private static string? UnknownFlag(RosterContext c, params string[] allowed) => c.Opts.Keys.FirstOrDefault(k => k != "cwd" && Array.IndexOf(allowed, k) < 0);

    /// <summary>
    /// The effective mode and the resolved config it came from. Amendment 5: <c>off</c> in any layer is <c>off</c>; otherwise, while the
    /// user layer is unset, the mode is <c>unset</c> (a project or repo layer does not choose for the user).
    /// </summary>
    private static (string Mode, JsonObject Resolved) Effective(RosterContext c)
    {
        var resolved = c.Services.Config.ResolveConfig(c.Cwd);
        var mode = resolved.Get("feedback") is { IsText: true } m ? m.AsString() : null;
        var userSet = resolved.Get("feedbackLayers") is { IsMap: true } l && l.Member("user") is { IsText: true };
        return (mode == "off" ? "off" : userSet ? mode! : "unset", resolved);
    }

    private const string ModeKey = "feedback-mode";

    // Amendment 5: the three answers of the one mode question, in the mode each writes
    private static readonly (string Label, string Mode)[] ModeAnswers =
        [("Automatically send feedback", "auto"), ("Always ask if to send", "ask"), ("Never ask and don't send", "off")];

    private static string? Team(RosterContext c, JsonObject resolved) => c.TeamArg ?? (resolved.Get("team") is { IsText: true } t ? t.AsString() : null);

    /// <summary>
    /// The folded questions of the team's store, and the latest mode question parked there (null when none) with its key: each
    /// re-ask is keyed on the question it follows (<c>feedback-mode:&lt;qid&gt;</c>), so the park's de-dup holds per round.
    /// </summary>
    private static (List<ParkedQuestion> Questions, string? ModeId, string? ModeKeyParked) Store(RosterContext c, JsonObject resolved)
    {
        if (!c.Services.Files.ReadAskLog(ParkedQuestions.PathIn(UnshippedPark.Home(c.Services.Hierarchy, c.Dir, Team(c, resolved)))).TryLines(out var lines))
        {
            return ([], null, null);
        }

        string? modeId = null, key = null;
        foreach (var line in lines)
        {
            if (JsonText.TryParse(Encoding.UTF8.GetBytes(line), out var row) && Text(row, "kind") == "parked"
                && Text(row, "unshipped_key") is var k && IsModeKey(k))
            {
                (modeId, key) = (Text(row, "id"), k);
            }
        }

        return ([.. ParkedQuestions.Fold(string.Join('\n', lines))], modeId, key);
    }

    /// <summary>Amendment 6: the user file's <c>feedback.asked</c> and <c>feedback.applied</c> (the mode question ids), empty when absent.</summary>
    private static (string Asked, string Applied) AskState(RosterContext c)
    {
        var files = new LevelFiles(c);
        return files.Read(files.PathOf("global")).Get("feedback") is { IsMap: true } m ? (Text(m, "asked"), Text(m, "applied")) : (string.Empty, string.Empty);
    }

    /// <summary>
    /// Amendments 5 and 6: while the mode is unset, the question the user file says was asked, answered with a mode, writes the
    /// user's mode and <c>applied</c> once. A mode cleared after an answer was applied clears <c>asked</c> and <c>applied</c>, so the
    /// next draft asks again. Returns the mode then in effect.
    /// </summary>
    private static (string Mode, JsonObject Resolved) EffectiveAfterAnswer(RosterContext c)
    {
        var (mode, resolved) = Effective(c);
        if (mode != "unset")
        {
            return (mode, resolved);
        }

        var (asked, applied) = AskState(c);
        if (applied.Length > 0)
        {
            WriteMode(c, "user", null, asked: string.Empty, applied: string.Empty);
            return (mode, resolved);
        }

        var answered = AskedQuestion(c, resolved, asked) is { Open: false } q ? q.AnsweredLabels : [];
        foreach (var (label, chosen) in ModeAnswers)
        {
            if (answered.Contains(label, StringComparer.Ordinal))
            {
                WriteMode(c, "user", chosen, applied: asked);
                return Effective(c);
            }
        }

        return (mode, resolved);
    }

    /// <summary>The mode question <paramref name="asked"/> names in the team's store, or null. Ids are numbered per store, so another question with that id is not it.</summary>
    private static ParkedQuestion? AskedQuestion(RosterContext c, JsonObject resolved, string asked) =>
        asked.Length == 0 ? null : Store(c, resolved).Questions.FirstOrDefault(q => q.Id == asked && q.UnshippedKey is { } k && IsModeKey(k));

    private static bool IsModeKey(string key) => key == ModeKey || key.StartsWith(ModeKey + ":", StringComparison.Ordinal);

    /// <summary>The key to park the mode question under: the open one's (the park finds it), else a new round after the latest.</summary>
    private static string ModeQuestionKey(RosterContext c, JsonObject resolved)
    {
        var (questions, modeId, key) = Store(c, resolved);
        return modeId is null ? ModeKey : questions.Any(q => q.Id == modeId && q.Open) ? key! : ModeKey + ":" + modeId;
    }

    /// <summary>Writes <c>feedback.mode</c> (null keeps it) and, when given, <c>asked</c> / <c>applied</c> (empty removes the key).</summary>
    private static void WriteMode(RosterContext c, string scope, string? value, string? asked = null, string? applied = null)
    {
        var files = new LevelFiles(c);
        var path = files.PathOf(scope == "project" ? "repo" : "global");
        var data = files.Read(path);
        var block = data.Get("feedback") is { IsMap: true } m ? m.AsObject() : new JsonObject();
        if (value is not null)
        {
            block["mode"] = value;
        }

        foreach (var (key, id) in new[] { ("asked", asked), ("applied", applied) })
        {
            if (id is { Length: > 0 })
            {
                block[key] = id;
            }
            else if (id is not null)
            {
                block.Remove(key);
            }
        }

        data["feedback"] = block;
        files.Write(path, data);
    }

    /// <summary>Amendment 5: a draft whose signature the user already answered "Don't send" for is not offered again.</summary>
    private static bool Declined(RosterContext c, JsonObject resolved, string signature)
    {
        foreach (var q in Store(c, resolved).Questions.Where(q => !q.Open && q.AnsweredLabels.Contains("Don't send", StringComparer.Ordinal)))
        {
            var named = DraftRef().Match(q.Text);
            var meta = Path.Join(DraftsDir(c), named.Groups[1].Value + ".json");
            if (named.Success && File.Exists(meta) && JsonText.TryParse(File.ReadAllBytes(meta), out var row) && Text(row, "signature") == signature)
            {
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- mode

    private static int Mode(RosterContext c)
    {
        if (UnknownFlag(c, "project") is { } flag)
        {
            return UsageError(c, $"mode: unrecognized flag --{flag}");
        }

        var words = c.Opts.Positionals;
        // `--project` takes no value, but `mode --project auto` hands it the next word
        var value = words.Count > 1 ? words[1] : c.Opts.Text("project");
        if (words.Count > 2 || (value is not null && Array.IndexOf(Modes, value.Trim().ToLowerInvariant()) < 0))
        {
            return UsageError(c, $"mode: the mode is one of {string.Join(", ", Modes)}");
        }

        string? written = null;
        if (value is not null)
        {
            written = c.Opts.Has("project") ? "project" : "user";
            // b775: the user's own mode settles the question, so an answer to it is never applied after that mode is cleared
            WriteMode(c, written, value.Trim().ToLowerInvariant(), asked: written == "user" ? string.Empty : null);
        }

        var (mode, resolved) = EffectiveAfterAnswer(c);
        var layers = resolved.Get("feedbackLayers") is { IsMap: true } l ? l.AsObject() : new JsonObject();
        var output = new JsonObject
        {
            ["mode"] = mode,
            ["layers"] = new JsonObject
            {
                ["project"] = layers.Get("project") ?? JsonValue.Null,
                ["user"] = layers.Get("user") ?? JsonValue.Null,
            },
        };
        var notes = new List<string>();
        var set = value?.Trim().ToLowerInvariant();
        if (set is not null && set != mode)
        {
            notes.Add($"the {written} layer now says {set}, but {mode} is effective: the most restrictive layer wins");
        }

        if (set == "auto" || (set is null && mode == "auto"))
        {
            notes.Add(GhNote);
        }

        if (notes.Count > 0)
        {
            output["note"] = string.Join("; ", notes);
        }

        c.Out(JsonValue.FromObject(output));
        return 0;
    }

    // ---------------------------------------------------------------- draft

    private static int Draft(RosterContext c)
    {
        if (UnknownFlag(c, "json") is { } flag)
        {
            return UsageError(c, $"draft: unrecognized flag --{flag}");
        }

        var words = c.Opts.Positionals;
        if (!c.Opts.Has("json") || words.Count > 2 || (words.Count == 2 && words[1] != "-"))
        {
            return UsageError(c, "draft: pipe one JSON object to `ah feedback draft --json -`");
        }

        var (mode, resolved) = EffectiveAfterAnswer(c);
        if (mode == "off")
        {
            c.Out(JsonValue.FromObject(new JsonObject { ["status"] = "not-sent", ["reason"] = "mode-off" }));
            return 0;
        }

        string text;
        using (var reader = new StreamReader(CommandsModule.StandardInput(), new UTF8Encoding(false)))
        {
            text = reader.ReadToEnd();
        }

        if (!JsonText.TryParse(Encoding.UTF8.GetBytes(text), out var parsed) || !parsed.IsMap)
        {
            return UsageError(c, "draft: stdin is not one JSON object");
        }

        var dropped = new List<string>();
        var fields = FeedbackReport.Read(parsed.AsObject(), Known(c), dropped, out var scrubbed, out var unknownComponent);
        var signature = FeedbackReport.Signature(fields);
        if (Declined(c, resolved, signature))
        {
            c.Out(JsonValue.FromObject(new JsonObject { ["status"] = "not-sent", ["reason"] = "declined", ["signature"] = signature }));
            return 0;
        }

        var (title, body) = FeedbackReport.Render(fields, SystemValues(c, resolved), signature);
        var id = "fb-" + Guid.NewGuid().ToString("N")[..8];
        var dir = DraftsDir(c);
        var path = Path.Join(dir, id + ".md");
        LevelFiles.WriteAtomically(path, "# " + title + "\n" + body);
        var record = new JsonObject
        {
            ["id"] = id,
            ["fields"] = FieldsJson(fields),
            ["signature"] = signature,
            ["mode"] = mode,
            ["created"] = Timestamps.ToIsoString(c.Services.Clock.UtcNow),
            // Amendment 6: send posts an unchanged draft as is
            ["hash"] = DraftHash(title, body),
            // b775: the one header line send leaves unscrubbed in an edited draft
            ["header"] = body[..body.IndexOf('\n', StringComparison.Ordinal)],
        };
        LevelFiles.WriteAtomically(Path.Join(dir, id + ".json"), JsonText.Stringify(JsonValue.FromObject(record), 2) + "\n");

        var droppedJson = new JsonArray();
        foreach (var key in dropped)
        {
            droppedJson.Add(key);
        }

        if (unknownComponent is not null)
        {
            droppedJson.Add(new JsonObject { ["field"] = "component", ["value"] = unknownComponent, ["reason"] = "unknown component; used other" });
        }

        string next;
        if (mode == "unset")
        {
            // Amendments 5 and 6: one mode question per user, parked by code and recorded as feedback.asked; while it is open (or
            // parked in another team's store) a later draft parks nothing; one closed without a mode label is parked again
            var asked = AskState(c).Asked;
            string? qid = asked, error = null;
            var found = AskedQuestion(c, resolved, asked);
            // b775: not in this team's store: another team's, or lost; which one cannot be told from here, so `next` names the way out
            var lost = asked.Length > 0 && found is null;
            if (asked.Length == 0 || found is { Open: false })
            {
                var question = "Wrangl, the plugin that runs your agent teams, hit a problem in itself and wrote a report for its makers. How should it handle reports like this from this machine? "
                    + $"A sent report is posted as a GitHub issue under your own GitHub account. You are asked this once. (First report: \"{title}\"; its text: {path}; posted to {FeedbackReport.Repo})";
                var notice = new UnshippedNotice(
                    ModeQuestionKey(c, resolved), "Wrangl feedback", question, [.. ModeAnswers.Select(static a => a.Label)], "not sent", "eventually", body,
                    Notes: ["This report and later ones are sent without asking you.", "You are asked about each report, and it is sent only if you say yes.", "This report is not sent, and no more are written."]);
                (qid, _, error) = UnshippedPark.Park(c.Services.Files, c.Services.Hierarchy, c.Services.Clock, c.Dir, Team(c, resolved), notice);
                if (qid is not null)
                {
                    WriteMode(c, "user", null, asked: qid);
                }
            }

            next = qid is null
                ? $"The mode question could not be parked ({error}); nothing is sent until the user runs `ah feedback mode auto|ask|off`."
                : $"Do nothing more now: the user is asked once ({qid}) how to handle Wrangl feedback. When {qid} is answered, run `ah feedback send {id}` and do what it says."
                    + (lost ? $" {qid} is not among this team's questions: it was asked in another team, or it is gone. If the user cannot find it, tell them to choose with `ah feedback mode auto|ask|off`, then run `ah feedback send {id}`; nothing is sent until then." : string.Empty);
        }
        else
        {
            next = Next(mode, id, title, path);
        }

        c.Out(JsonValue.FromObject(new JsonObject
        {
            ["status"] = "drafted",
            ["id"] = id,
            ["path"] = path,
            ["title"] = title,
            ["body"] = body,
            ["signature"] = signature,
            ["mode"] = mode,
            ["dropped"] = droppedJson,
            ["scrubbed"] = (double)scrubbed,
            ["next"] = next,
        }));
        return 0;
    }

    private static string Next(string mode, string id, string title, string path)
    {
        if (mode == "auto")
        {
            return $"{Scope} If this draft fits, run `ah feedback send {id}`, then report the URL to the user in one line.";
        }

        // Approved and Declined find the draft by the feedback:<id> in this text
        var question = "Wrangl, the plugin that runs your agent teams, hit a problem in itself and wrote a report for its makers. Should it be sent? It is posted as a GitHub issue under your own GitHub account. "
            + $"\"Never ask again\" turns these reports off. (Report: \"{title}\"; its text: {path}; posted to {FeedbackReport.Repo}; reference: feedback:{id})";
        var park = "ah msg decision park --header 'Wrangl feedback' --question " + RosterContext.ShQuote(question)
            + " --option Send --option \"Don't send\" --option 'Never ask again' --default 'not sent' --class eventually";
        return $"{Scope} If this draft fits, run `{park}`. Show the user `body` verbatim in your report. When the q<k> it parked is answered: Send → `ah feedback send {id} --answer q<k>`; Never ask again → `ah feedback mode off`; Don't send → nothing.";
    }

    private static JsonObject FieldsJson(FeedbackFields f)
    {
        var repro = new JsonArray();
        foreach (var step in f.Repro)
        {
            repro.Add(step);
        }

        return new JsonObject
        {
            ["component"] = f.Component,
            ["summary"] = f.Summary,
            ["command"] = f.Command,
            ["happened"] = f.Happened,
            ["expected"] = f.Expected,
            ["error_text"] = f.ErrorText,
            ["repro"] = repro,
            ["workaround"] = f.Workaround,
        };
    }

    // ---------------------------------------------------------------- send

    private static int Send(RosterContext c)
    {
        if (UnknownFlag(c, "answer") is { } flag)
        {
            return UsageError(c, $"send: unrecognized flag --{flag}");
        }

        var words = c.Opts.Positionals;
        if (words.Count != 2 || !DraftId().IsMatch(words[1]))
        {
            return UsageError(c, "send: name one draft id, fb- and 8 lowercase letters or digits");
        }

        var id = words[1];
        var dir = DraftsDir(c);
        var path = Path.Join(dir, id + ".md");
        var metaPath = Path.Join(dir, id + ".json");
        if (!File.Exists(path) || !File.Exists(metaPath))
        {
            return UsageError(c, $"send: no draft {id} in {dir}", "unknown-id");
        }

        var draft = File.ReadAllText(path).ReplaceLineEndings("\n");
        var newline = draft.IndexOf('\n', StringComparison.Ordinal);
        var firstLine = newline < 0 ? draft : draft[..newline];
        var draftTitle = firstLine.StartsWith("# ", StringComparison.Ordinal) ? firstLine[2..] : firstLine;
        var draftBody = newline < 0 ? string.Empty : draft[(newline + 1)..];
        // a hand-edited meta file must not put its own text into the gh search: only a signature of the §2.6 shape is used
        var signature = JsonText.TryParse(File.ReadAllBytes(metaPath), out var meta) && meta.Member("signature") is { IsText: true } s && SignatureShape().IsMatch(s.AsString())
            ? s.AsString()
            : string.Empty;

        JsonObject NotSent(string reason, JsonObject? extra = null)
        {
            var o = new JsonObject { ["status"] = "not-sent", ["reason"] = reason, ["id"] = id, ["path"] = path };
            foreach (var key in extra?.Keys ?? [])
            {
                o[key] = extra!.Get(key)!.Value;
            }

            return o;
        }

        int Emit(JsonObject o)
        {
            c.Out(JsonValue.FromObject(o));
            return 0;
        }

        // 1. the mode now, not the mode at draft time
        var (mode, resolved) = EffectiveAfterAnswer(c);
        if (mode == "off")
        {
            // Amendment 5: off drops the pending draft
            File.Delete(path);
            File.Delete(metaPath);
            return Emit(NotSent("mode-off", new JsonObject { ["dropped"] = true }));
        }

        // Amendment 5: nothing is sent before the user has chosen
        if (mode == "unset")
        {
            return Emit(NotSent("awaiting-mode"));
        }

        // 2. ask: only an answered Send to the question that names this draft
        if (mode == "ask" && !Approved(c, resolved, id, c.Opts.Text("answer")))
        {
            return Emit(NotSent("awaiting-approval", new JsonObject { ["next"] = Next("ask", id, draftTitle, path) }));
        }

        // 7 (computed first so every later decline can offer the same text): the final scrub of what may have been edited
        var known = Known(c);
        // Amendment 6: an unchanged draft posts as is; an edited one re-scrubs only caller text, never the template (a substring
        // name such as `ted` would otherwise hit `### Expected`, the `[feedback]` prefix or the signature)
        var unchanged = JsonText.TryParse(File.ReadAllBytes(metaPath), out var original) && Text(original, "hash") is { Length: > 0 } hash
            && hash == DraftHash(draftTitle, draftBody);
        var header = Text(original, "header");
        string Rescrub(string line) => FeedbackReport.IsTemplateLine(line, header) ? line : FeedbackReport.Quote(FeedbackReport.Scrub(line, known, out _));
        const string Prefix = FeedbackReport.TitlePrefix;
        var title = unchanged ? draftTitle
            : draftTitle.StartsWith(Prefix, StringComparison.Ordinal) ? Prefix + Rescrub(draftTitle[Prefix.Length..]) : Rescrub(draftTitle);
        var body = unchanged ? draftBody : string.Join('\n', draftBody.Split('\n').Select(Rescrub));
        var rescrubbed = title != draftTitle || body != draftBody;
        JsonObject Manual(string reason)
        {
            var url = $"https://github.com/{FeedbackReport.Repo}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
            return NotSent(reason, new JsonObject { ["manual"] = url.Length <= 8000 ? url : JsonValue.Null });
        }

        // 3. already sent, or the same signature already posted or matched from this machine
        var ledgerPath = Path.Join(CanonicalHome(c), "state", "feedback-sent.jsonl");
        var ledger = ReadLedger(ledgerPath);
        var byId = ledger.FindIndex(r => Text(r, "id") == id);
        if (byId >= 0)
        {
            return Emit(new JsonObject { ["status"] = "duplicate", ["url"] = Text(ledger[byId], "url"), ["id"] = id });
        }

        var bySignature = signature.Length == 0 ? -1 : ledger.FindIndex(r => Text(r, "signature") == signature);
        if (bySignature >= 0)
        {
            return Emit(new JsonObject { ["status"] = "duplicate", ["url"] = Text(ledger[bySignature], "url"), ["id"] = id });
        }

        // 4. the cap: 3 sends in the rolling last 24 hours on this machine
        var now = c.Services.Clock.UtcNow;
        if (ledger.Count(r => Text(r, "status") == "sent" && DateTimeOffset.TryParse(Text(r, "at"), System.Globalization.CultureInfo.InvariantCulture, out var at) && now - at < TimeSpan.FromHours(24)) >= 3)
        {
            return Emit(Manual("cap"));
        }

        // 5. gh present and logged in
        var runner = c.Services.Launch?.Processes;
        var auth = runner is null ? null : IssueIntake.RunGh(runner, ["auth", "status", "--hostname", "github.com"], null);
        if (auth is null)
        {
            return Emit(Manual("no-gh"));
        }

        if (auth.Status != 0)
        {
            return Emit(Manual("gh-auth"));
        }

        void Record(string status, string url) =>
            AppendLedger(ledgerPath, new JsonObject { ["id"] = id, ["signature"] = signature, ["status"] = status, ["url"] = url, ["at"] = Timestamps.ToIsoString(now) });

        // 6. an open issue already carries the signature; a search that fails does not block
        if (signature.Length > 0)
        {
            var search = IssueIntake.RunGh(runner!, ["issue", "list", "-R", FeedbackReport.Repo, "--state", "open", "--search", signature, "--json", "url,title", "--limit", "1"], null);
            if (search is { Status: 0 } && JsonText.TryParse(Encoding.UTF8.GetBytes(search.Out), out var found) && found.IsArray
                && found.AsArray().Count > 0 && found.AsArray()[0] is { IsMap: true } hit && hit.Member("url") is { IsText: true } openUrl)
            {
                Record("duplicate", openUrl.AsString());
                return Emit(new JsonObject { ["status"] = "duplicate", ["url"] = openUrl.AsString(), ["id"] = id });
            }
        }

        // 8. post the re-scrubbed bytes
        var bodyFile = Path.Join(dir, $".{id}.post.{Environment.ProcessId}.md");
        IssueIntake.GhRun? created;
        try
        {
            LevelFiles.WriteAtomically(bodyFile, body);
            created = IssueIntake.RunGh(runner!, ["issue", "create", "-R", FeedbackReport.Repo, "--title", title, "--body-file", bodyFile], null);
        }
        finally
        {
            File.Delete(bodyFile);
        }

        if (created is null)
        {
            return Emit(Manual("no-gh"));
        }

        if (created.Status != 0)
        {
            var err = created.Err;
            if (NoAccess().IsMatch(err))
            {
                return Emit(Manual("no-access"));
            }

            var first = err.ReplaceLineEndings("\n").Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? string.Empty;
            var result = Manual("gh-error");
            result["error"] = FeedbackReport.Scrub(first.Trim(), known, out _);
            return Emit(result);
        }

        var posted = created.Out.ReplaceLineEndings("\n").Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? string.Empty;
        Record("sent", posted);
        var sent = new JsonObject { ["status"] = "sent", ["url"] = posted, ["id"] = id };
        sent["rescrubbed"] = rescrubbed;

        return Emit(sent);
    }

    /// <summary>Whether <paramref name="answer"/> names a parked question in the team's store that names <c>feedback:&lt;id&gt;</c> and was answered Send.</summary>
    private static bool Approved(RosterContext c, JsonObject resolved, string id, string? answer)
    {
        if (!ParkedQuestions.IsId(answer))
        {
            return false;
        }

        return Store(c, resolved).Questions.FirstOrDefault(q => q.Id == answer) is { Open: false } question
            && question.AnsweredLabels.Contains("Send", StringComparer.Ordinal)
            && question.Text.Contains($"feedback:{id}", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- files

    /// <summary>The canonical home, <c>&lt;passwd home&gt;/.claude/ah2</c>, as the decision audit uses (test mode: <c>HOME</c>).</summary>
    private static string CanonicalHome(RosterContext c) => Path.Join(c.Services.Environment.HomeDirectory, ".claude", "ah2");

    private static string DraftsDir(RosterContext c) => Path.Join(CanonicalHome(c), "state", "feedback");

    private static List<JsonValue> ReadLedger(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        return [.. File.ReadAllLines(path).Select(l => JsonText.TryParse(Encoding.UTF8.GetBytes(l), out var row) && row.IsMap ? row : JsonValue.Null).Where(r => r.IsMap)];
    }

    private static void AppendLedger(string path, JsonObject row)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, JsonText.Stringify(JsonValue.FromObject(row), 0) + "\n");
    }

    private static string DraftHash(string title, string body) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(title + "\n" + body)));

    private static string Text(JsonValue row, string key) => row.Member(key) is { IsText: true } v ? v.AsString() : string.Empty;

    // ---------------------------------------------------------------- what code supplies

    /// <summary>§2.3's code-supplied values: version, OS family and architecture, harness, dispatch. Nothing else.</summary>
    private static FeedbackSystem SystemValues(RosterContext c, JsonObject resolved)
    {
        var version = Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "AhVersion")?.Value is { Length: > 0 } v
            ? v
            : c.Services.Environment.Plugin?.Version is { Length: > 0 } pv ? pv : "unknown";
        var family = OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsWindows() ? "Windows" : "other";
        var env = c.Services.Environment;
        // the same test HomeTrust uses for a Claude Code session
        var harness = env.GetVariable("CLAUDECODE") is not null || env.GetVariable("CLAUDE_CODE_SESSION_ID") is not null ? "claude-code" : "other";
        return new FeedbackSystem(version, family + " " + RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(), harness, ConfigModule.DispatchMode(resolved));
    }

    /// <summary>§2.4 layer 1: every known local value this machine can name; a source that cannot be read is skipped.</summary>
    private static FeedbackKnown Known(RosterContext c)
    {
        var known = new FeedbackKnown();
        void Try(Action read)
        {
            try
            {
                read();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // best effort: layer 2 still runs
            }
        }

        var runner = c.Services.Launch?.Processes;
        string? Git(params string[] args)
        {
            if (runner is null)
            {
                return null;
            }

            var r = runner.Run(new ProcessRequest(["git", "-C", c.Cwd, .. args], Timeout: TimeSpan.FromSeconds(10)));
            return r is { ExitCode: 0, TimedOut: false } ? Utf8Text.Decode(r.Stdout.Span) : null;
        }

        IEnumerable<string> Lines(string? text) => (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

        var env = c.Services.Environment;
        Try(() => known.Add(env.HomeDirectory, "<home>"));
        Try(() => known.Add(Environment.UserName, "<user>"));
        Try(() => known.Add(env.GetVariable("USER"), "<user>"));
        Try(() => known.Add(Git("config", "--get", "user.name")?.Trim(), "<user>"));
        Try(() => known.Add(Git("config", "--get", "user.email")?.Trim(), "<email>"));
        Try(() =>
        {
            var full = System.Net.Dns.GetHostName();
            known.Add(full, "<host>");
            known.Add(full.Split('.')[0], "<host>");
        });
        Try(() => known.Add(Environment.MachineName, "<host>"));
        Try(() =>
        {
            if (c.Services.Config.FindGitRoot(c.Cwd) is { } root)
            {
                known.Add(root, "<repo>");
                known.Add(Path.GetFileName(root.TrimEnd('/')), "<repo>", wholeToken: true);
            }
        });
        Try(() =>
        {
            foreach (var line in Lines(Git("worktree", "list", "--porcelain")).Where(l => l.StartsWith("worktree ", StringComparison.Ordinal)))
            {
                known.Add(line["worktree ".Length..], "<repo>");
            }
        });
        Try(() =>
        {
            // the owner and name of origin, from either an https or an scp-style url
            var origin = Git("remote", "get-url", "origin")?.Trim();
            if (origin is { Length: > 0 })
            {
                var parts = origin.Replace(':', '/').TrimEnd('/').Split('/');
                if (parts.Length >= 2)
                {
                    known.Add(parts[^1].EndsWith(".git", StringComparison.Ordinal) ? parts[^1][..^4] : parts[^1], "<repo>", wholeToken: true);
                    known.Add(parts[^2], "<repo>", wholeToken: true);
                }
            }
        });
        Try(() =>
        {
            var teams = c.Services.Roster.ListTeamNamesChecked(c.Dir) ?? [];
            foreach (var team in teams)
            {
                known.Add(team, "<team>", wholeToken: true);
            }

            foreach (var team in teams)
            {
                if (c.Services.Roster.ReadTeamRecord(c.Dir, team).Member("members") is { IsArray: true } members)
                {
                    foreach (var member in members.AsArray())
                    {
                        known.Add(member.Member("name") is { IsText: true } name ? name.AsString() : null, "<member>", wholeToken: true);
                    }
                }
            }
        });
        Try(() =>
        {
            foreach (var branch in Lines(Git("for-each-ref", "--format=%(refname:short)", "refs/heads")))
            {
                known.Add(branch, "<branch>", wholeToken: true);
            }
        });
        return known;
    }

    [GeneratedRegex(@"^fb-[0-9a-z]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DraftId();

    [GeneratedRegex(@"feedback:(fb-[0-9a-z]{8})\b", RegexOptions.CultureInvariant)]
    private static partial Regex DraftRef();

    [GeneratedRegex(@"^wf-[0-9a-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SignatureShape();

    // E2 (gh source, pkg/cmd/issue/create/create.go and the repository lookup): an unknown or hidden repo answers "Could not resolve to a
    // Repository", a repo without issues "has disabled issues"
    [GeneratedRegex(@"Could not resolve|disabled issues|\b404\b|\b403\b|permission", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NoAccess();
}
