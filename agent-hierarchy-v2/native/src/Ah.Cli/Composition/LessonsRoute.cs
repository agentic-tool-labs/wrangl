using Ah.Abstractions;
using Ah.Cli.Verbs;
using Ah.Core.Json;
using Ah.Core.Text;
using Ah.Hierarchy;
using Ah.StateDb;

namespace Ah.Cli.Composition;

/// <summary>
/// One stored lesson (ah2-54). <see cref="Paths"/> are repo-relative prefixes; empty when the lesson names none. <see cref="File"/> (ah2-1450) is the
/// repo-relative path of a lesson read from a file, null for a DB lesson; a file lesson with no linked DB row has <see cref="Id"/> 0.
/// </summary>
internal sealed record LessonRow(long Id, string Scope, string? Team, string? Role, IReadOnlyList<string> Paths, string? Happened, string Lesson, string Applies, string Pointer,
    string? UntilItem, string By, string State, string? RetiredBy, string? RetiredWhy, long CreatedMs, long UpdatedMs, string? PromotedBy = null, long? PromotedMs = null, string? File = null);

/// <summary>ah2-1450: a lesson file that is never delivered, and why; <c>list</c> prints it so its author sees it.</summary>
internal sealed record UnreadableLesson(string File, string Reason);

/// <summary>
/// ah2-1450 (adr-117): repo and role lessons as markdown files under <c>lessons.dir</c>, read straight from the main checkout on each read (no index).
/// Advisory as every lesson read is: a bad setting reads as unset, a missing directory as no files, and one unreadable file never hides the others.
/// </summary>
internal static class LessonFiles
{
    private static readonly string[] Required = ["Lesson", "When", "Pointer"];

    /// <summary>The repo root and the repo-relative lessons directory of the hier dir <paramref name="dir"/>, or null when file lessons are off.</summary>
    internal static (string Root, string Rel)? Setting(string dir)
    {
        var hier = Path.TrimEndingDirectorySeparator(dir);
        if (Path.GetFileName(hier) != "ah2" || Path.GetDirectoryName(hier) is not { } claude || Path.GetFileName(claude) != ".claude" || Path.GetDirectoryName(claude) is not { } root)
        {
            return null;
        }

        string? rel;
        try
        {
            var path = Path.Join(hier, "agent-hierarchy.json");
            rel = File.Exists(path) && JsonText.Parse(File.ReadAllText(path)).Member("lessons")?.Member("dir") is { IsText: true } t ? t.AsString() : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return null;
        }

        return rel is { Length: > 0 } && !rel.StartsWith('/') && !rel.Split('/').Contains("..") ? (root, rel.TrimEnd('/')) : null;
    }

    /// <summary>Whether <paramref name="text"/> is a lesson file key: a repo-relative path ending <c>.md</c> of at most 200 characters.</summary>
    internal static bool IsKey(string text) =>
        text.Length is > 3 and <= 200 && text.EndsWith(".md", StringComparison.Ordinal) && !text.StartsWith('/') && !text.Split('/').Contains("..");

    /// <summary>The lesson files directly under <c>&lt;root&gt;/&lt;rel&gt;</c>, by name; a missing directory is none.</summary>
    internal static (IReadOnlyList<LessonRow> Rows, IReadOnlyList<UnreadableLesson> Unreadable) Read(string root, string rel)
    {
        var rows = new List<LessonRow>();
        var unreadable = new List<UnreadableLesson>();
        string[] paths;
        try
        {
            paths = Directory.Exists(Path.Join(root, rel)) ? Directory.GetFiles(Path.Join(root, rel), "*.md", SearchOption.TopDirectoryOnly) : [];
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return (rows, unreadable);
        }

        foreach (var path in paths.Where(p => p.EndsWith(".md", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var file = rel + "/" + Path.GetFileName(path);

            // review F1: the path is a footer label and a stats key, printed unquoted: only a plain key-shaped one is delivered, and a bad one is listed escaped
            if (!IsKey(file) || !System.Text.RegularExpressions.Regex.IsMatch(file, "^[A-Za-z0-9._/-]+$"))
            {
                unreadable.Add(new(SafeText.Render(file), "bad file name: a lesson file path is letters, digits, . _ - and /, at most 200 characters"));
                continue;
            }

            try
            {
                var ms = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
                if (Parse(File.ReadAllText(path), file, ms, out var reason) is { } row)
                {
                    rows.Add(row);
                }
                else
                {
                    unreadable.Add(new(file, reason!));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                unreadable.Add(new(file, e.Message));
            }
        }

        return (rows, unreadable);
    }

    /// <summary>B2: a lesson file's name from its text: lowercased, runs of anything but <c>[a-z0-9]</c> to <c>-</c>, trimmed, at most 60 characters.</summary>
    internal static string Slug(string lesson)
    {
        var slug = System.Text.RegularExpressions.Regex.Replace(lesson.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        slug = slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
        return slug.Length == 0 ? "lesson" : slug;
    }

    /// <summary>B2: <c>&lt;rel&gt;/&lt;slug&gt;.md</c>, or <c>-2</c>, <c>-3</c>… when that file already exists in <paramref name="tree"/>.</summary>
    internal static string FreePath(string tree, string rel, string slug)
    {
        var file = $"{rel}/{slug}.md";
        for (var n = 2; File.Exists(Path.Join(tree, file)); n++)
        {
            file = $"{rel}/{slug}-{n}.md";
        }

        return file;
    }

    /// <summary>Amendment 1 F4: whether the front-matter parser would cut <paramref name="path"/> at a white space followed by <c>#</c>.</summary>
    internal static bool CutInFront(string path) => System.Text.RegularExpressions.Regex.IsMatch(path, @"\s#");

    /// <summary>Amendment 1 F2: whether <paramref name="file"/> sits directly under <paramref name="rel"/>, the set the reader reads.</summary>
    internal static bool InDir(string file, string rel) => Path.GetDirectoryName(file)?.Replace('\\', '/') == rel;

    /// <summary>B2: a new lesson file from a promoted row: front matter, then the head lines, and no detail section (the author adds one in review).</summary>
    internal static string Render(string? scope, string? role, IEnumerable<string> paths, string? until, string? by, string? promotedBy, string? lesson, string? when, string? pointer, string? happened)
    {
        // Amendment 1 F4: a head value stays on its line, and a path the front-matter parser would cut at " #" is left out (the caller warns)
        static string? One(string? s) => s?.ReplaceLineEndings(" ");
        var kept = string.Join(", ", paths.Where(p => !CutInFront(p)));
        return $"---\nscope: {scope}\nrole: {role}\npaths: {kept}\nuntil: {until}\nby: {by}\npromoted_by: {promotedBy}\nstate: open\n---\nLesson: {One(lesson)}\nWhen: {One(when)}\nPointer: {One(pointer)}\n"
            + (happened is null ? string.Empty : $"Happened: {One(happened)}\n");
    }

    /// <summary>
    /// B2/B3: <paramref name="text"/> with each front-matter field of <paramref name="set"/> set (its line replaced, or added before the closing fence);
    /// every other byte kept. Throws <see cref="InvalidOperationException"/> when there is no front matter.
    /// </summary>
    internal static string SetFront(string text, IReadOnlyList<(string Key, string? Value)> set)
    {
        var lines = text.Split('\n').ToList();
        var close = lines.FindIndex(1, l => l.Trim() == "---");
        if (lines.Count == 0 || lines[0].Trim() != "---" || close < 0)
        {
            throw new InvalidOperationException("it has no front matter");
        }

        foreach (var (key, value) in set)
        {
            var at = lines.FindIndex(1, close - 1, l => l.StartsWith(key + ":", StringComparison.Ordinal));
            var line = $"{key}: {value}".TrimEnd() + (at >= 0 && lines[at].EndsWith('\r') ? "\r" : string.Empty);
            if (at >= 0)
            {
                lines[at] = line;
            }
            else
            {
                lines.Insert(close++, line);
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>B3: <paramref name="text"/> retired by <paramref name="by"/>: front matter <c>state</c> and <c>retired_by</c>, and the <c>Retired:</c> head line set to <paramref name="why"/> (on one line).</summary>
    internal static string Retire(string text, string? by, string why)
    {
        var lines = SetFront(text, [("state", "retired"), ("retired_by", by)]).Split('\n').ToList();
        var start = lines.FindIndex(1, l => l.Trim() == "---") + 1;
        var end = lines.FindIndex(start, l => l.Trim().Length == 0) is var blank and >= 0 ? blank : lines.Count;
        var line = "Retired: " + why.ReplaceLineEndings(" ").Trim();
        var at = lines.FindIndex(start, end - start, l => l.StartsWith("Retired:", StringComparison.Ordinal));
        if (at >= 0)
        {
            lines[at] = line + (lines[at].EndsWith('\r') ? "\r" : string.Empty);
        }
        else
        {
            lines.Insert(end, line);
        }

        return string.Join('\n', lines);
    }

    /// <summary>One lesson file as a row (<see cref="LessonRow.Id"/> 0), or null with <paramref name="reason"/> when it is unreadable.</summary>
    internal static LessonRow? Parse(string text, string file, long ms, out string? reason)
    {
        reason = null;
        if (MessageFront.ParseFrontmatter(text) is not ({ } fields, var end))
        {
            reason = "no closing front-matter fence";
            return null;
        }

        string? Field(string key) => fields.Get(key) is { IsText: true } t ? t.AsString() : null;
        var scope = Field("scope");
        if (scope is not ("repo" or "role"))
        {
            reason = $"scope is {scope ?? "missing"}; a lesson file is repo or role";
            return null;
        }

        var role = Field("role");
        if (scope == "role" && role is null)
        {
            reason = "scope role needs a role";
            return null;
        }

        var head = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n').Skip(end).Select(l => l.TrimEnd('\r')).TakeWhile(l => l.Trim().Length > 0))
        {
            if (line.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
            {
                head.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
            }
        }

        if (Required.FirstOrDefault(k => head.GetValueOrDefault(k) is not { Length: > 0 }) is { } missing)
        {
            reason = $"the {missing} line is missing or empty";
            return null;
        }

        string? Head(string key) => head.GetValueOrDefault(key) is { Length: > 0 } v ? v : null;
        IReadOnlyList<string> paths = Field("paths") is { } list ? [.. list.Split(',').Select(p => p.Trim()).Where(p => !Lessons.BadPath(p))] : [];
        return new LessonRow(0, scope, null, role, paths, Head("Happened"), head["Lesson"], head["When"], head["Pointer"], Field("until"), Field("by") ?? "unknown",
            Field("state") == "retired" ? "retired" : "open", Field("retired_by"), Head("Retired"), ms, ms, Field("promoted_by"), null, file);
    }
}

/// <summary>ah2-1449: one recorded delivery of a lesson: the request whose <c>msg show</c> footer first printed it, its progress team and checklist item, and when.</summary>
internal sealed record LessonDelivery(string Request, string? Team, string? Item, long ShownMs);

/// <summary>ah2-1449: a lesson's recorded deliveries, oldest first.</summary>
internal sealed record LessonStats(IReadOnlyList<LessonDelivery> Deliveries)
{
    public static LessonStats None { get; } = new([]);

    public int Shown => Deliveries.Count;

    public long? LastShownMs => Deliveries.Count == 0 ? null : Deliveries.Max(d => d.ShownMs);
}

/// <summary>What <c>ah lessons propose</c> asks the daemon to write.</summary>
internal sealed record LessonAsk(string Dir, string? Team, string? Role, IReadOnlyList<string> Paths, string? Happened, string Lesson, string Applies, string Pointer, string? UntilItem = null);

/// <summary>The lessons table: lower-authority notes, apart from the rules (adr-30). Guidance, never a gate.</summary>
internal static class Lessons
{
    public const int Ok = 0;
    public const int NotFound = 1;
    public const int Refused = 2;

    public const string TeamScope = "team";

    public static readonly string[] Scopes = [TeamScope, "role", "repo", "global"];

    private const string Columns = "id, scope, team, role, paths, happened, lesson, applies, pointer, until_item, \"by\", state, retired_by, retired_why, created_ms, updated_ms, promoted_by, promoted_ms, file";

    /// <summary>Why the ask is refused (D5 field caps; the role must be one <paramref name="roles"/> holds), or null when it may be written.</summary>
    internal static string? BadInput(LessonAsk ask, IReadOnlyCollection<string> roles)
    {
        foreach (var (name, value, cap, required) in new[]
        {
            ("--lesson", ask.Lesson, 200, true), ("--when", ask.Applies, 120, true), ("--happened", ask.Happened, 200, false), ("--pointer", ask.Pointer, 120, true),
        })
        {
            if (value is null ? required : value.Trim().Length == 0)
            {
                return $"{name} must not be empty";
            }

            if (value is not null && value.Length > cap)
            {
                return $"{name} is {value.Length} characters; at most {cap}";
            }
        }

        if (ask.Paths.Count > 3)
        {
            return $"at most 3 --path prefixes; {ask.Paths.Count} given";
        }

        foreach (var path in ask.Paths)
        {
            if (BadPath(path))
            {
                return $"--path {path} must be a repo-relative prefix of at most 120 characters, with no leading / and no ..";
            }
        }

        return ask.Role is { } role && !roles.Contains(role) ? $"--role {role} is not a role the registry knows; roles: {string.Join(", ", roles)}" : null;
    }

    /// <summary>The <c>--path</c> rule: a repo-relative prefix of at most 120 characters, with no leading <c>/</c> and no <c>..</c>.</summary>
    internal static bool BadPath(string path) => path.Trim().Length == 0 || path.Length > 120 || path.StartsWith('/') || path.Split('/').Contains("..");

    /// <summary>ah2-1449/1450: a lesson's delivery-stats key: <c>L&lt;id&gt;</c> when it has a local DB row, else its file path.</summary>
    internal static string KeyOf(LessonRow row) => row.Id > 0 ? $"L{row.Id}" : row.File!;

    /// <summary>Writes a new <c>team</c>-scope lesson; the answer's row carries its id.</summary>
    internal static (int Code, string Message, LessonRow? Row) Propose(IStateDb db, LessonAsk ask, string by, DateTimeOffset now)
    {
        var ms = now.ToUnixTimeMilliseconds();
        var paths = ask.Paths.Count == 0 ? null : string.Join('\n', ask.Paths);
        long id = 0;
        var outcome = db.WriteOnce(Guid.NewGuid().ToString("N"), now.AddSeconds(10), tx =>
        {
            tx.Execute(
                "INSERT INTO lessons(hier_dir, scope, team, role, paths, happened, lesson, applies, pointer, until_item, \"by\", created_ms, updated_ms) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?12)",
                HierarchyModule.WorkDirKey(ask.Dir), TeamScope, ask.Team, ask.Role, paths, ask.Happened, ask.Lesson, ask.Applies, ask.Pointer, ask.UntilItem, by, ms);
            id = Convert.ToInt64(tx.Query("SELECT last_insert_rowid()")[0][0], System.Globalization.CultureInfo.InvariantCulture);
            return string.Empty;
        });
        if (outcome.Status != OnceStatus.Applied)
        {
            return (Refused, $"the state database did not take the write: {outcome.Message}", null);
        }

        var row = new LessonRow(id, TeamScope, ask.Team, ask.Role, ask.Paths, ask.Happened, ask.Lesson, ask.Applies, ask.Pointer, ask.UntilItem, by, "open", null, null, ms, ms);
        return (Ok, $"L{id}", row);
    }

    /// <summary>
    /// Changes a lesson of this repo (or a <c>global</c> one): <paramref name="change"/> gets the stored row and answers the code, the message and the
    /// <c>SET</c> clause with its arguments from <c>?2</c> on, or a null clause for no write.
    /// </summary>
    internal static (int Code, string Message, LessonRow? Row) Change(IStateDb db, string dir, long id, DateTimeOffset now, Func<LessonRow, (int Code, string Message, string? Set, object?[] Args)> change)
    {
        (int, string, LessonRow?) result = (NotFound, $"no lesson L{id}", null);
        var outcome = db.WriteOnce(Guid.NewGuid().ToString("N"), now.AddSeconds(10), tx =>
        {
            var found = tx.Query($"SELECT {Columns} FROM lessons WHERE id = ?1 AND (hier_dir = ?2 OR scope = 'global')", id, HierarchyModule.WorkDirKey(dir)).Select(RowOf).FirstOrDefault();
            if (found is null)
            {
                return string.Empty;
            }

            var (code, message, set, args) = change(found);
            if (set is not null)
            {
                tx.Execute($"UPDATE lessons SET {set}, updated_ms = ?{args.Length + 2} WHERE id = ?1", [id, .. args, now.ToUnixTimeMilliseconds()]);
            }

            result = (code, message, tx.Query($"SELECT {Columns} FROM lessons WHERE id = ?1", id).Select(RowOf).First());
            return string.Empty;
        });
        return outcome.Status == OnceStatus.Applied ? result : (Refused, $"the state database did not take the write: {outcome.Message}", null);
    }

    /// <summary>
    /// D6: whether the lesson's <c>until</c> item is done, read now through the registry's read-only lookup (no reconcile). A dropped, unknown or
    /// unreadable item leaves it open (Amendment 2 F3), so one bad row never hides the others.
    /// </summary>
    internal static bool UntilDone(ServiceGraph g, string ahHome, string dir, LessonRow row)
    {
        if (row.UntilItem is not { } until)
        {
            return false;
        }

        try
        {
            if (StateDbModule.OpenReader(ahHome).Reader is not { } reader)
            {
                return false;
            }

            using (reader)
            {
                return HierarchyModule.WorkResolve(reader.Query, dir, until, null).Row is { } item
                    && HierarchyModule.WorkItemOf(reader.Query, g.Hierarchy.Progress, dir, item).Plan?.State == "done";
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Amendment 2 F2: who wrote, as <c>by</c>, <c>retired_by</c> and <c>promoted_by</c> record it: the caller's <c>name@team</c> address when it has one, else its role.</summary>
    internal static string ByOf(CutoverCaller caller)
    {
        var head = caller.Detail.Split(',', ':')[0].Trim();
        return head.Split('@') is [{ Length: > 0 } name, { Length: > 0 } team] && !head.Contains(' ', StringComparison.Ordinal) && !name.Contains('/', StringComparison.Ordinal) && !team.Contains('/', StringComparison.Ordinal)
            ? head
            : caller.Name;
    }

    /// <summary>The row as readers see it: open, unless retired or its <c>until</c> item is done.</summary>
    internal static LessonRow AsRead(ServiceGraph g, string ahHome, string dir, LessonRow row) =>
        row.State == "open" && UntilDone(g, ahHome, dir, row) ? row with { State = "retired", RetiredWhy = $"{row.UntilItem} is done" } : row;

    /// <summary>Every lesson of the repo at <paramref name="dir"/>, and every <c>global</c> one from any repo, oldest first.</summary>
    internal static IReadOnlyList<LessonRow> Rows(Func<string, object?[], IReadOnlyList<object?[]>> query, string dir) =>
        [.. query($"SELECT {Columns} FROM lessons WHERE hier_dir = ?1 OR scope = 'global' ORDER BY id", [HierarchyModule.WorkDirKey(dir)]).Select(RowOf)];

    /// <summary>
    /// ah2-1449: per lesson key (<c>L&lt;id&gt;</c>), the deliveries recorded at <paramref name="dir"/>, oldest first. Advisory: no database, no
    /// <c>lesson_shown</c> table yet, or a read that fails gives no stats.
    /// </summary>
    internal static IReadOnlyDictionary<string, LessonStats> Stats(string ahHome, string dir)
    {
        try
        {
            if (StateDbModule.OpenReader(ahHome).Reader is not { } reader)
            {
                return new Dictionary<string, LessonStats>();
            }

            using (reader)
            {
                return reader.Query("SELECT lesson, request, team, item, shown_ms FROM lesson_shown WHERE hier_dir = ?1 ORDER BY shown_ms", [HierarchyModule.WorkDirKey(dir)])
                    .Select(r => (Lesson: (string)r[0]!, Delivery: new LessonDelivery((string)r[1]!, Text(r[2]), Text(r[3]), Convert.ToInt64(r[4], System.Globalization.CultureInfo.InvariantCulture))))
                    .GroupBy(d => d.Lesson, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => new LessonStats([.. g.Select(d => d.Delivery)]), StringComparer.Ordinal);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            return new Dictionary<string, LessonStats>();
        }
    }

    /// <summary>The lessons a reader sees: none when there is no database or no table yet; null with <paramref name="error"/> set when it cannot be read.</summary>
    internal static IReadOnlyList<LessonRow>? Read(string ahHome, string dir, out string? error) => Read(ahHome, dir, out error, out _);

    /// <summary>
    /// As <see cref="Read(string, string, out string?)"/>; with <c>lessons.dir</c> set (ah2-1450), the DB rows then the main tree's lesson files, and
    /// <paramref name="unreadable"/> the files that are never delivered.
    /// </summary>
    internal static IReadOnlyList<LessonRow>? Read(string ahHome, string dir, out string? error, out IReadOnlyList<UnreadableLesson> unreadable)
    {
        unreadable = [];
        var rows = ReadDb(ahHome, dir, out error);
        if (rows is null || LessonFiles.Setting(dir) is not ({ } root, { } rel))
        {
            return rows;
        }

        // B2: a DB row whose file is read here gives way to it, and the file lesson takes its id; one whose file is not here (a lane branch, a failed write) is delivered as before
        var files = LessonFiles.Read(root, rel);
        unreadable = files.Unreadable;
        var linked = rows.Where(r => r.File is not null && files.Rows.Any(f => f.File == r.File)).GroupBy(r => r.File!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return [.. rows.Where(r => r.File is null || !linked.ContainsKey(r.File)),
            .. files.Rows.Select(f => linked.GetValueOrDefault(f.File!) is { } db ? f with { Id = db.Id, PromotedMs = db.PromotedMs } : f)];
    }

    private static IReadOnlyList<LessonRow>? ReadDb(string ahHome, string dir, out string? error)
    {
        error = null;
        var opened = StateDbModule.OpenReader(ahHome);
        if (opened.Reader is not { } reader)
        {
            if (File.Exists(Path.Join(ahHome, "state", "ah.db")))
            {
                error = opened.Message;
                return null;
            }

            return [];
        }

        using (reader)
        {
            try
            {
                return Rows(reader.Query, dir);
            }
            catch (Exception e) when (e.Message.Contains("no such table: lessons", StringComparison.Ordinal))
            {
                return [];
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                error = e.Message;
                return null;
            }
        }
    }

    private static string? Text(object? value) => value as string;

    private static LessonRow RowOf(object?[] r) => new(
        Convert.ToInt64(r[0], System.Globalization.CultureInfo.InvariantCulture), (string)r[1]!, Text(r[2]), Text(r[3]),
        Text(r[4]) is { Length: > 0 } paths ? paths.Split('\n') : [], Text(r[5]), (string)r[6]!, (string)r[7]!, (string)r[8]!, Text(r[9]), (string)r[10]!, (string)r[11]!,
        Text(r[12]), Text(r[13]), Convert.ToInt64(r[14], System.Globalization.CultureInfo.InvariantCulture), Convert.ToInt64(r[15], System.Globalization.CultureInfo.InvariantCulture),
        Text(r[16]), r[17] is null ? null : Convert.ToInt64(r[17], System.Globalization.CultureInfo.InvariantCulture), Text(r[18]));

    /// <summary>A lesson as <c>--json</c> prints it; with <paramref name="stats"/>, also <c>shown</c> and <c>last_shown_ms</c> (ah2-1449).</summary>
    internal static JsonObject Json(LessonRow row, LessonStats? stats = null)
    {
        var paths = new JsonArray();
        foreach (var path in row.Paths)
        {
            paths.Add(path);
        }

        static JsonValue Or(string? s) => s is null ? JsonValue.Null : s;
        var json = new JsonObject
        {
            ["id"] = KeyOf(row),
            ["file"] = Or(row.File),
            ["scope"] = row.Scope,
            ["team"] = Or(row.Team),
            ["role"] = Or(row.Role),
            ["paths"] = paths,
            ["happened"] = Or(row.Happened),
            ["lesson"] = row.Lesson,
            ["when"] = row.Applies,
            ["pointer"] = row.Pointer,
            ["until"] = Or(row.UntilItem),
            ["by"] = row.By,
            ["state"] = row.State,
            ["retired_by"] = Or(row.RetiredBy),
            ["retired_why"] = Or(row.RetiredWhy),
            ["promoted_by"] = Or(row.PromotedBy),
            ["promoted_ms"] = row.PromotedMs is { } promoted ? promoted : JsonValue.Null,
            ["created_ms"] = row.CreatedMs,
            ["updated_ms"] = row.UpdatedMs,
        };
        if (stats is not null)
        {
            json["shown"] = stats.Shown;
            json["last_shown_ms"] = stats.LastShownMs is { } last ? last : JsonValue.Null;
        }

        return json;
    }
}

/// <summary>
/// <c>POST /v1/lessons</c>: writes a lesson in the daemon, which proves the caller from the peer process as <see cref="RulesRoute"/> does. Anyone may propose (adr-30);
/// the caller's kind is recorded as <c>by</c>. Answers <c>{code, message[, lesson]}</c>.
/// </summary>
internal sealed class LessonsRoute(ServiceGraph g, string ahHome, Func<IStateDb>? stateDb, Func<int?, CutoverCaller> callerOf, Func<DateTimeOffset> now)
{
    public const string Path = "POST /v1/lessons";

    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    private static RouteResponse Json(int status, JsonObject body) => new(status, NoHeaders, JsonText.ToUtf8(body, 0));

    private static RouteResponse Answer(int code, string message) => Json(200, new JsonObject { ["code"] = code, ["message"] = message });

    private static string? Text(JsonObject o, string key) => o.Get(key) is { IsText: true } t ? t.AsString() : null;

    public Task<RouteResponse> HandleAsync(RouteRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        JsonObject body;
        try
        {
            body = JsonText.Parse(request.Body.ToArray()) is { IsMap: true } o ? o.AsObject() : throw new JsonParseException("not an object");
        }
        catch (JsonParseException)
        {
            return Task.FromResult(Json(400, new JsonObject { ["error"] = "body must be a JSON object" }));
        }

        if (Text(body, "op") is not ("propose" or "promote" or "retire" or "shown") || Text(body, "dir") is not { Length: > 0 } dir)
        {
            return Task.FromResult(Json(400, new JsonObject { ["error"] = "op (propose, promote, retire or shown) and dir are required" }));
        }

        var op = Text(body, "op")!;
        if (op == "shown")
        {
            return Task.FromResult(Shown(body, dir));
        }

        var caller = callerOf(request.PeerPid);
        if (op != "propose" && !caller.MayChangeAuthority)
        {
            return Task.FromResult(Answer(Lessons.Refused, $"only the user or the top-level Orchestrator may {op} a lesson; the caller is a {caller.Name} ({caller.Detail}); ask your Orchestrator"));
        }

        if (stateDb is null)
        {
            return Task.FromResult(Json(503, new JsonObject { ["error"] = "the daemon has no state database" }));
        }

        var (code, message, row) = op switch
        {
            "propose" => Propose(body, dir, caller),
            "promote" => Promote(body, dir, caller),
            _ => Retire(body, dir, caller),
        };
        // deputy-parity §5.2: ah tells the chief of its deputy's promote or retire; a note that could not be sent is a warning on the reply
        if (op != "propose" && code == Lessons.Ok && DeputyActs.Tell(g, caller, dir, dir, "lessons " + op, string.Empty, message) is { } untold)
        {
            message += "\n" + untold;
        }

        var answer = new JsonObject { ["code"] = code, ["message"] = message };
        if (op != "propose")
        {
            answer["by"] = Lessons.ByOf(caller);
        }

        if (row is not null)
        {
            answer["lesson"] = Lessons.Json(row);
        }

        return Task.FromResult(Json(200, answer));
    }

    /// <summary>ah2-1449: records the lessons a <c>msg show</c> footer printed for a request, once per (lesson, request). Anyone may; no deputy note.</summary>
    private RouteResponse Shown(JsonObject body, string dir)
    {
        var lessons = body.Get("lessons") is { IsArray: true } list ? list.AsArray() : null;
        if (Text(body, "request") is not { Length: > 0 } requestId || lessons is null || lessons.Count > LessonsFooter.MaxLessons
            || !lessons.All(l => l.IsText && l.AsString() is { Length: > 1 } s && ((s[0] == 'L' && s.Skip(1).All(char.IsAsciiDigit)) || LessonFiles.IsKey(s))))
        {
            return Json(400, new JsonObject { ["error"] = $"shown needs request and lessons, at most {LessonsFooter.MaxLessons} L<n> keys" });
        }

        if (stateDb is null)
        {
            return Json(503, new JsonObject { ["error"] = "the daemon has no state database" });
        }

        var ms = now().ToUnixTimeMilliseconds();
        var inserted = 0;
        var outcome = stateDb().WriteOnce(Guid.NewGuid().ToString("N"), now().AddSeconds(10), tx =>
        {
            inserted = 0;
            foreach (var lesson in lessons)
            {
                tx.Execute(
                    "INSERT OR IGNORE INTO lesson_shown(lesson, request, hier_dir, team, item, to_role, shown_ms) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
                    lesson.AsString(), requestId, HierarchyModule.WorkDirKey(dir), Text(body, "team"), Text(body, "item"), Text(body, "to"), ms);
                inserted += Convert.ToInt32(tx.Query("SELECT changes()")[0][0], System.Globalization.CultureInfo.InvariantCulture);
            }

            return string.Empty;
        });
        return outcome.Status == OnceStatus.Applied
            ? Answer(Lessons.Ok, $"recorded {inserted}")
            : Answer(Lessons.Refused, $"the state database did not take the write: {outcome.Message}");
    }

    private (int Code, string Message, LessonRow? Row) Propose(JsonObject body, string dir, CutoverCaller caller)
    {
        if (Text(body, "team") is not { Length: > 0 } team)
        {
            return (Lessons.Refused, "the caller has no team: name one with --team <name>", null);
        }

        var paths = body.Get("paths") is { IsArray: true } list ? list.AsArray().Where(p => p.IsText).Select(p => p.AsString()).ToList() : [];
        var until = Text(body, "until");
        var ask = new LessonAsk(dir, team, Text(body, "role"), paths, Text(body, "happened"), Text(body, "lesson") ?? string.Empty, Text(body, "when") ?? string.Empty, Text(body, "pointer") ?? string.Empty, until);
        if (Lessons.BadInput(ask, RolesOf(dir)) is { } bad)
        {
            return (Lessons.Refused, bad, null);
        }

        if (until is not null && WorkVerb.Resolve(g, ahHome, dir, until, null).Row is null)
        {
            return (Lessons.NotFound, $"no work item {until}", null);
        }

        return Lessons.Propose(stateDb!(), ask, Lessons.ByOf(caller), now());
    }

    private (int Code, string Message, LessonRow? Row) Promote(JsonObject body, string dir, CutoverCaller caller)
    {
        if (Id(body) is not { } id || Text(body, "to") is not ("role" or "repo" or "global") || Text(body, "to") is not { } to)
        {
            return (Lessons.Refused, "promote needs L<n> and --to role, repo or global", null);
        }

        var role = Text(body, "role");
        if (role is not null && !RolesOf(dir).Contains(role))
        {
            return (Lessons.Refused, $"--role {role} is not a role the registry knows; roles: {string.Join(", ", RolesOf(dir))}", null);
        }

        // ah2-1450 B2: the CLI names the lesson file it will write; it is set with the scope
        var file = Text(body, "file");
        if (file is not null && !LessonFiles.IsKey(file))
        {
            return (Lessons.Refused, $"file {file} must be a repo-relative .md path of at most 200 characters", null);
        }

        return Lessons.Change(stateDb!(), dir, id, now(), row =>
        {
            var kept = role ?? row.Role;
            return to == "role" && kept is null
                ? (Lessons.Refused, $"--to role needs a role: L{id} has none; pass --role <role>", null, [])
                : file is null
                    ? (Lessons.Ok, $"L{id} is now {to}{(kept is null ? string.Empty : " for " + kept)}", "scope = ?2, role = ?3, promoted_by = ?4, promoted_ms = ?5", [to, kept, Lessons.ByOf(caller), now().ToUnixTimeMilliseconds()])
                    : (Lessons.Ok, $"L{id} is now {to}{(kept is null ? string.Empty : " for " + kept)}", "scope = ?2, role = ?3, promoted_by = ?4, promoted_ms = ?5, file = ?6", [to, kept, Lessons.ByOf(caller), now().ToUnixTimeMilliseconds(), file]);
        });
    }

    private (int Code, string Message, LessonRow? Row) Retire(JsonObject body, string dir, CutoverCaller caller)
    {
        // ah2-1450 B3: a lesson file is retired by the CLI in the caller's tree; the route authorizes it (above), names who, and (Amendment 1 F5) retires
        // the open DB row linked to that file, so deleting the file later never brings the lesson back open
        if (Id(body) is null && Text(body, "file") is { } file && Text(body, "why") is { } fileWhy && fileWhy.Trim().Length > 0)
        {
            if (!LessonFiles.IsKey(file))
            {
                return (Lessons.Refused, $"file {file} must be a repo-relative .md path of at most 200 characters", null);
            }

            var outcome = stateDb!().WriteOnce(Guid.NewGuid().ToString("N"), now().AddSeconds(10), tx =>
            {
                tx.Execute("UPDATE lessons SET state = 'retired', retired_by = ?1, retired_why = ?2, updated_ms = ?3 WHERE hier_dir = ?4 AND file = ?5 AND state = 'open'",
                    Lessons.ByOf(caller), fileWhy, now().ToUnixTimeMilliseconds(), HierarchyModule.WorkDirKey(dir), file);
                return string.Empty;
            });
            return outcome.Status == OnceStatus.Applied ? (Lessons.Ok, $"{file} is retired", null) : (Lessons.Refused, $"the state database did not take the write: {outcome.Message}", null);
        }

        if (Id(body) is not { } id || Text(body, "why") is not { } why || why.Trim().Length == 0)
        {
            return (Lessons.Refused, "retire needs L<n> and a non-empty --why", null);
        }

        return Lessons.Change(stateDb!(), dir, id, now(), row => row.State == "retired"
            ? (Lessons.Ok, $"L{id} is already retired", null, [])
            : (Lessons.Ok, $"L{id} is retired", "state = 'retired', retired_by = ?2, retired_why = ?3", [Lessons.ByOf(caller), why]));
    }

    private static long? Id(JsonObject body) => body.Get("id") is { IsNumber: true } n ? (long)n.AsNumber() : null;

    private IReadOnlyCollection<string> RolesOf(string dir)
    {
        try
        {
            return [.. g.Config.RegistryRoles(g.Config.ResolveConfig(dir))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonParseException)
        {
            return [.. Ah.Config.ConfigModule.BuiltinRoles];
        }
    }
}
