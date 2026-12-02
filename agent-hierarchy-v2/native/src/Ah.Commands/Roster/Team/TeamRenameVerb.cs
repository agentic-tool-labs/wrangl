using System.Globalization;
using System.Text;
using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Hierarchy.StateCalls;

namespace Ah.Commands;

/// <summary>
/// <c>rename</c>: the team's display name, <c>display_name</c> on its record (ah2-218 A1, A2). A label only: nothing resolves a team by
/// it and it need not be unique. The user and the team's Orchestrator may set it (the guard of the user's own <c>quit</c>); a member
/// may not. The core is shared with <c>POST /ui/v1/team-rename</c>.
/// </summary>
internal static class TeamRenameVerb
{
    /// <summary>The most characters (Unicode scalar values) a display name has after trimming.</summary>
    internal const int MaxChars = 60;

    private static readonly string[] Flags = ["clear", "member", "team", "cwd", "orchestrator-pid"];

    [Verb("roster:rename")]
    internal static int Rename(string[] rest, TextWriter stdout, TextWriter stderr) =>
        RosterCli.Execute(rest, stdout, stderr, Run);

    private static int Run(RosterContext c)
    {
        StreamSupport.RejectUnknownFlags(c, Flags, "rename");
        var clear = c.Opts.IsTrue("clear");
        if (clear == (c.Opts.Positionals.Count == 1) || c.Opts.Positionals.Count > 1)
        {
            throw new RosterFailure("rename: give one display name (quoted), or --clear; nothing was changed");
        }

        var input = new JsonObject
        {
            ["dir"] = c.Dir,
            ["team"] = c.TeamFile is { } t ? Path.GetFileNameWithoutExtension(c.Services.Roster.TeamPath(c.Dir, t)) : string.Empty,
            ["display_name"] = clear ? JsonValue.Null : c.Opts.Positionals[0],
            ["by"] = c.UserActs ? "user" : "orchestrator",
        };
        if (c.Opts.Has("member"))
        {
            // ah2-856: a member's display name. --member is a real name; a bare --member names no row.
            input["member"] = c.Opts.Text("member") ?? string.Empty;
        }

        var result = Apply(c.Services, input);
        if (result.Get("refused") is { IsMap: true } refused)
        {
            throw new RosterFailure($"rename: {refused.Member("detail")!.Value.AsString()}; nothing was changed");
        }

        c.Out(result);
        return 0;
    }

    /// <summary>Why <paramref name="raw"/> breaks A1, or null; <paramref name="value"/> is the trimmed text.</summary>
    internal static string? Invalid(string raw, out string value)
    {
        value = raw.Trim();
        if (value.Length == 0)
        {
            return "the display name is empty after trimming";
        }

        var count = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            count++;
            if (Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return "the display name has a control character or a line break";
            }
        }

        return count > MaxChars ? $"the display name is {count} characters; at most {MaxChars}" : null;
    }

    /// <summary>
    /// The core both callers run: <c>{dir, team, display_name, by}</c>, <c>dir</c> resolved, <c>display_name</c> null to clear. Answers
    /// <c>{ok, team, display_name, previous}</c>, or <c>{refused: {reason, detail}}</c> with <c>invalid</c>, <c>unknown-team</c> or
    /// <c>write-failed</c> and nothing written. <c>by</c> is not stored: a team close records no history beyond its marker, so a rename records none either (A5).
    /// With a <c>member</c> key the same rule and guard apply to that member's row instead (<see cref="ApplyMember"/>) and the team's own name is untouched.
    /// </summary>
    internal static JsonObject Apply(IRosterCliServices services, JsonObject input)
    {
        var dir = input.Get("dir") is { IsText: true } d ? d.AsString() : string.Empty;
        var team = input.Get("team") is { IsText: true } t ? t.AsString() : string.Empty;
        string? next = null;
        if (input.Get("display_name") is { IsText: true } raw)
        {
            if (Invalid(raw.AsString(), out var trimmed) is { } why)
            {
                return Refused("invalid", why);
            }

            next = trimmed;
        }

        var record = team.Length == 0 ? JsonValue.Null : services.Roster.ReadTeamRecord(dir, team);
        if (record.IsNull)
        {
            return Refused("unknown-team", team.Length == 0 ? "no team here; pass --team <name>" : $"no team {team}");
        }

        if (input.Get("member") is { } member)
        {
            return ApplyMember(services, dir, team, member.IsText ? member.AsString() : string.Empty, next, input.Get("by") ?? JsonValue.Null);
        }

        var previous = Of(record);
        string? read = previous;
        var written = services.Hierarchy.StateCalls.UpdateTeam(dir, team, doc =>
        {
            read = doc.IsMap ? Of(doc) : null;
            if (!doc.IsMap || read == next)
            {
                return null;
            }

            var copy = doc.AsObject().Clone();
            if (next is null)
            {
                copy.Remove("display_name");
            }
            else
            {
                copy["display_name"] = next;
            }

            return TeamFileOutcome.Write(copy);
        });
        if (!written.Result.Ok)
        {
            return Refused("write-failed", written.Result.Error ?? written.Result.ErrorCode ?? "the team record was not written");
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["team"] = team,
            ["display_name"] = next is null ? JsonValue.Null : next,
            ["previous"] = read is null ? JsonValue.Null : read,
        };
    }

    /// <summary>
    /// A member's display name (ah2-856): <c>display_name</c> on the row of <c>members[]</c> whose real name is <paramref name="member"/>,
    /// set or removed; every other key of the row and of the record stays. The member is found by its real name only, never by a display
    /// name. Answers <c>{ok, team, member, display_name, previous, by, also_named}</c>, <c>also_named</c> the real names of the other
    /// members holding the same display name; or <c>{refused}</c> with <c>not-found</c> or <c>write-failed</c> and nothing written.
    /// </summary>
    private static JsonObject ApplyMember(IRosterCliServices services, string dir, string team, string member, string? next, JsonValue by)
    {
        var found = false;
        string? read = null;
        var also = new JsonArray();
        var written = services.Hierarchy.StateCalls.UpdateTeam(dir, team, doc =>
        {
            found = false;
            read = null;
            also = new JsonArray();
            if (!doc.IsMap || doc.Member("members") is not { IsArray: true } rows)
            {
                return null;
            }

            var members = new JsonArray();
            foreach (var row in rows.AsArray())
            {
                var name = row.IsMap && row.Member("name") is { IsText: true } n ? n.AsString() : null;
                if (!found && name is not null && name == member)
                {
                    found = true;
                    read = Of(row);
                    var copy = row.AsObject().Clone();
                    if (next is null)
                    {
                        copy.Remove("display_name");
                    }
                    else
                    {
                        copy["display_name"] = next;
                    }

                    members.Add(JsonValue.FromObject(copy));
                    continue;
                }

                if (name is not null && next is not null && Of(row) == next)
                {
                    also.Add(name);
                }

                members.Add(row);
            }

            if (!found || read == next)
            {
                return null;
            }

            var changed = doc.AsObject().Clone();
            changed["members"] = JsonValue.FromArray(members);
            return TeamFileOutcome.Write(changed);
        });
        if (!written.Result.Ok)
        {
            return Refused("write-failed", written.Result.Error ?? written.Result.ErrorCode ?? "the team record was not written");
        }

        if (!found)
        {
            return Refused("not-found", $"no member {member} in team {team}");
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["team"] = team,
            ["member"] = member,
            ["display_name"] = next is null ? JsonValue.Null : next,
            ["previous"] = read is null ? JsonValue.Null : read,
            ["by"] = by,
            ["also_named"] = JsonValue.FromArray(also),
        };
    }

    /// <summary>
    /// The display name a member row built at spawn, create or resume takes from <paramref name="raw"/> (a flag's text, or the
    /// <c>display_name</c> of a prior row, a roster row or a snapshot row): the trimmed text when it passes <see cref="Invalid"/>, else
    /// none. A value that is there and breaks the rule is none with <paramref name="note"/> saying why: never a failure (ah2-856 §3.3).
    /// </summary>
    internal static string? Usable(JsonValue? raw, out string? note)
    {
        note = null;
        if (raw is not { IsNull: false } given)
        {
            return null;
        }

        if (!given.IsText)
        {
            note = "the display name is not text; no display name was set";
            return null;
        }

        if (Invalid(given.AsString(), out var value) is { } why)
        {
            note = $"{why}; no display name was set";
            return null;
        }

        return value;
    }

    /// <summary><paramref name="member"/> with its <c>display_name</c> made usable: trimmed, or removed with a line in <paramref name="notes"/> when it breaks the rule.</summary>
    internal static JsonObject WithUsableName(JsonObject member, List<string> notes)
    {
        if (member.Get("display_name") is not { } raw)
        {
            return member;
        }

        var copy = member.Clone();
        if (Usable(raw, out var note) is { } shown)
        {
            copy["display_name"] = shown;
        }
        else
        {
            copy.Remove("display_name");
        }

        if (note is not null)
        {
            notes.Add($"{(member.Get("name") is { IsText: true } name ? name.AsString() : "a member")}: {note}");
        }

        return copy;
    }

    /// <summary>The record's display name: a non-blank text, trimmed; else null (absent, empty, or not text).</summary>
    internal static string? Of(JsonValue record) =>
        record.Member("display_name") is { IsText: true } v && v.AsString().Trim() is { Length: > 0 } s ? s : null;

    /// <summary>A member row's display name as the CLI serves it (ah2-856 Amendment 2): <see cref="Of"/>, cut at <see cref="MaxChars"/> characters as the slices cut it; JSON null for none.</summary>
    internal static JsonValue Served(JsonValue row) =>
        Of(row) is { } shown ? string.Concat(shown.EnumerateRunes().Take(MaxChars).Select(static r => r.ToString())) : JsonValue.Null;

    private static JsonObject Refused(string reason, string detail) => new() { ["refused"] = new JsonObject { ["reason"] = reason, ["detail"] = detail } };
}
