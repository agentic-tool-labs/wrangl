using System.Text.RegularExpressions;
using Ah.Config;

namespace Ah.Hierarchy;

/// <summary>The wording hint for a question an agent wrote for the user (plain-questions): one helper for every verb that parks one.</summary>
public static partial class HierarchyModule
{
    /// <summary>
    /// One line for stderr when <paramref name="question"/> names an internal id outside parentheses (<c>adr-N</c> in any case, <c>qN</c>, <c>dN</c>, <c>bN</c>, or a work
    /// item, <paramref name="workPrefix"/> and <c>-N</c>): the first such id and the rule. Null when there is none. Only a hint: nothing is refused or changed.
    /// </summary>
    public static string? PlainQuestionHint(string? question, string? workPrefix)
    {
        if (string.IsNullOrEmpty(question))
        {
            return null;
        }

        // innermost pairs first, so nested parentheses go too; an unclosed one hides nothing
        var prose = question;
        for (var before = string.Empty; before != prose;)
        {
            before = prose;
            prose = Parenthesised().Replace(prose, " ");
        }

        var item = workPrefix is { Length: > 0 } ? "|" + Regex.Escape(workPrefix) + "-[0-9]+" : string.Empty;
        return Regex.Match(prose, @"(?<![\w-])(?:(?i:adr)-[0-9]+|[qdb][0-9]+" + item + @")(?![\w-])", RegexOptions.CultureInvariant) is { Success: true } id
            ? $"ah: hint — the question names {id.Value} outside parentheses. {IDirectiveText.PlainQuestionRule}"
            : null;
    }

    [GeneratedRegex(@"\([^()]*\)")]
    private static partial Regex Parenthesised();
}
