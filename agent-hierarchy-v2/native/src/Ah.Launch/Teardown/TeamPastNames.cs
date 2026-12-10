using Ah.Core.Json;

namespace Ah.Launch;

/// <summary>
/// The <c>past_names</c> list of a team record: every member name that has left its rows, so spawn-ad-hoc never derives one of
/// them again for the life of the record (ah2-1512).
/// </summary>
internal static class TeamPastNames
{
    /// <summary>Adds to <paramref name="written"/>'s <c>past_names</c> each row name of <paramref name="before"/> that its <c>members</c> no longer holds.</summary>
    internal static void Keep(JsonValue before, JsonObject written)
    {
        var kept = written.Get("members") is { IsArray: true } now
            ? now.AsArray().Select(static m => m.Member("name")).Where(static n => n is { IsText: true }).Select(static n => n!.Value.AsString()).ToHashSet(StringComparer.Ordinal)
            : [];
        var past = new JsonArray();
        if (before.Member("past_names") is { IsArray: true } had)
        {
            past.AddRange(had.AsArray());
        }

        var added = false;
        foreach (var row in before.Member("members") is { IsArray: true } rows ? rows.AsArray() : [])
        {
            if (row.Member("name") is { IsText: true } name && !kept.Contains(name.AsString())
                && !past.Any(p => p.IsText && p.AsString() == name.AsString()))
            {
                past.Add(name);
                added = true;
            }
        }

        if (added)
        {
            written["past_names"] = past;
        }
    }
}
