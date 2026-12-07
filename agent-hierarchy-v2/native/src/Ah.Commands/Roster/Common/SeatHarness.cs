using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Core.Time;

namespace Ah.Commands;

/// <summary>
/// The seat harness (orch-seat A4.2): the harness name a non-Claude seat's check-in recorded on its roster row. The one place
/// the row's <c>harness</c> key is interpreted.
/// </summary>
internal static class SeatHarness
{
    /// <summary>The first row of the latest-roster list, in list order, whose pid is <paramref name="pid"/>; null when none.</summary>
    internal static JsonValue? RowOfPid(JsonArray rows, double pid)
    {
        foreach (var row in rows)
        {
            if (row.Member("pid") is { IsNumber: true } p && p.AsNumber() == pid)
            {
                return row;
            }
        }

        return null;
    }

    /// <summary>
    /// The seat harness of <paramref name="pid"/> in a latest-roster list: of every row with that pid, the one whose start is the
    /// pid's now (a reused pid number leaves older rows with another start); null when none has one.
    /// </summary>
    internal static string? Of(JsonArray rows, int pid, IProcessTable table) =>
        rows.Where(r => r.Member("pid") is { IsNumber: true } p && p.AsNumber() == pid)
            .Select(r => OfRow(r, pid, table))
            .FirstOrDefault(h => h is not null);

    /// <summary>
    /// The row's <c>harness</c> when it is non-empty and not <c>claude</c> or <c>claude-mod</c> (A5.2), and the row's
    /// <c>pid_start</c> is the start time <paramref name="pid"/> has now; else null (an unreadable or different start is none).
    /// </summary>
    internal static string? OfRow(JsonValue row, int pid, IProcessTable table) =>
        row.Member("harness") is { IsText: true } h && h.AsString() is { Length: > 0 } name && name is not ("claude" or "claude-mod")
        && SameStart(row, pid, table)
            ? name
            : null;

    /// <summary>The first row with <paramref name="pid"/> whose <c>pid_start</c> is the start time the pid has now (a true refresh, A5.1); null when none.</summary>
    internal static JsonValue? SameStartRowOfPid(JsonArray rows, int pid, IProcessTable table)
    {
        foreach (var row in rows)
        {
            if (row.Member("pid") is { IsNumber: true } p && p.AsNumber() == pid && SameStart(row, pid, table))
            {
                return row;
            }
        }

        return null;
    }

    private static bool SameStart(JsonValue row, int pid, IProcessTable table) =>
        row.Member("pid_start") is { IsText: true } start && ProcessStart.Compare(table, pid, start.AsString()) == StartMatch.Same;
}
