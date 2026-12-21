using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Core.Json;
using Ah.Core.Text;
using Ah.Hierarchy;
using Ah.Roster;

namespace Ah.Cli.Verbs;

/// <summary>
/// <c>ah lessons propose|list</c> (ah2-54): lessons from earlier work, a lower-authority store than the rules (adr-30). Writes go to the daemon, which proves the caller;
/// reads run locally. Exit codes: 0 ok, 1 not found, 2 refused or bad input.
/// </summary>
internal static class LessonsVerb
{
    internal const string Usage =
        "usage: ah lessons propose --lesson T --when W --pointer P [--happened H] [--role R] [--path P]... [--until <work id>] [--team T] [--json] [--cwd <dir>] | list [--scope team|role|repo|global] [--role R] [--team T] [--all] [--brief <request id>] [--stats] [--json] [--cwd <dir>]\n"
        + "       ah lessons promote L<n> --to role|repo|global [--role R] [--json] [--cwd <dir>] | retire L<n>|<lesson file> --why W [--json] [--cwd <dir>]   (the user or the top-level Orchestrator)";

    private static readonly string[] NotWithBrief = ["scope", "role", "team", "all", "stats"];

    private static readonly HashSet<string> Bools = new(StringComparer.Ordinal) { "json", "all", "stats" };

    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["propose"] = ["lesson", "when", "pointer", "happened", "role", "path", "until", "team", "json", "cwd"],
        ["list"] = ["scope", "role", "team", "all", "brief", "stats", "json", "cwd"],
        ["promote"] = ["to", "role", "json", "cwd"],
        ["retire"] = ["why", "json", "cwd"],
    };

    internal static int Run(CliContext context, IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Count > 0 && args[0] is "--help" or "help")
        {
            stdout.WriteLine(Usage);
            return Lessons.Ok;
        }

        if (args.Count == 0 || !Allowed.TryGetValue(args[0], out var allowed))
        {
            return Fail(stderr, Usage);
        }

        var flags = new Dictionary<string, string?>(StringComparer.Ordinal);
        var paths = new List<string>();
        long? id = null;
        string? lessonFile = null;
        var first = 1;
        if (args[0] is "promote" or "retire")
        {
            if (args.Count >= 2 && args[0] == "retire" && LessonFiles.IsKey(args[1]))
            {
                lessonFile = args[1];
            }
            else if (args.Count < 2 || !args[1].StartsWith('L') || !long.TryParse(args[1].AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
            {
                return Fail(stderr, $"ah lessons {args[0]}: name the lesson as L<n>; {Usage}");
            }
            else
            {
                id = n;
            }

            first = 2;
        }

        for (var i = first; i < args.Count; i++)
        {
            var name = args[i].StartsWith("--", StringComparison.Ordinal) ? args[i][2..] : null;
            if (name is null || !allowed.Contains(name))
            {
                return Fail(stderr, $"ah lessons {args[0]}: {args[i]} is not understood; {Usage}");
            }

            if (Bools.Contains(name))
            {
                flags[name] = null;
            }
            else if (i + 1 < args.Count)
            {
                if (name == "path")
                {
                    paths.Add(args[++i]);
                }
                else
                {
                    flags[name] = args[++i];
                }
            }
            else
            {
                return Fail(stderr, $"ah lessons {args[0]}: {args[i]} needs a value; {Usage}");
            }
        }

        if (context.Services is not { } services)
        {
            stderr.WriteLine("ah lessons: the services have not been composed");
            return 70;
        }

        var g = services.Value;
        var dir = BacklogVerb.DirOf(g, flags.GetValueOrDefault("cwd") ?? Directory.GetCurrentDirectory());
        return args[0] switch
        {
            "propose" => Propose(context, g, dir, flags, paths, stdout, stderr),
            "list" => List(context, g, dir, flags, stdout, stderr),
            "promote" => Promote(context, g, dir, id!.Value, flags, stdout, stderr),
            _ => Retire(g, dir, id, lessonFile, flags, stdout, stderr),
        };
    }

    /// <summary>
    /// ah2-1450 B3: <c>retire L&lt;n&gt;</c> as today, then, with <c>lessons.dir</c> set and the row linked to a file in the caller's tree, that file
    /// retired too; <c>retire &lt;path&gt;</c> retires a lesson file in the caller's tree once the daemon has authorized it.
    /// </summary>
    private static int Retire(ServiceGraph g, string dir, long? id, string? lessonFile, Dictionary<string, string?> flags, TextWriter stdout, TextWriter stderr)
    {
        var setting = LessonFiles.Setting(dir);
        if (lessonFile is not null && setting is null)
        {
            return Fail(stderr, $"ah lessons retire: name the lesson as L<n>; {Usage}");
        }

        if (setting is not ({ } root, { } rel))
        {
            return Change(g, "retire", new JsonObject { ["op"] = "retire", ["dir"] = dir, ["id"] = id!.Value }, flags, ["why"], ["why"], stdout, stderr);
        }

        // Amendment 1 F2: only a file directly under lessons.dir, the set the reader reads
        if (lessonFile is not null && !LessonFiles.InDir(lessonFile, rel))
        {
            return Fail(stderr, $"ah lessons retire: no lesson file {lessonFile}", Lessons.NotFound);
        }

        var tree = TreeOf(g, flags, root);
        if (lessonFile is not null && !File.Exists(Path.Join(tree, lessonFile)))
        {
            return Fail(stderr, $"ah lessons retire: no lesson file {lessonFile} in this work tree", Lessons.NotFound);
        }

        var body = lessonFile is null ? new JsonObject { ["op"] = "retire", ["dir"] = dir, ["id"] = id!.Value } : new JsonObject { ["op"] = "retire", ["dir"] = dir, ["file"] = lessonFile };
        return Change(g, "retire", body, flags, ["why"], ["why"], stdout, stderr, (answer, message) =>
        {
            var file = lessonFile ?? (answer.Member("lesson")?.Member("file") is { IsText: true } f ? f.AsString() : null);
            if (file is null)
            {
                return (message, null);
            }

            var path = Path.Join(tree, file);
            if (!File.Exists(path))
            {
                return ($"{message}; its file {file} is not in this work tree: retire it where it lives", null);
            }

            try
            {
                var text = File.ReadAllText(path);
                if (MessageFront.ParseFrontmatter(text)?.Fields.Get("state") is { IsText: true } state && state.AsString() == "retired")
                {
                    return (lessonFile is null ? message : $"{file} is already retired", null);
                }

                File.WriteAllText(path, LessonFiles.Retire(text, answer.Member("by") is { IsText: true } by ? by.AsString() : null, flags["why"]!));
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                return (null, $"{(lessonFile is null ? "the lesson is retired in the database, but its" : "the")} file {file} could not be written: {e.Message}");
            }

            return (message, null);
        });
    }

    /// <summary>
    /// ah2-1450 B2: with <c>lessons.dir</c> set, <c>--to repo|role</c> names the lesson's file in the caller's work tree and, once the daemon has
    /// promoted the row, writes it there; otherwise exactly the DB promote.
    /// </summary>
    private static int Promote(CliContext context, ServiceGraph g, string dir, long id, Dictionary<string, string?> flags, TextWriter stdout, TextWriter stderr)
    {
        var body = new JsonObject { ["op"] = "promote", ["dir"] = dir, ["id"] = id };
        if (flags.GetValueOrDefault("to") is not ("repo" or "role") || LessonFiles.Setting(dir) is not ({ } root, { } rel)
            || Lessons.Read(context.Env.AhHome, dir, out _)?.FirstOrDefault(r => r.Id == id) is not { } row)
        {
            return Change(g, "promote", body, flags, ["to", "role"], ["to"], stdout, stderr);
        }

        var tree = TreeOf(g, flags, root);
        var file = row.File ?? LessonFiles.FreePath(tree, rel, LessonFiles.Slug(row.Lesson));
        if (!LessonFiles.InDir(file, rel))
        {
            return Fail(stderr, $"ah lessons promote: no lesson file {file}", Lessons.NotFound);
        }

        body["file"] = file;
        return Change(g, "promote", body, flags, ["to", "role"], ["to"], stdout, stderr, (answer, message) =>
        {
            var lesson = answer.Member("lesson");
            string? Of(string key) => lesson?.Member(key) is { IsText: true } t ? t.AsString() : null;
            var path = Path.Join(tree, file);
            var warning = string.Empty;
            try
            {
                if (row.File is not null && File.Exists(path))
                {
                    File.WriteAllText(path, LessonFiles.SetFront(File.ReadAllText(path), [("scope", Of("scope")), ("role", Of("role"))]));
                }
                else
                {
                    IReadOnlyList<string> paths = lesson?.Member("paths") is { IsArray: true } list ? [.. list.AsArray().Where(p => p.IsText).Select(p => p.AsString())] : [];
                    warning = string.Concat(paths.Where(LessonFiles.CutInFront).Select(p => $"; warning: path {p} is left out of the file: front matter cuts it at \" #\""));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, LessonFiles.Render(Of("scope"), Of("role"), paths, Of("until"), Of("by"), Of("promoted_by"), Of("lesson"), Of("when"), Of("pointer"), Of("happened")));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                return (null, $"the lesson is promoted in the database, but its file {file} could not be written: {e.Message}");
            }

            return ($"{message}; file {file} (commit it on this branch){warning}", null);
        });
    }

    /// <summary>ah2-1450: the caller's work tree: the git root of <c>--cwd</c> (else the current directory), else the repo root.</summary>
    private static string TreeOf(ServiceGraph g, Dictionary<string, string?> flags, string root)
    {
        try
        {
            return g.Config.FindGitRoot(flags.GetValueOrDefault("cwd") ?? Directory.GetCurrentDirectory()) ?? root;
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return root;
        }
    }

    /// <summary>Promote or retire: the daemon checks who may, and answers; <paramref name="after"/> runs on an ok answer and gives a message suffix or a failure (exit 2).</summary>
    private static int Change(ServiceGraph g, string op, JsonObject body, Dictionary<string, string?> flags, string[] fields, string[] needed, TextWriter stdout, TextWriter stderr,
        Func<JsonValue, string, (string? Message, string? Failure)>? after = null)
    {
        if (needed.FirstOrDefault(f => !flags.ContainsKey(f)) is { } missing)
        {
            return Fail(stderr, $"ah lessons {op}: --{missing} is needed; {Usage}");
        }

        foreach (var field in fields)
        {
            if (flags.GetValueOrDefault(field) is { } value)
            {
                body[field] = value;
            }
        }

        return Answer(g, op, body, flags.ContainsKey("json"), stdout, stderr, after);
    }

    /// <summary>Posts <paramref name="body"/> and prints the daemon's answer; its code is the exit code.</summary>
    private static int Answer(ServiceGraph g, string op, JsonObject body, bool json, TextWriter stdout, TextWriter stderr, Func<JsonValue, string, (string? Message, string? Failure)>? after = null)
    {
        var reply = g.Daemon.RequestAsync(new DaemonRequest("POST", "/v1/lessons", JsonText.ToUtf8(body, 0), TimeSpan.FromSeconds(30))).GetAwaiter().GetResult();
        JsonValue? answer = null;
        if (reply.Status == 200)
        {
            try
            {
                answer = JsonText.Parse(reply.Body.ToArray());
            }
            catch (JsonParseException)
            {
                answer = null;
            }
        }

        if (answer?.Member("code") is not { IsNumber: true } codeValue)
        {
            return Fail(stderr, $"ah lessons {op}: the daemon did not take the write ({(reply.Status == 0 ? reply.FallbackReason : "status " + reply.Status.ToString(System.Globalization.CultureInfo.InvariantCulture))}); nothing was written; start ahd and try again");
        }

        var code = (int)codeValue.AsNumber();
        var message = answer.Value.Member("message") is { IsText: true } m ? m.AsString() : string.Empty;
        if (code != Lessons.Ok)
        {
            return Fail(stderr, $"ah lessons {op}: {message}", code);
        }

        var (printed, failure) = after is null ? (message, null) : after(answer.Value, message);
        if (failure is not null)
        {
            return Fail(stderr, $"ah lessons {op}: {failure}");
        }

        stdout.WriteLine(json ? JsonText.Stringify(answer.Value, 0) : printed);
        return code;
    }

    private static int Fail(TextWriter stderr, string message, int code = Lessons.Refused)
    {
        stderr.WriteLine(message);
        return code;
    }

    private static int Propose(CliContext context, ServiceGraph g, string dir, Dictionary<string, string?> flags, List<string> paths, TextWriter stdout, TextWriter stderr)
    {
        foreach (var needed in new[] { "lesson", "when", "pointer" })
        {
            if (!flags.ContainsKey(needed))
            {
                return Fail(stderr, $"ah lessons propose: --{needed} is needed; {Usage}");
            }
        }

        var team = flags.GetValueOrDefault("team") ?? RulesStoreVerb.CallerAsk(context.Env, g, dir).Team;
        if (team is null && context.Env.GetVariable("CLAUDE_CODE_SESSION_ID") is { Length: > 0 } session)
        {
            // b722: the chief Orchestrator has no team file env, so its team is the one its session owns
            var owned = g.Roster.TeamsOfSession(dir, session);
            if (owned.Count > 1)
            {
                return Fail(stderr, $"ah lessons propose: you own {owned.Count} teams ({RosterModule.TeamListText(owned)}); name one: --team <name>");
            }

            if (owned is [null])
            {
                return Fail(stderr, "ah lessons propose: your team has no name (team.json), and a lesson is kept under a team's name; name one: --team <name>");
            }

            team = owned.Count == 1 ? owned[0] : null;
        }

        if (string.IsNullOrEmpty(team))
        {
            return Fail(stderr, $"ah lessons propose: you have no team; name one: --team <name>; {Usage}");
        }

        var pathArray = new JsonArray();
        foreach (var path in paths)
        {
            pathArray.Add(path);
        }

        var body = new JsonObject { ["op"] = "propose", ["dir"] = dir, ["team"] = team, ["paths"] = pathArray };
        foreach (var field in new[] { "lesson", "when", "pointer", "happened", "role", "until" })
        {
            if (flags.GetValueOrDefault(field) is { } value)
            {
                body[field] = value;
            }
        }

        return Answer(g, "propose", body, flags.ContainsKey("json"), stdout, stderr);
    }

    private static int List(CliContext context, ServiceGraph g, string dir, Dictionary<string, string?> flags, TextWriter stdout, TextWriter stderr)
    {
        if (flags.GetValueOrDefault("scope") is { } scope && !Lessons.Scopes.Contains(scope))
        {
            return Fail(stderr, $"ah lessons list: --scope is one of {string.Join(", ", Lessons.Scopes)}; {Usage}");
        }

        if (Lessons.Read(context.Env.AhHome, dir, out var error, out var unreadable) is not { } stored)
        {
            return Fail(stderr, $"ah lessons list: the lessons could not be read: {error}");
        }

        List<LessonRow> shown;
        if (flags.GetValueOrDefault("brief") is { } brief)
        {
            if (NotWithBrief.FirstOrDefault(flags.ContainsKey) is { } other)
            {
                return Fail(stderr, $"ah lessons list: --brief shows exactly what that request matches; --{other} does not go with it; {Usage}");
            }

            if (g.Hierarchy.Core.ResolveMsgId(brief, "request", dir, null, null).Key is not { } key)
            {
                return Fail(stderr, $"ah lessons list: no request {brief}", Lessons.NotFound);
            }

            var read = g.Hierarchy.Core.ReadMsgFile(key);
            try
            {
                shown = [.. LessonsFooter.ForRequest(g, context.Env.AhHome, dir, read.Member("fm"), read.Member("text") is { IsText: true } t ? t.AsString() : string.Empty)];
            }
            catch (InvalidOperationException e)
            {
                return Fail(stderr, $"ah lessons list: the lessons could not be read: {e.Message}");
            }
        }
        else
        {
            var all = flags.ContainsKey("all");
            shown = [.. stored.Select(r => Lessons.AsRead(g, context.Env.AhHome, dir, r)).Where(r => (all || r.State == "open")
                && (flags.GetValueOrDefault("scope") is not { } s || r.Scope == s)
                && (flags.GetValueOrDefault("role") is not { } role || r.Role == role)
                && (flags.GetValueOrDefault("team") is not { } team || r.Team == team))];
        }

        // ah2-1449: delivery stats, one query per run; --brief is a lookup and shows none
        var stats = flags.ContainsKey("brief") ? null : Lessons.Stats(context.Env.AhHome, dir);
        var withStats = flags.ContainsKey("stats");
        var logs = new Dictionary<(string Team, string Stream), string?>();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        LessonStats StatsOf(LessonRow row) => stats!.GetValueOrDefault(Lessons.KeyOf(row)) ?? LessonStats.None;
        (int Reworked, int WithItem, string? Flag) Rework(LessonRow row)
        {
            var s = StatsOf(row);
            var withItem = s.Deliveries.Where(d => d.Item is not null).ToList();
            var reworked = withItem.Count(d => ReworkedAfter(g, dir, d, logs));
            var flag = row.State == "open" && s.Shown == 0 && nowMs - row.CreatedMs > TimeSpan.FromDays(LessonsFooter.DeadAfterDays).TotalMilliseconds ? "dead"
                : s.Shown >= LessonsFooter.NotWorkingShown && withItem.Count >= LessonsFooter.NotWorkingWithItem && reworked * 2 >= withItem.Count ? "not working"
                : null;
            return (reworked, withItem.Count, flag);
        }

        if (flags.ContainsKey("json"))
        {
            var array = new JsonArray();
            foreach (var row in shown)
            {
                var json = Lessons.Json(row, stats is null ? null : StatsOf(row));
                if (withStats)
                {
                    var (reworked, withItem, flag) = Rework(row);
                    json["reworked"] = reworked;
                    json["with_item"] = withItem;
                    json["flag"] = flag is null ? JsonValue.Null : flag;
                }

                array.Add(json);
            }

            stdout.WriteLine(JsonText.Stringify(new JsonObject { ["lessons"] = array }, 0));
            return Lessons.Ok;
        }

        foreach (var row in shown)
        {
            if (stats is null)
            {
                stdout.WriteLine(Line(row));
                continue;
            }

            var s = StatsOf(row);
            var suffix = s.LastShownMs is { } last
                ? $" · shown {s.Shown}, last {DateTimeOffset.FromUnixTimeMilliseconds(last).UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}"
                : " · never shown";
            if (withStats)
            {
                var (reworked, withItem, flag) = Rework(row);
                suffix += $" · rework after {reworked} of {withItem}{(flag is null ? string.Empty : $" [{flag}]")}";
            }

            stdout.WriteLine(Line(row) + suffix);
        }

        // ah2-1450: a lesson file that is never delivered is listed so its author sees it; it has no scope, so a team or global filter leaves it out
        if (!flags.ContainsKey("brief") && flags.GetValueOrDefault("scope") is not ("team" or "global"))
        {
            foreach (var bad in unreadable)
            {
                stdout.WriteLine($"{bad.File} [unreadable: {bad.Reason}]");
            }
        }

        return Lessons.Ok;
    }

    /// <summary>
    /// ah2-1449: whether the delivery's checklist item was sent back for rework after it: a trail row into in progress caused by a reply (a reviewer's
    /// failing verdict), the row StageTiming calls <c>rework</c>, timed after the delivery. An unreadable log or time counts as no rework.
    /// </summary>
    private static bool ReworkedAfter(ServiceGraph g, string dir, LessonDelivery delivery, Dictionary<(string Team, string Stream), string?> logs)
    {
        if (delivery.Item is not { } item || delivery.Team is not { } team || item.IndexOf('/', StringComparison.Ordinal) is var slash && slash <= 0)
        {
            return false;
        }

        var stream = item[..slash];
        if (!logs.TryGetValue((team, stream), out var log))
        {
            try
            {
                log = g.Hierarchy.Progress.PlanLogText(dir, team, stream);
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                log = null;
            }

            logs[(team, stream)] = log;
        }

        return log is not null && HierarchyModule.ChecklistTrail(log, item[(slash + 1)..]).Any(r =>
            r.To == HierarchyModule.ChecklistStateInProgress && r.Cause?.Event == HierarchyModule.ChecklistEventReply
            && DateTimeOffset.TryParse(r.Ts, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            && at.ToUnixTimeMilliseconds() > delivery.ShownMs);
    }

    /// <summary>One lesson as <c>list</c> prints it, raw as rule text is: source first, then the lesson and when it applies.</summary>
    private static string Line(LessonRow row)
    {
        var where = row.Scope == Lessons.TeamScope ? $"team {row.Team}" : row.Scope;
        var role = row.Role is { } r ? $", for {r}" : string.Empty;
        var paths = row.Paths.Count > 0 ? $"; paths: {string.Join(", ", row.Paths)}" : string.Empty;
        var happened = row.Happened is { } h ? $"; happened: {h}" : string.Empty;
        var retired = row.State == "open" ? string.Empty : $" [{row.State}{(row.RetiredBy is { } by ? " by " + by : string.Empty)}{(row.RetiredWhy is { } why ? ": " + why : string.Empty)}]";
        return $"{row.File ?? $"L{row.Id}"} {where}{role}, by {row.By}, source {row.Pointer}: {row.Lesson} (when: {row.Applies}{paths}{happened}){retired}";
    }
}
