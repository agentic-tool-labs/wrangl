using Ah.Config;
using Ah.Core.Json;
using Ah.Core.Text;
using Ah.Roster;

namespace Ah.Commands;

/// <summary>
/// <c>permissions show &lt;member&gt;</c>: the launch-only settings file the member runs with, or the reason it runs with inline settings
/// and no permission rules. It changes nothing.
/// </summary>
internal static class PermissionShow
{
    internal static int Run(RosterContext c, string member)
    {
        if (!PermissionDiagnose.IsMemberName(member))
        {
            throw new RosterFailure("permissions show: the member name must be letters, digits, '.', '_' or '-' (no path)");
        }

        var file = NodePath.Join(c.TeamHome, "launch", member + ".settings.json");
        if (c.Services.Files.Exists(file))
        {
            c.Stdout.Write(c.Services.Files.ReadText(file));
            if (IsSubOrchestrator(c, member))
            {
                c.Stdout.WriteLine(LaneRulesLine(c, NodePath.Join(c.TeamHome, "launch", member + ".meta.json")));
            }

            return 0;
        }

        c.Stdout.WriteLine($"inline (no permissions): {NoFileReason(c)}");
        return 0;
    }

    /// <summary>Whether the team names <paramref name="member"/> a sub-orchestrator; a team record that cannot be read (AM6.3) says no.</summary>
    private static bool IsSubOrchestrator(RosterContext c, string member)
    {
        try
        {
            return c.Services.Roster.ReadTeamRecord(c.Dir, c.TeamFile).Member("members") is { IsArray: true } rows
                && rows.AsArray().Any(m => m.IsMap && m.Member("name") is { IsText: true } n && n.AsString() == member
                    && m.Member("role") is { IsText: true } r && r.AsString() == "sub-orchestrator");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>ah2-1227 F2: the lane rule groups the launch recorded in the meta file, and the first cause one is missing.</summary>
    private static string LaneRulesLine(RosterContext c, string meta)
    {
        try
        {
            if (c.Services.Files.Exists(meta)
                && JsonText.Parse(c.Services.Files.ReadText(meta)).Member("lane_rules") is { IsMap: true } lane
                && lane.Member("cause") is { IsText: true } cause)
            {
                static string YesNo(JsonValue? v) => v is { IsBool: true } b && b.AsBool() ? "yes" : "no";
                var why = cause.AsString() == "none" ? "" : $" ({cause.AsString()})";
                return $"lane rules: commit {YesNo(lane.Member("commit"))}, push {YesNo(lane.Member("push"))}, rebase {YesNo(lane.Member("rebase"))}{why}";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonParseException)
        {
            // an unreadable meta file reads as one written before the field existed
        }

        return "lane rules: unknown (launched before 2.0.102)";
    }

    private static string NoFileReason(RosterContext c)
    {
        if (c.Services.Environment.Plugin?.Root is not { Length: > 0 })
        {
            return "generator unavailable";
        }

        string?[] configPaths = [c.MemberAllowProjectConfig,c.Services.Config.UserConfigPath()];
        var enabled = RosterModule.MemberAllowEnabled(c.Services.Files, configPaths);
        var consent = ConfigModule.EvaluateMemberLaunchConsent(c.Services.Files, c.ConsentAsksPath, enabled, RosterModule.MemberAllowOnAt(c.Services.Files, c.Services.Config.UserConfigPath()));
        return consent.Effective ? "no launch file for this member yet: it has not been launched or resumed yet" : consent.Reason!;
    }
}
