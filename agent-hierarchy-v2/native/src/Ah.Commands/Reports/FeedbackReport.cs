using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ah.Core.Json;

namespace Ah.Commands;

/// <summary>The allow-listed fields of one feedback report after capping, command reduction and scrub (spec feedback-report §2.3).</summary>
internal sealed record FeedbackFields(
    string Component, string Summary, string Command, string Happened, string Expected, string ErrorText, IReadOnlyList<string> Repro, string Workaround);

/// <summary>What code, never the caller, adds to a report (§2.3): the running version, OS family and architecture, harness, dispatch.</summary>
internal sealed record FeedbackSystem(string Version, string Os, string Harness, string Dispatch);

/// <summary>
/// The pure half of <c>ah feedback</c> (ah2-1561): the allow-list, the command reduction, the scrub, the fixed template and the
/// signature. Nothing here reads a file or runs a process; the scrub is a function of the text and the known local values only.
/// </summary>
internal static partial class FeedbackReport
{
    internal const string Repo = "agentic-tool-labs/wrangl";

    internal static readonly string[] Components = ["ah", "ahd", "plugin", "hooks", "herdr", "web", "tui", "docs", "other"];

    private static readonly string[] TextFields = ["component", "summary", "command", "happened", "expected", "error_text", "repro", "workaround"];

    private static readonly HashSet<string> Placeholders = new(StringComparer.Ordinal)
    {
        "home", "user", "email", "host", "repo", "team", "member", "branch", "secret", "redacted", "id", "ip", "url", "path", "v", "command",
    };

    /// <summary>
    /// Reads the caller's object into the allow-listed fields: unknown keys are dropped and named in <paramref name="dropped"/>, a
    /// non-string where a string belongs reads as empty, over-length text is cut with <c>…</c>, then every text field is scrubbed.
    /// A non-empty <c>component</c> outside <see cref="Components"/> reads as <c>other</c>; its scrubbed value is returned in
    /// <paramref name="unknownComponent"/> (feedback-128), otherwise null.
    /// </summary>
    internal static FeedbackFields Read(JsonObject input, FeedbackKnown known, List<string> dropped, out int scrubbed, out string? unknownComponent)
    {
        foreach (var key in input.Keys)
        {
            if (Array.IndexOf(TextFields, key) < 0)
            {
                dropped.Add(key);
            }
        }

        var count = 0;
        string Field(string key, int cap, int maxLines = 0, bool oneLine = false)
        {
            var raw = input.Get(key) is { IsText: true } t ? t.AsString() : string.Empty;
            if (oneLine)
            {
                raw = string.Join(' ', raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
            }

            // Amendment 4: scrub first, then cut, so a value cut at the cap cannot slip past a rule
            var text = Scrub(raw, known, out var n, removeFences: true);
            count += n;
            if (maxLines > 0)
            {
                var lines = text.ReplaceLineEndings("\n").Split('\n');
                if (lines.Length > maxLines)
                {
                    text = string.Join('\n', lines.Take(maxLines)) + "\n…";
                }
            }

            return Quote(Cap(text, cap));
        }

        var component = input.Get("component") is { IsText: true } c && Array.IndexOf(Components, c.AsString().Trim().ToLowerInvariant()) >= 0
            ? c.AsString().Trim().ToLowerInvariant()
            : "other";
        unknownComponent = component == "other" && input.Get("component") is { IsText: true } u && u.AsString().Trim() is { Length: > 0 } given && !given.Equals("other", StringComparison.OrdinalIgnoreCase)
            ? Scrub(given, known, out _, removeFences: true)
            : null;
        var command = Quote(Cap(Scrub(ReduceCommand(input.Get("command") is { IsText: true } cmd ? cmd.AsString() : string.Empty), known, out var commandCount, removeFences: true), 200));
        count += commandCount;
        var repro = new List<string>();
        if (input.Get("repro") is { IsArray: true } steps)
        {
            foreach (var step in steps.AsArray().Take(10))
            {
                var text = Quote(Cap(Scrub(step.IsText ? string.Join(' ', step.AsString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) : string.Empty, known, out var n, removeFences: true), 200));
                count += n;
                if (text.Trim().Length > 0)
                {
                    repro.Add(text.Trim());
                }
            }
        }

        var fields = new FeedbackFields(
            component,
            Field("summary", 100, oneLine: true),
            command,
            Field("happened", 1000),
            Field("expected", 500),
            Field("error_text", 2000, maxLines: 30),
            repro,
            Field("workaround", 500));
        scrubbed = count;
        return fields;
    }

    private static string Cap(string text, int cap) => text.Length <= cap ? text : text[..(cap - 1)] + "…";

    /// <summary>
    /// Amendments 4 and 6: an @mention or owner/repo#n reference goes in backticks, so GitHub neither notifies nor backlinks.
    /// Runs last (scrub, cap, then this), so no cut can open a backtick span.
    /// </summary>
    internal static string Quote(string text) => MentionOrReference().Replace(text, m => "`" + m.Value + "`");

    /// <summary>
    /// §2.3: keeps a leading <c>ah</c>/<c>ahd</c> (or <c>herdr</c>/<c>gh</c>/<c>git</c>), its verb words and flag names; every other
    /// token becomes <c>&lt;v&gt;</c>. Any other command is <c>&lt;command&gt;</c>.
    /// </summary>
    internal static string ReduceCommand(string command)
    {
        var tokens = command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return string.Empty;
        }

        if (tokens[0] is not ("ah" or "ahd" or "herdr" or "gh" or "git"))
        {
            return "<command>";
        }

        var output = new List<string> { tokens[0] };
        var verbs = true;
        foreach (var token in tokens.Skip(1))
        {
            // ponytail: at most two verb words (group and verb); a third word-shaped token is read as a value, so `ah msg decision park` keeps `decision` and reduces `park`
            if (verbs && output.Count <= 2 && VerbWord().IsMatch(token))
            {
                output.Add(token);
                continue;
            }

            verbs = false;
            output.Add(FlagName().IsMatch(token) ? token : "<v>");
        }

        return string.Join(' ', output);
    }

    /// <summary>
    /// §2.4: known local values first (case-insensitive, longest first, whole tokens, never inside a placeholder), then shapes; with
    /// <paramref name="removeFences"/>, caller-text code fences go too. <paramref name="count"/> is the number of replacements that
    /// changed the text, so scrubbing scrubbed text changes nothing and counts nothing.
    /// </summary>
    internal static string Scrub(string text, FeedbackKnown known, out int count, bool removeFences = false)
    {
        var n = 0;
        var result = ReplaceKnown(text, known, ref n);
        string Shape(string input, Regex regex, Func<Match, string> replacement)
        {
            return regex.Replace(input, m =>
            {
                var r = replacement(m);
                if (r != m.Value)
                {
                    n++;
                }

                return r;
            });
        }

        result = Shape(result, Email(), _ => "<email>");
        result = Shape(result, Secret(), _ => "<secret>");
        result = Shape(result, Uuid(), _ => "<id>");
        result = Shape(result, LongRun(), _ => "<redacted>");
        result = Shape(result, Ip(), _ => "<ip>");
        result = Shape(result, Url(), m => WranglUrl().IsMatch(m.Value) ? m.Value : "<url>");
        result = Shape(result, AbsolutePath(), m => PathPlaceholder(m.Value));
        if (removeFences)
        {
            result = result.Replace("```", string.Empty, StringComparison.Ordinal);
        }

        count = n;
        return result;
    }

    private static string ReplaceKnown(string text, FeedbackKnown known, ref int count)
    {
        var values = known.Values;
        if (values.Count == 0)
        {
            return text;
        }

        var output = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '<' && text.IndexOf('>', i + 1) is > 0 and var close && Placeholders.Contains(text[(i + 1)..close]))
            {
                output.Append(text, i, close - i + 1);
                i = close + 1;
                continue;
            }

            var hit = false;
            foreach (var (value, placeholder, wholeToken) in values)
            {
                // Amendment 2: team, member, branch and repo names match a whole token only, so `main` never rewrites `domain` (any
                // non-alphanumeric character bounds a token); home, user, email, host and paths stay substring matches
                if (value.Length <= text.Length - i && string.Compare(text, i, value, 0, value.Length, StringComparison.OrdinalIgnoreCase) == 0
                    && (!wholeToken
                        || ((i == 0 || !char.IsLetterOrDigit(text[i - 1]) || !char.IsLetterOrDigit(value[0]))
                            && (i + value.Length == text.Length || !char.IsLetterOrDigit(text[i + value.Length]) || !char.IsLetterOrDigit(value[^1])))))
                {
                    output.Append(placeholder);
                    i += value.Length;
                    count++;
                    hit = true;
                    break;
                }
            }

            if (!hit)
            {
                output.Append(text[i]);
                i++;
            }
        }

        return output.ToString();
    }

    /// <summary>A path under a home whose rest is Wrangl's own layout keeps that rest under <c>~/</c>; any other absolute path is <c>&lt;path&gt;</c>.</summary>
    private static string PathPlaceholder(string path)
    {
        var rest = HomePrefix().Match(path) is { Success: true } home ? path[home.Length..] : null;
        return rest is not null && !rest.Split('/').Contains("..") && (rest.StartsWith(".claude/ah2/", StringComparison.Ordinal) || rest == ".claude/ah2" || rest.StartsWith(".claude/plugins/cache/wrangl/", StringComparison.Ordinal))
            ? "~/" + rest
            : "<path>";
    }

    /// <summary>The title prefix every report carries; never scrubbed (Amendment 6).</summary>
    internal const string TitlePrefix = "[feedback] ";

    private const string Footer = "Filed by the Wrangl Orchestrator's feedback report (`ah feedback`), fields allow-listed and scrubbed on the reporter's machine. Signature: ";

    private static readonly string[] Headings = ["What was run", "What happened", "Expected", "Error text", "Repro", "Workaround used"];

    /// <summary>
    /// Amendment 6: a line of <see cref="Render"/>'s own template, never re-scrubbed. Header and footer only in their rendered shape
    /// (code-supplied words and a <c>wf-</c> signature), so an edit cannot hide caller text in them.
    /// </summary>
    internal static bool IsTemplateLine(string line) =>
        line is "---" or "```text" or "```" || Headings.Any(h => line == "### " + h) || HeaderShape().IsMatch(line)
        || (line.StartsWith(Footer, StringComparison.Ordinal) && FooterSignature().IsMatch(line[Footer.Length..]));

    [GeneratedRegex(@"^\*\*Component:\*\* [a-z]+   \*\*Wrangl:\*\* [\w.+-]+   \*\*OS:\*\* \w+ \w+   \*\*Harness:\*\* [\w-]+ \([\w-]+\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderShape();

    [GeneratedRegex(@"^wf-[0-9a-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FooterSignature();

    /// <summary>§2.5: the title and body the fixed template renders from the fields and the system values.</summary>
    internal static (string Title, string Body) Render(FeedbackFields f, FeedbackSystem s, string signature)
    {
        var body = new StringBuilder();
        body.Append("**Component:** ").Append(f.Component).Append("   **Wrangl:** ").Append(s.Version).Append("   **OS:** ").Append(s.Os)
            .Append("   **Harness:** ").Append(s.Harness).Append(" (").Append(s.Dispatch).Append(")\n");
        void Section(string heading, string text)
        {
            if (text.Trim().Length > 0)
            {
                body.Append("\n### ").Append(heading).Append('\n').Append(text.Trim()).Append('\n');
            }
        }

        Section("What was run", f.Command.Length > 0 ? "`" + f.Command + "`" : string.Empty);
        Section("What happened", f.Happened);
        Section("Expected", f.Expected);
        Section("Error text", f.ErrorText.Trim().Length > 0 ? "```text\n" + f.ErrorText.Trim() + "\n```" : string.Empty);
        Section("Repro", string.Join('\n', f.Repro.Select((step, k) => $"{k + 1}. {step}")));
        Section("Workaround used", f.Workaround);
        body.Append("\n---\n").Append(Footer).Append(signature).Append('\n');
        return ($"{TitlePrefix}{f.Component}: {f.Summary}", body.ToString());
    }

    /// <summary>§2.6: <c>wf-</c> and 12 hex of SHA-256 over component, reduced command and the normalised first line.</summary>
    internal static string Signature(FeedbackFields f)
    {
        var first = f.ErrorText.ReplaceLineEndings("\n").Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? f.Summary;
        var normalised = Whitespace().Replace(Digits().Replace(first.ToLowerInvariant(), "0"), " ").Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(f.Component + "\n" + f.Command + "\n" + normalised));
        return "wf-" + Convert.ToHexStringLower(hash)[..12];
    }

    [GeneratedRegex(@"^[a-z][a-z-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex VerbWord();

    [GeneratedRegex(@"^--[a-z][a-z-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex FlagName();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9_]+|github_pat_[A-Za-z0-9_]+|sk-[A-Za-z0-9_-]+|xox[abprs]-[A-Za-z0-9-]+|AKIA[0-9A-Z]{16})|\b(?i:bearer)\s+\S+|\b(?i:authorization):\s*(?i:token)\s+\S+", RegexOptions.CultureInvariant)]
    private static partial Regex Secret();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Uuid();

    [GeneratedRegex(@"[A-Za-z0-9_-]{32,}", RegexOptions.CultureInvariant)]
    private static partial Regex LongRun();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b|(?<![\w:])(?:[0-9A-Fa-f]{1,4}:){3,7}[0-9A-Fa-f]{1,4}(?![\w:])|(?<![\w:])(?:[0-9A-Fa-f]{1,4}:)+:(?:[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4})*)?(?![\w:])", RegexOptions.CultureInvariant)]
    private static partial Regex Ip();

    [GeneratedRegex(@"\b[A-Za-z][A-Za-z0-9+.-]*://[^\s<>()'""`]+", RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex(@"^https?://(?:www\.)?github\.com/agentic-tool-labs/wrangl(?:[/?#][^\s]*)?\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WranglUrl();

    // <home> and <repo> are layer-1 placeholders a path can start with once its root was replaced
    [GeneratedRegex(@"(?:<home>(?=/)|<repo>(?=/)|~(?=/)|(?<![\w.~-])/(?:Users|home|private|tmp|var)(?=/)|\b[A-Za-z]:\\)[^\s`'""()\[\]{}<>,;]*", RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"^(?:<home>/|~/|/(?:Users|home)/[^/]+/)", RegexOptions.CultureInvariant)]
    private static partial Regex HomePrefix();

    // not right after a backtick or a word character, so text already quoted (a re-scrub) is left alone
    [GeneratedRegex(@"(?<![\w`@])@[A-Za-z0-9][A-Za-z0-9-]*(?:/[A-Za-z0-9][A-Za-z0-9._-]*)?|(?<![\w`/.-])[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9._-]+#\d+\b", RegexOptions.CultureInvariant)]
    private static partial Regex MentionOrReference();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}

/// <summary>§2.4 layer 1: the known local values and their placeholders, longest first; values shorter than 3 characters are left out.</summary>
internal sealed class FeedbackKnown
{
    private readonly Dictionary<string, (string Placeholder, bool WholeToken)> _byValue = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<(string Value, string Placeholder, bool WholeToken)> Values =>
        [.. _byValue.OrderByDescending(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value.Placeholder, p.Value.WholeToken))];

    /// <summary>
    /// Adds <paramref name="value"/> (trimmed, any trailing slash dropped) unless it is too short or already known under an earlier placeholder.
    /// <paramref name="wholeToken"/>: a name (team, member, branch, repo) that matches only as a whole token.
    /// </summary>
    internal void Add(string? value, string placeholder, bool wholeToken = false)
    {
        var v = value?.Trim().TrimEnd('/');
        if (v is { Length: >= 3 })
        {
            _byValue.TryAdd(v, (placeholder, wholeToken));
        }
    }
}
