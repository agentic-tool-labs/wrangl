using System.Globalization;
using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Core.Mux;

namespace Ah.Commands;

/// <summary>
/// <c>term</c>: reads a member's recent terminal output, or sends it key names, through the herdr its row says it lives on
/// (<see cref="PaneMembers.HerdrOf"/>). A passthrough: it adds no check of its own beyond the adapter's.
/// </summary>
internal static class TermVerb
{
    private static readonly string[] Flags = ["lines", "key", "team", "cwd"];

    private const int DefaultLines = 40;

    [Verb("roster:term")]
    internal static int Term(string[] rest, TextWriter stdout, TextWriter stderr) =>
        RosterCli.Execute(rest, stdout, stderr, Run);

    private static int Run(RosterContext c)
    {
        foreach (var key in c.Opts.Keys)
        {
            if (!Flags.Contains(key))
            {
                throw new RosterFailure($"term: unrecognized flag --{key} (use --lines, --key, --team, or --cwd)");
            }
        }

        var name = c.Opts.Positionals.Count > 0 ? c.Opts.Positionals[0] : null;
        if (string.IsNullOrEmpty(name))
        {
            throw new RosterFailure("term: name the member — term <member name>");
        }

        var row = c.Services.Roster.TeamMemberByName(c.Dir, name, c.TeamFile);
        if (row.IsMap)
        {
            var transport = row.Member("transport") is { IsText: true } rt ? rt.AsString()
                : c.Services.Roster.ReadTeamRecord(c.Dir, c.TeamFile).Member("transport") is { IsText: true } tt ? tt.AsString()
                : null;
            // A row with a truthy source came from a herdr listing: Paste.PlacementOf places it on herdr whatever the team's transport.
            var sourced = c.Services.Panes?.Paste.PlacementOf(row, transport).Get("transport") is { IsText: true } pt && pt.AsString() == "herdr";
            if (!sourced && !HerdrFlavour.OnHerdr(row, transport))
            {
                var pane = row.Member("transport_id") is { IsText: true } p && Ah.Launch.LaunchModule.IsTmuxPaneId(p.AsString()) ? p.AsString() : "<pane>";
                c.Out(new JsonObject
                {
                    ["status"] = "not-herdr",
                    ["name"] = name,
                    ["transport"] = transport is null ? JsonValue.Null : transport,
                    ["message"] = $"{name} is on {transport ?? "none"}, not herdr: read it with `tmux capture-pane -p -t {pane}`, send a key with `tmux send-keys -t {pane} <key>`",
                });
                return 0;
            }
        }

        var herdr = PaneMembers.HerdrOf(c, name, null);
        var keys = c.RepeatedFlag("key");
        return keys.Count > 0 ? Send(c, herdr, name, row, keys) : Read(c, herdr, name);
    }

    private static int Read(RosterContext c, Ah.Launch.IHerdr herdr, string name)
    {
        var lines = int.TryParse(c.Opts.Text("lines"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : DefaultLines;
        JsonObject NotRead(string error) => new() { ["status"] = "not-read", ["name"] = name, ["flavour"] = herdr.Flavour, ["error"] = error };
        JsonObject result;
        try
        {
            var r = herdr.InvokeAllowFailure(
                ["agent", "read", name, "--source", "recent-unwrapped", "--lines", lines.ToString(CultureInfo.InvariantCulture)]);
            result = r.Ok
                ? new JsonObject { ["status"] = "read", ["name"] = name, ["flavour"] = herdr.Flavour, ["lines"] = lines, ["output"] = r.Stdout }
                : NotRead((r.Stderr.Trim().Length > 0 ? r.Stderr : r.Stdout).Trim());
        }
        catch (InvalidOperationException e)
        {
            result = NotRead(e.Message);
        }

        c.Out(result);
        return 0;
    }

    private static int Send(RosterContext c, Ah.Launch.IHerdr herdr, string name, JsonValue row, List<string> keys)
    {
        try
        {
            herdr.Invoke(["agent", "send-keys", name, .. keys]);
        }
        catch (InvalidOperationException e)
        {
            throw new RosterFailure(e.Message);
        }

        var keyArray = new JsonArray();
        foreach (var key in keys)
        {
            keyArray.Add(key);
        }

        var result = new JsonObject { ["status"] = "sent", ["name"] = name, ["flavour"] = herdr.Flavour, ["keys"] = keyArray };
        if (row.IsMap && c.Services.Config.IsPaneMember(row))
        {
            var kind = row.Member("kind") is { IsText: true } k ? k.AsString() : "pane";
            var roster = c.Services.Config.CliCommand(Ah.Config.CliTool.Roster);
            result["note"] = $"{name} is a {kind} member: keys bypass its mailbox. Brief it with `{roster} deliver`, answer its prompts with `{roster} answer`.";
        }

        c.Out(result);
        return 0;
    }
}
