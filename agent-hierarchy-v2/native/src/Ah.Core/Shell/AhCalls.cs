namespace Ah.Core.Shell;

/// <summary>The ah call a recorded command holds: its group, its verb when the grammar reads one, and whether the call is in canonical form.</summary>
/// <param name="Group">The group (<c>roster</c>, <c>msg</c>, …); for a group outside the grammar, the word after the program word.</param>
/// <param name="Verb">The verb, or null when the grammar does not read the call.</param>
/// <param name="Canonical">The command is that one call alone: an absolute <c>…/bin/ah</c>, nothing in front, chained, piped or redirected.</param>
public sealed record AhCallReading(string Group, string? Verb, bool Canonical);

/// <summary>
/// Labels the ah call in a command (lane-spawn A1.1). Pure text: no file system, no <c>PATH</c>, no environment. It proves nothing and
/// nothing may use it to allow a call.
/// </summary>
internal static class AhCalls
{
    /// <summary>A command whose program word is named <c>ah</c>: bare, absolute, or any path ending <c>/ah</c>.</summary>
    internal static bool IsAhProgram(CommandSegment segment) => segment.Program < segment.Words.Count && segment.ProgramName == "ah";

    /// <summary>The first ah call of the command, or null when it holds none or cannot be segmented.</summary>
    internal static AhCallReading? Of(string? command)
    {
        var segments = CommandSegments.Of(command, out var unreadable);
        if (unreadable)
        {
            return null;
        }

        var commands = segments.Where(static s => !s.Derived).ToList();
        if (commands.FirstOrDefault(IsAhProgram) is not { } call)
        {
            return null;
        }

        var program = call.Words[call.Program];
        var rest = call.Rest;
        // a bare `ah` is read as if absolute; PATH is never looked at
        var parsed = AhCli.Parse(string.Join(' ', [AhCli.IsAhBinary(program) ? program : "/bin/ah", .. rest.Select(CommandSegments.Quote)]));
        // A redirect stays inside its word; a heredoc is dropped from the words, so the raw text is checked for `<<` too. A quoted `<` or
        // `>` in an argument also reads non-canonical: a label, accepted.
        var canonical = commands.Count == 1 && !call.Nested && call.Program == 0 && AhCli.IsAhBinary(program)
            && !rest.Any(static w => w.Contains('<') || w.Contains('>')) && !command!.Contains("<<", StringComparison.Ordinal);
        return parsed is not null
            ? new AhCallReading(parsed.Script, parsed.Verb, canonical)
            : new AhCallReading(rest.Count > 0 ? rest[0] : string.Empty, null, canonical);
    }
}
