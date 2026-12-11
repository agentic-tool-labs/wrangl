using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Hierarchy.StateCalls;

namespace Ah.Commands;

/// <summary>
/// <c>duty on &lt;member&gt;|off</c>: the team's owner puts a Deputy-Chief member on duty, or takes it off. Only <c>duty</c> is written;
/// the <c>orchestrator</c> record stays the chief's. While the deputy's row is live it owns the team too and holds
/// <c>orchestrator@T</c>, and the chief holds <c>chief@T</c>; both sessions' mailbox registrations are rewritten here so the boxes
/// move at once. A lane team has no deputy. <c>off</c> with no deputy on duty changes nothing.
/// </summary>
internal static class DutyVerb
{
    private static readonly string[] Flags = ["team", "cwd", "orchestrator-pid", "cause"];

    [Verb("roster:duty")]
    internal static int Duty(string[] rest, TextWriter stdout, TextWriter stderr) =>
        RosterCli.Execute(rest, stdout, stderr, Run);

    private static int Run(RosterContext c)
    {
        StreamSupport.RejectUnknownFlags(c, Flags, "duty");
        var args = c.Opts.Positionals;
        var on = args.Count == 2 && args[0] == "on";
        if (!on && !(args.Count == 1 && args[0] == "off"))
        {
            throw new RosterFailure("duty: usage: ah roster duty on <member> | ah roster duty off");
        }

        var team = c.Services.Roster.ReadTeamRecord(c.Dir, c.TeamFile);
        if (team.IsNull)
        {
            throw new RosterFailure("duty: no team record here; nothing was changed");
        }

        if (team.Member("parent") is { IsMap: true })
        {
            const string Lane = "ah roster duty: a lane team has no deputy; its lead answers to orchestrator@<manager>; nothing was changed";
            throw c.Refuse(new JsonObject { ["refused"] = "duty-lane-team", ["message"] = Lane }, Lane);
        }

        var teamName = Path.GetFileNameWithoutExtension(c.Services.Roster.TeamPath(c.Dir, c.TeamFile));
        var previous = MemberPlanning.Text(team.Member("duty")?.Member("deputy"));
        if (!on)
        {
            if (previous is null)
            {
                c.Out(new JsonObject { ["duty"] = "off", ["changed"] = false });
                return 0;
            }

            Write(c, teamName, null);
            var offWarnings = Reregister(c, teamName, previous);
            Tell(c, teamName, previous, on: false, offWarnings);
            var off = new JsonObject { ["duty"] = "off", ["changed"] = true, ["deputy"] = previous };
            if (HandOver(c, c.ProgressPool, teamName, previous, offWarnings) is { Count: > 0 } handed)
            {
                off["handed_over"] = TeardownSupport.Strings(handed);
            }

            c.Out(WithWarnings(off, offWarnings));
            return 0;
        }

        var name = args[1];
        var row = DismissVerb.Members(team).FirstOrDefault(m => MemberPlanning.Text(m.Member("name")) == name);
        if (!row.IsMap || MemberPlanning.Text(row.Member("role")) != Ah.Config.ConfigModule.DeputyChiefRole)
        {
            var notDeputy = $"ah roster duty: {name} is not a {Ah.Config.ConfigModule.DeputyChiefRole} member of {teamName}; nothing was changed";
            throw c.Refuse(new JsonObject { ["refused"] = "duty-not-deputy", ["message"] = notDeputy }, notDeputy);
        }

        var duty = new JsonObject
        {
            ["deputy"] = name,
            ["since"] = Ah.Core.Time.Timestamps.ToIsoString(c.Services.Clock.UtcNow),
            ["cause"] = c.Opts.Text("cause") ?? "duty on",
        };
        Write(c, teamName, duty);
        var warnings = Reregister(c, teamName, name);
        Tell(c, teamName, name, on: true, warnings);
        if (previous is not null && previous != name)
        {
            warnings.AddRange(Reregister(c, teamName, previous).Where(w => !warnings.Contains(w)));
            Tell(c, teamName, previous, on: false, warnings);
        }

        c.Out(WithWarnings(new JsonObject { ["duty"] = "on", ["changed"] = true, ["deputy"] = name }, warnings));
        return 0;
    }

    /// <summary>
    /// deputy-parity §5.3: tells <paramref name="deputy"/> of its duty change with one event to its member address, the box it holds in
    /// both states, so a deputy put on or taken off duty mid-session learns which rules now apply. Duty never fails for it: a send that
    /// did not land is one entry in <paramref name="warnings"/>.
    /// </summary>
    private static void Tell(RosterContext c, string teamName, string deputy, bool on, List<string> warnings)
    {
        if (c.Services.EventMail is not { } mail)
        {
            return; // a host with no mailbox sends no event at all
        }

        var to = $"{deputy}@{teamName}";
        var text = on
            ? $"You are on duty for {teamName}: you hold orchestrator@{teamName} and the Orchestrator's rules apply (`ah rules list`). Report to chief@{teamName}."
            : $"Duty off for {teamName}: you are a member again; the member rules apply.";
        string? failed;
        try
        {
            var id = $"duty-{(on ? "on" : "off")}:{teamName}:{deputy}:{c.Services.Clock.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            var sent = mail.SendEventWithRefusals(c.Cwd, c.Dir, id, on ? "duty-on" : "duty-off", text, new JsonObject { ["team"] = teamName, ["deputy"] = deputy }, [to]);
            failed = sent.Reached.Count > 0 ? null
                : sent.Refused is [var refusal, ..] ? $"{refusal.Code}: {refusal.Message}"
                : "the event reached no box";
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            failed = e.Message;
        }

        if (failed is not null)
        {
            warnings.Add($"duty: {to} was not told that its duty is {(on ? "on" : "off")}: {failed}");
        }
    }

    private static JsonObject WithWarnings(JsonObject output, List<string> warnings)
    {
        if (warnings.Count > 0)
        {
            output["warnings"] = TeardownSupport.Strings(warnings);
        }

        return output;
    }

    /// <summary>Clears <c>duty</c> when <paramref name="member"/> is the deputy on it, before the member's row goes (dismiss). The chief's boxes move back.</summary>
    internal static void ClearFor(RosterContext c, string dir, string member, List<string> warnings)
    {
        if (MemberPlanning.Text(c.Services.Roster.ReadTeamRecord(dir, c.TeamFile).Member("duty")?.Member("deputy")) != member)
        {
            return;
        }

        var teamName = Path.GetFileNameWithoutExtension(c.Services.Roster.TeamPath(dir, c.TeamFile));
        Write(c, teamName, null, dir);
        warnings.AddRange(Reregister(c, teamName, null, dir));
        _ = HandOver(c, Ah.Hierarchy.HierarchyModule.ProgressPoolOf(c.MainDir, dir), teamName, member, warnings);
    }

    /// <summary>
    /// ah2-885: hands the deputy's open checklist items to the team's Orchestrator. It never fails the verb: a write that did not
    /// land, or progress being off, is one entry in <paramref name="warnings"/>. Returns the keys of the items moved.
    /// </summary>
    private static List<string> HandOver(RosterContext c, string pool, string teamName, string deputy, List<string> warnings)
    {
        var problems = new List<string>();
        var moved = new List<string>();
        try
        {
            moved.AddRange(Ah.Hierarchy.HierarchyModule.ChecklistHandOver(
                c.Services.Hierarchy.Progress, pool, Ah.Hierarchy.HierarchyModule.ProgressTeamOf(teamName), deputy, null,
                Ah.Hierarchy.HierarchyModule.ChecklistEventTime(c.Services.Clock.UtcNow), problems));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            problems.Add(e.Message);
        }

        if (problems.Count > 0)
        {
            warnings.Add($"duty: the checklist items of {deputy} were not all handed over: {string.Join("; ", problems)}");
        }

        return moved;
    }

    private static void Write(RosterContext c, string teamName, JsonObject? duty, string? dir = null)
    {
        c.Services.Hierarchy.StateCalls.UpdateTeam(
            dir ?? c.Dir,
            teamName,
            doc =>
            {
                if (!doc.IsMap)
                {
                    return null;
                }

                var next = doc.AsObject().Clone();
                if (duty is null)
                {
                    next.Remove("duty");
                }
                else
                {
                    next["duty"] = duty;
                }

                return TeamFileOutcome.Write(next);
            });
    }

    /// <summary>
    /// Rewrites the mailbox registrations of the chief and of <paramref name="deputy"/>'s row, so each holds the boxes the duty now
    /// gives it. The duty is already written; each holder whose registration was not rewritten comes back as a warning, since its
    /// boxes have not moved.
    /// </summary>
    private static List<string> Reregister(RosterContext c, string teamName, string? deputy, string? dir = null)
    {
        var warnings = new List<string>();
        var team = c.Services.Roster.ReadTeamRecord(dir ?? c.Dir, teamName);
        // ah2-1532: the deputy is re-registered through the registration that holds its member box. ah2-1542: with or without a session
        // and pid on its row, since the deputy's own registration is bound and refuses the unbound rewrite this process would make.
        var moved = false;
        if (deputy is not null && c.Services.Mailbox is { } mailbox)
        {
            var on = MemberPlanning.Text(team.Member("duty")?.Member("deputy")) == deputy;
            var member = $"{deputy}@{teamName}";
            // a registration that already held the box as the duty wants it counts as moved, so no false "refused" warning follows
            moved = mailbox.SetDutyBox(member, c.Services.Roster.TeamPath(dir ?? c.Dir, teamName), teamName, on) > 0
                || mailbox.LiveRegistrations().Any(r => mailbox.RegistrationBoxes(r) is var boxes && boxes.Any(b => b.Address == member)
                    && boxes.Any(b => b.Address == $"orchestrator@{teamName}") == on);
        }

        if (c.Services.Callers is not { } callers)
        {
            return warnings;
        }

        var holders = new List<(string Name, JsonValue Row)> { ("the chief", team.Member("orchestrator") ?? JsonValue.Null) };
        if (deputy is not null)
        {
            holders.Add((deputy, DismissVerb.Members(team).FirstOrDefault(m => MemberPlanning.Text(m.Member("name")) == deputy)));
        }

        foreach (var (name, holder) in holders)
        {
            if (moved && name == deputy)
            {
                continue;
            }

            if (MemberPlanning.Text(holder.Member("session_id")) is not { } session || holder.Member("pid") is not { IsNumber: true } pid)
            {
                warnings.Add($"duty: {name} has no recorded session and pid; its mailbox registration was not rewritten, so its boxes have not moved");
                continue;
            }

            var pane = MemberPlanning.Text(holder.Member("transport_id"))
                ?? MemberPlanning.Text(c.Services.Mailbox?.ReadRegistration(session)?.Get("pane_id") ?? JsonValue.Null);
            string? failed;
            try
            {
                failed = callers.Register(c.Cwd, session, (int)pid.AsNumber(), pane, teamName, false).Count == 0 ? "was refused" : null;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed = "failed: " + e.Message;
            }

            if (failed is not null)
            {
                warnings.Add($"duty: re-registering {name} (session {session}) {failed}; its boxes have not moved");
            }
        }

        return warnings;
    }
}
