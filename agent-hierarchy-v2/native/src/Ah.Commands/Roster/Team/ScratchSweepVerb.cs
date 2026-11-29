using Ah.Core.Json;
using Ah.Launch;

namespace Ah.Commands;

/// <summary>
/// <c>scratch-sweep</c>: list the member scratch that is past its retention (the default, read-only, with the bytes it would free)
/// or, with <c>--commit</c>, delete it. The daemon's job runs the same <see cref="ScratchSweep"/> with commit.
/// </summary>
internal static class ScratchSweepVerb
{
    internal static int Run(RosterContext c)
    {
        if (c.Services.Launch is null || c.Services.Scratch is not { } scratch)
        {
            c.Stderr.WriteLine("ah: roster scratch-sweep is not implemented natively: the launch layer is not composed");
            return 70;
        }

        foreach (var key in c.Opts.Keys)
        {
            if (key is not ("commit" or "orphans" or "cwd"))
            {
                throw new RosterFailure($"scratch-sweep: unrecognized flag --{key} (use --commit)");
            }
        }

        var commit = c.Opts.IsTrue("commit");
        // hk-fix §3: a commit deletes orphans only when asked for by name; plan mode lists them either way
        var orphans = c.Opts.IsTrue("orphans");
        // housekeeping Amendment 7 F2: the orphan pass judges against every known home; an index that cannot be read leaves it inert
        var knownDirs = scratch.KnownHierarchyDirs();
        var report = LaunchModule.SweepScratch(scratch, c.Services.Launch.Teardown, c.Services.Roster, c.Services.Files, (op, args) => c.Services.Hierarchy.StateCalls.Grants(op, args), c.Dir, c.TeamHome, c.Services.Clock.UtcNow, commit, c.Services.Hierarchy.Core.Liveness, knownDirs, commitOrphans: orphans);
        var entries = new JsonArray();
        foreach (var entry in report.Entries)
        {
            entries.Add(new JsonObject { ["path"] = entry.Path, ["bytes"] = JsonValue.FromNumber(entry.Bytes ?? 0), ["action"] = entry.Action, ["pass"] = entry.Pass });
        }

        // kept rows are measured here, never in the daemon's job
        var kept = new JsonArray();
        long keptBytes = 0;
        foreach (var entry in report.Kept)
        {
            var bytes = entry.Bytes ?? scratch.Size(entry.Path);
            keptBytes += bytes;
            kept.Add(new JsonObject { ["path"] = entry.Path, ["bytes"] = JsonValue.FromNumber(bytes), ["action"] = entry.Action, ["pass"] = entry.Pass, ["reason"] = entry.Reason ?? string.Empty });
        }

        var causes = new JsonArray();
        foreach (var cause in report.OrphanCauses ?? [])
        {
            causes.Add(cause);
        }

        c.Out(new JsonObject
        {
            ["committed"] = report.Deleted,
            ["entries"] = entries,
            ["count"] = JsonValue.FromNumber(report.Entries.Count),
            ["bytes"] = JsonValue.FromNumber(report.Bytes),
            ["retention_hours"] = JsonValue.FromNumber(LaunchModule.ScratchRetention.TotalHours),
            ["kept"] = kept,
            ["kept_bytes"] = JsonValue.FromNumber(keptBytes),
            ["orphan_pass"] = report.OrphanCauses is { Count: > 0 } ? "inert" : "ran",
            ["orphan_causes"] = causes,
        });
        if (commit && orphans)
        {
            // housekeeping Amendment 2, hk-fix §3: a committed orphan sweep stamps the machine-wide run directory, as t/ is machine-wide
            var stamp = Path.Combine(c.Services.Environment.AhHome, "run", "scratch-sweep-at");
            try
            {
                LevelFiles.WriteAtomically(stamp, c.Services.Clock.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                c.Stderr.WriteLine($"ah: scratch-sweep: could not write {stamp}: {e.Message}");
            }
        }

        return 0;
    }
}
