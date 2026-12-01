using System.Text.RegularExpressions;
using Ah.Abstractions;
using Ah.Core.Shell;
using Ah.Core.Text;
using Ah.Hooks.Plumbing;

namespace Ah.Hooks.Gates;

/// <summary>
/// The allow hook for the ah CLIs. Every ah operation is a Bash call to one of the plugin's own scripts, and without this
/// hook each would raise a permission prompt. It grants prompt-free execution of exactly those scripts, with arguments in
/// the <see cref="AhCli"/> grammar. A partial or uncertain parse prints nothing, which leaves the user's ordinary permission
/// flow untouched. Close commands are left to their own gate. It never denies an ah call (ah-simplify S2).
/// </summary>
[HookIdentity(HookIdentityKind.Grants)]
internal static partial class AhCliGate
{
    public static HookOutcome Run(GateContext c)
    {
        if (c.ToolName() != "Bash")
        {
            return HookEmit.Silent;
        }

        var s = c.Services;
        if (c.Command() is not { } command)
        {
            return HookEmit.Silent;
        }

        // lane-spawn R1: a bare `ah` or `~/…` first word is resolved as the shell would before the grammar reads it.
        var parsed = AhCli.Parse(TolerantAhCall.WithResolvedCliWord(s, command));
        if (parsed is null)
        {
            return AhOnlyCompound(c, command) ?? HookEmit.Silent;
        }

        if (AhCli.IsCloseCommand(parsed) || !AhCliRoot.ScriptUnderRoot(parsed.ScriptPath, s.Environment.Plugin?.Root, s.Files))
        {
            return HookEmit.Silent;
        }

        Record(c, parsed, null);
        return HookEmit.Decision("allow", $"ah: plugin-shipped CLI — {CallName(parsed)}");
    }

    private static string CallName(AhCommand parsed) =>
        $"{NativeName(parsed.Script)} {(string.IsNullOrEmpty(parsed.Verb) ? "(no verb)" : parsed.Verb)}";

    /// <summary>The two dispatch records an allowed call writes; a failure is logged, never a block.</summary>
    private static void Record(GateContext c, AhCommand parsed, string? baseCwd)
    {
        try
        {
            RecordDeliver(c, parsed, baseCwd);
            RecordMsgSend(c, parsed, baseCwd);
        }
        catch (Exception e)
        {
            c.LogError(e);
        }
    }

    [GeneratedRegex(@"(^|[\s;&|/])ah(\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex AhWordCandidate();

    private static readonly string[] GrepFlags = ["i", "v", "n", "c", "E", "F", "o", "w", "x"];

    /// <summary>
    /// lane-spawn R2: a command that is not one call is allowed when it is only ah calls (each one this unit would allow alone), joined
    /// by <c>;</c>, <c>&amp;&amp;</c>, <c>||</c> or newlines, optionally after one leading <c>cd &lt;dir&gt;</c>, with at most one stdin
    /// filter piped from each call. Null (silent) otherwise; nothing is denied, rewritten or stripped.
    /// </summary>
    private static HookOutcome? AhOnlyCompound(GateContext c, string command)
    {
        if (command.Length > 4096 || !AhWordCandidate().IsMatch(command))
        {
            return null;
        }

        var s = c.Services;
        var segments = Ah.Core.CoreModule.ShellCommandsChecked(command, out var unreadable);
        if (unreadable || TokenizerGaveUp(command) || CompoundAllowGate.RawTextRefused(command, out _)
            || CompoundAllowGate.Gaps(command, segments) is not { } gaps || segments.Count == 0)
        {
            return null;
        }

        string? cdTarget = null;
        var calls = new List<AhCommand>();
        var afterCall = false;
        var filtered = false;
        for (var k = 0; k < segments.Count; k++)
        {
            var g = segments[k];
            if (!PlainSegment(g))
            {
                return null;
            }

            var args = CompoundAllowGate.ArgsOf(g);
            if (g.ProgramName == "cd")
            {
                if (k != 0 || segments.Count < 2 || gaps[1] is not (CompoundAllowGate.Sep.And or CompoundAllowGate.Sep.Seq)
                    || args.Count != 1 || !(args[0].StartsWith('/') || args[0].StartsWith("./", StringComparison.Ordinal) || args[0].StartsWith("../", StringComparison.Ordinal)))
                {
                    return null;
                }

                cdTarget = args[0].StartsWith('/') ? args[0] : c.Input.Text("cwd") is { Length: > 0 } hookCwd ? Path.GetFullPath(Path.Combine(hookCwd, args[0])) : null;
                continue;
            }

            if (k > 0 && gaps[k] == CompoundAllowGate.Sep.Pipe)
            {
                // A stdin filter, only directly after an ah call, at most one per call.
                if (!afterCall || !StdinFilter(g, args))
                {
                    return null;
                }

                afterCall = false;
                filtered = true;
                continue;
            }

            if (TolerantAhCall.Parse(s, command, g, out _) is not { } call || AhCli.IsCloseCommand(call)
                || !AhCliRoot.ScriptUnderRoot(call.ScriptPath, s.Environment.Plugin?.Root, s.Files))
            {
                return null;
            }

            calls.Add(call);
            afterCall = true;
        }

        // A filter program is a bare name the shell finds on PATH: an empty or relative entry could find one in the cd directory.
        if (calls.Count == 0 || (filtered && (s.Environment.GetVariable("PATH") ?? string.Empty).Split(':').Any(d => !d.StartsWith('/'))))
        {
            return null;
        }

        foreach (var call in calls)
        {
            Record(c, call, cdTarget);
        }

        return HookEmit.Decision("allow", $"ah: plugin-shipped CLI — {string.Join(", ", calls.Select(CallName))}");
    }

    /// <summary>
    /// lane-spawn slice 2: the first ah call of a command (read as R2 reads one), as its native verb and its canonical form: the configured
    /// absolute ah path, the call's words, and <c>--cwd</c> (its own, else a leading absolute <c>cd</c> target, else <paramref name="fallbackCwd"/>).
    /// Null when no segment is an ah call. Text only; nothing is judged from it.
    /// </summary>
    internal static (string Verb, string Line)? CanonicalCall(GateContext c, string command, string fallbackCwd)
    {
        var s = c.Services;
        var segments = Ah.Core.CoreModule.ShellCommandsChecked(command, out var unreadable);
        if (unreadable)
        {
            return null;
        }

        string? cd = null;
        for (var k = 0; k < segments.Count; k++)
        {
            var g = segments[k];
            if (k == 0 && g.ProgramName == "cd" && CompoundAllowGate.ArgsOf(g) is [var dir] && dir.StartsWith('/'))
            {
                cd = dir;
                continue;
            }

            if (TolerantAhCall.Parse(s, command, g, out var line) is not { } call)
            {
                continue;
            }

            var native = NativeName(call.Script);
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            if (call.ScriptPath != (space < 0 ? line : line[..space]))
            {
                continue; // the node form: its script path is not the program word
            }

            var text = s.Config.AhCommandPath(native == "ahd" ? "ahd" : "ah") + (space < 0 ? string.Empty : line[space..]);
            if (native != "ahd" && !call.HasFlag("cwd"))
            {
                text += " --cwd " + Ah.Core.CoreModule.QuoteShellWord(cd ?? fallbackCwd);
            }

            return (CallName(call), text);
        }

        return null;
    }

    private static bool PlainSegment(CommandSegment g) =>
        !g.Nested && !g.Derived && g.Reliable && g.Wrappers.Count == 0 && g.Assigned.Count == 0 && g.Program < g.Words.Count;

    /// <summary>
    /// <c>head</c>/<c>tail</c> with only a line count, <c>wc</c> with only <c>-l</c>/<c>-w</c>/<c>-c</c>, or <c>grep</c> with flags only from
    /// <c>-i -v -n -c -E -F -o -w -x</c> and then exactly one pattern: no other argument, so no file operand.
    /// </summary>
    private static bool StdinFilter(CommandSegment g, List<string> args)
    {
        if (g.Words[g.Program] != g.ProgramName)
        {
            return false;
        }

        static bool Count(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);
        return g.ProgramName switch
        {
            "head" or "tail" => args switch
            {
                [var a] => (a.StartsWith('-') && Count(a[1..])) || (a.StartsWith("-n", StringComparison.Ordinal) && Count(a[2..])),
                ["-n", var n] => Count(n),
                _ => false,
            },
            "wc" => args.Count > 0 && args.All(a => a is "-l" or "-w" or "-c"),
            // The pattern word is quote-removed, so an expanding character in it may have been unquoted: the shell would turn it into file operands.
            "grep" => args.Count > 0 && !args[^1].StartsWith('-') && args[^1].IndexOfAny(['*', '?', '[', '{', '~']) < 0
                && args.Take(args.Count - 1).All(a => a.Length > 1 && a[0] == '-' && a[1..].All(f => GrepFlags.Contains(f.ToString()))),
            _ => false,
        };
    }

    /// <summary>The command a role runs for a parsed script, in the native form the allow reason names.</summary>
    private static string NativeName(string script) => script switch
    {
        "roster" => "ah roster",
        "msg" => "ah msg",
        "rules" => "ah rules",
        _ => "ahd",
    };

    /// <summary>The unit never denies, so nothing it emits stays hard.</summary>
    internal static bool StaysHard(GateContext c) => false;

    [GeneratedRegex("[;&|\\r\\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentBreak();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*=", RegexOptions.CultureInvariant)]
    private static partial Regex AssignmentAtStart();

    /// <summary>
    /// Whether any segment of the command (split at <c>;</c>, <c>&amp;</c>, <c>|</c> and newlines, after any opening <c>(</c>, brace, backtick
    /// or <c>$(</c>) starts with a variable assignment, whatever its value.
    /// </summary>
    internal static bool HasAssignmentSegment(string command)
    {
        foreach (var segment in SegmentBreak().Split(command))
        {
            var word = segment.TrimStart(' ', '\t', '(', '{', '`');
            if (word.StartsWith("$(", StringComparison.Ordinal))
            {
                word = word[2..].TrimStart(' ', '\t', '(', '{', '`');
            }

            if (AssignmentAtStart().IsMatch(word))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the command has more commands than the tokenizer's budget, or an assignment whose value it cannot read reliably: its segments are then not trusted.</summary>
    internal static bool TokenizerGaveUp(string? command)
    {
        if (command is null)
        {
            return false;
        }

        var segments = Ah.Core.CoreModule.ShellCommandsChecked(command, out var unreadable);
        return unreadable || ExpandingAssignment(command)
            || segments.Any(seg => seg.ProgramName.StartsWith('$'))
            || (command.Contains("<<", StringComparison.Ordinal) && segments.Any(seg => seg.Words.Any(w => NodePath.Basename(w) is "sh" or "bash" or "zsh" or "dash" or "ksh" or "mksh" or "csh" or "tcsh" or "fish")));
    }

    /// <summary>An assignment prefix whose value holds a substitution or expansion: the tokenizer splits such a value at its inner spaces and misplaces the program word.</summary>
    private static bool ExpandingAssignment(string command) =>
        HasAssignmentSegment(command) && (command.Contains("${", StringComparison.Ordinal) || command.Contains("$(", StringComparison.Ordinal) || command.Contains('`', StringComparison.Ordinal));

    /// <summary>
    /// An <c>ah roster deliver &lt;name&gt; --req &lt;path&gt;</c> that is not <c>--wait-only</c> sends a brief to a pane member:
    /// record it as this session's dispatch, the same row a SendMessage dispatch gets, so the Orchestrator's Stop-hook
    /// check-ins cover pane work. Written before the command runs.
    /// </summary>
    private static void RecordDeliver(GateContext c, AhCommand parsed, string? baseCwd)
    {
        var s = c.Services;
        if (s.Config.IsSubagent(c.Input) || parsed.Script != "roster" || parsed.Verb != "deliver")
        {
            return;
        }

        if (parsed.FlagText("req") is not { } req || parsed.FlagIsTrue("wait-only"))
        {
            return;
        }

        var sessionId = c.Input.Text("session_id") ?? string.Empty;
        var path = ResolvedPath(c, parsed, req, baseCwd);
        var meta = s.Hierarchy.Core.ParseMsgFilename(path);
        if (sessionId.Length > 0 && meta is { Type: "request" })
        {
            s.Hierarchy.Peers.AppendDispatchRecord(sessionId, meta.Id, meta.To, path);
        }
    }

    /// <summary>
    /// An <c>ah msg send &lt;address&gt; --ref &lt;request&gt;</c> mails a brief: record it as this session's dispatch, the row a
    /// SendMessage dispatch gets, with the request's path and the address. Only a send that names an existing request file records;
    /// a bare id resolves with the verb's <c>--pool</c>, <c>--to</c> and <c>--kind</c>. Written before the command runs, so a send that then fails still leaves the row.
    /// </summary>
    private static void RecordMsgSend(GateContext c, AhCommand parsed, string? baseCwd)
    {
        var s = c.Services;
        if (s.Config.IsSubagent(c.Input) || parsed.Script != "msg" || parsed.Verb != "send")
        {
            return;
        }

        var reference = parsed.FlagText("ref");
        var recipient = parsed.Positional.Count == 0 ? null : parsed.Positional[0];
        if (string.IsNullOrEmpty(reference) || string.IsNullOrEmpty(recipient))
        {
            return;
        }

        var sessionId = c.Input.Text("session_id") ?? string.Empty;

        // ah2-296: a bare id resolves as `msg send` resolves it (MsgCommand.Mail), so `--ref <id>` records its dispatch too;
        // a report's `--ref` names a response, which records nothing
        var pool = parsed.FlagText("pool") is { Length: > 0 } p ? ResolvedPath(c, parsed, p, baseCwd) : null;
        var path = !reference.Contains('/') && s.Hierarchy.Messages.IsMessageId(reference)
            ? s.Hierarchy.Core.ResolveMsgId(reference, parsed.FlagText("kind") == "report" ? "response" : "request",
                s.Config.HierarchyDir(parsed.FlagText("cwd") ?? baseCwd ?? c.Cwd()), pool, parsed.FlagText("to")).Key
            : ResolvedPath(c, parsed, reference, baseCwd);
        var meta = path is null ? null : s.Hierarchy.Core.ParseMsgFilename(path);
        if (sessionId.Length > 0 && path is not null && meta is { Type: "request" } && s.Hierarchy.Core.MsgExists(path))
        {
            s.Hierarchy.Peers.AppendDispatchRecord(sessionId, meta.Id, meta.To, path, s.Hierarchy.Peers.StripRef(recipient));
        }
    }

    /// <summary>A path the command names, made absolute against the command's <c>--cwd</c>, else <paramref name="baseCwd"/> (a compound's leading <c>cd</c>), else the hook input's cwd.</summary>
    internal static string ResolvedPath(GateContext c, AhCommand parsed, string path, string? baseCwd = null)
    {
        if (Path.IsPathRooted(path))
        {
            return path;
        }

        var cwd = parsed.FlagText("cwd") ?? baseCwd ?? c.Input.Text("cwd");
        return string.IsNullOrEmpty(cwd) ? path : Path.GetFullPath(Path.Combine(cwd, path));
    }
}
