using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.Mesh;
using Ah.Roster;

namespace Ah.Launch;

/// <summary>
/// The one scratch sweep: <c>ah roster scratch-sweep</c> and the daemon's job both call <see cref="Run"/>. A member's scratch is
/// judged by its own member: it is kept while a readable team record lists the member and does not prove its session gone, and
/// while the record that should list it cannot be read. A directory no record names has no proven owner, so it goes only when
/// nothing under it has changed within the retention.
/// </summary>
internal static class ScratchSweep
{
    /// <summary>How long nothing may have changed in a scratch tree before a sweep takes it.</summary>
    internal static readonly TimeSpan Retention = TimeSpan.FromHours(72);

    /// <summary>How long nothing may have changed in an orphan (a directory no record names) before the orphan pass lists it (housekeeping Amendment 5).</summary>
    internal static readonly TimeSpan OrphanRetention = TimeSpan.FromHours(12);

    /// <summary>
    /// Finds the sweepable scratch under <paramref name="teamHome"/>, the member tmps under the alias root that its team records name,
    /// and the alias-root directories that no record of this home names and no live registration owns (<see cref="Orphans"/>), and deletes
    /// them when <paramref name="commit"/> is true.
    /// <paramref name="grants"/> is the grants state call (<c>status</c> by team and member), which names a legacy member's tmp.
    /// With no <paramref name="liveness"/> or no <paramref name="knownDirs"/> (the machine's known hierarchy dirs) the owners of an unnamed
    /// directory are unknown, so the orphan pass takes nothing. With <paramref name="commitOrphans"/> false a commit deletes no orphan: the
    /// orphan pass only lists them (hk-fix §3).
    /// </summary>
    internal static ScratchSweepReport Run(
        IScratchDirectories scratch,
        ITeardown teardown,
        IRosterCore roster,
        IFileReader files,
        Func<string, JsonObject, JsonValue> grants,
        string dir,
        string teamHome,
        DateTimeOffset now,
        bool commit,
        IMemberLiveness? liveness = null,
        IReadOnlyList<string>? knownDirs = null,
        bool commitOrphans = true)
    {
        var (report, named) = Home(scratch, teardown, roster, files, grants, dir, teamHome, now, commit);
        return report.Then(Orphans(scratch, roster, files, liveness, named ?? [], knownDirs, ownersKnown: named is not null, teamHome, now, commit && commitOrphans));
    }

    /// <summary>
    /// The first two passes of <see cref="Run"/> over one team home: its <c>tmp</c>, and the alias-root tmps its records name. Returns what
    /// they found and every tmp path the home's records name, live or not, for <see cref="Orphans"/>; null when a listed team's record
    /// exists but cannot be read, so what it names is unknown.
    /// </summary>
    internal static (ScratchSweepReport Report, IReadOnlyList<string>? Named) Home(
        IScratchDirectories scratch,
        ITeardown teardown,
        IRosterCore roster,
        IFileReader files,
        Func<string, JsonObject, JsonValue> grants,
        string dir,
        string teamHome,
        DateTimeOffset now,
        bool commit)
    {
        var teams = roster.ListTeamNames(teamHome).Where(t => !string.IsNullOrEmpty(t)).ToList();
        var records = new Dictionary<string, JsonValue>(StringComparer.Ordinal);

        JsonValue Record(string team)
        {
            if (!records.TryGetValue(team, out var record))
            {
                records[team] = record = roster.ReadTeamRecord(teamHome, team);
            }

            return record;
        }

        static JsonValue? Row(JsonValue record, string member)
        {
            if (record.Member("members") is { IsArray: true } list)
            {
                foreach (var m in list.AsArray())
                {
                    if (m.Member("name") is { IsText: true } n && n.AsString() == member)
                    {
                        return m;
                    }
                }
            }

            return null;
        }

        ScratchOwner Judge(string team, JsonValue row) =>
            JsConvert.ToJsString(teardown.MemberLiveness(dir, row, team).Get("liveness")) switch
            {
                "proven_dead" => ScratchOwner.ProvenDead,
                "unknown" => ScratchOwner.Unknown,
                _ => ScratchOwner.Live,
            };

        bool IsMemberName(string name)
        {
            if (teams.Any(t => Row(Record(t), name) is not null))
            {
                return true;
            }

            var legacy = Path.Combine(teamHome, "tmp", name);
            return teams.Any(t =>
            {
                try
                {
                    var status = grants("status", new JsonObject { ["dir"] = teamHome, ["team"] = t, ["member"] = name });
                    return status.IsMap && status.Member("tmp") is { IsMap: true } tmp && tmp.Member("root") is { IsText: true } root && root.AsString() == legacy;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    return false;
                }
            });
        }

        ScratchOwner OwnerOf(string? team, string member)
        {
            if (team is null)
            {
                foreach (var t in teams)
                {
                    if (Row(Record(t), member) is { } listed)
                    {
                        return Judge(t, listed);
                    }
                }

                return ScratchOwner.Unowned;
            }

            var record = Record(team);
            if (record.IsNull)
            {
                return roster.TeamExistsAt(roster.TeamPath(teamHome, team)) ? ScratchOwner.Unreadable : ScratchOwner.Unowned;
            }

            return Row(record, member) is { } row ? Judge(team, row) : ScratchOwner.Unowned;
        }

        var legacy = scratch.Sweep(teamHome, now, Retention, IsMemberName, OwnerOf, commit);

        // spec member-tmpdir T4: a tmp under the alias root is swept only when a team record names it and no live member's record does
        var named = new List<(string Path, ScratchOwner Owner)>();
        foreach (var team in teams)
        {
            if (Record(team).Member("members") is not { IsArray: true } list)
            {
                continue;
            }

            foreach (var row in list.AsArray())
            {
                if (row.Member("tmp") is { IsText: true } tmp && !tmp.AsString().StartsWith("none (", StringComparison.Ordinal))
                {
                    named.Add((tmp.AsString(), Judge(team, row)));
                }
            }
        }

        // a path any record's live member names is kept, as before; the first such reason wins
        var keep = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, owner) in named.Where(n => n.Owner != ScratchOwner.ProvenDead))
        {
            keep.TryAdd(path, owner == ScratchOwner.Unknown ? "owner-unknown" : "live-owner");
        }

        var members = scratch.SweepMemberDirectories([.. named.Select(n => n.Path)], now, Retention, commit, keep, "member");
        // a listed team whose record exists but cannot be read names paths nobody can see, so the named set is unknown (review F4)
        var allRead = roster.ListTeamNamesChecked(teamHome) is not null
            && teams.All(t => !Record(t).IsNull || !roster.TeamExistsAt(roster.TeamPath(teamHome, t)));
        return (new ScratchSweepReport([.. legacy.Entries, .. members.Entries], commit) { Kept = [.. legacy.Kept, .. members.Kept] }, allRead ? [.. named.Select(n => n.Path)] : null);
    }

    /// <summary>
    /// The orphan pass. <paramref name="named"/> (the swept home's record-named tmps) is widened to every tmp named by a record of a team
    /// home reached from <paramref name="knownDirs"/> and from the registrations' team files (housekeeping Amendment 7 F2). Every real
    /// directory directly under the alias root whose name no named path ends in is a candidate. It is kept <c>live-registration</c> when a
    /// registration that is not proven dead hashes to it (F3), <c>recent</c> when something under it changed within <see cref="OrphanRetention"/>,
    /// and otherwise taken. Every candidate is kept <c>owners-unknown: &lt;first cause&gt;</c> and nothing is taken when the owners cannot be
    /// known (<see cref="ScratchSweepReport.OrphanCauses"/>): <paramref name="ownersKnown"/> is false, <paramref name="knownDirs"/> is null
    /// (its read failed), the registrations cannot be listed or one cannot be parsed (F1), a registration that is not proven dead cannot be
    /// mapped to a key (F5), or a known home that exists cannot be read.
    /// </summary>
    internal static ScratchSweepReport Orphans(
        IScratchDirectories scratch,
        IRosterCore roster,
        IFileReader files,
        IMemberLiveness? liveness,
        IReadOnlyCollection<string> named,
        IReadOnlyList<string>? knownDirs,
        bool ownersKnown,
        string teamHome,
        DateTimeOffset now,
        bool commit)
    {
        var causes = new List<string>();
        if (!ownersKnown)
        {
            causes.Add($"team home {teamHome} cannot be read");
        }

        var listing = Listing(liveness);
        if (listing.Rows is null)
        {
            causes.Add("registrations cannot be listed");
        }
        else if (listing.Unparsable > 0)
        {
            causes.Add($"{listing.Unparsable} registration(s) cannot be read or parsed");
        }

        var rows = listing.Rows ?? [];
        var keys = ProtectedKeys(roster, liveness, rows, causes);
        var all = new List<string>(named);
        if (knownDirs is null)
        {
            causes.Add("the known hierarchy dirs cannot be read");
        }
        else
        {
            all.AddRange(NamedAcrossHomes(roster, files, [.. knownDirs, .. rows.SelectMany(r => MeshModule.RegistrationTeamFiles(r)).Select(f => Path.GetDirectoryName(Path.GetDirectoryName(f)) ?? f)], teamHome, causes));
        }

        // by name, not by spelling: a record may name the alias root through another path to it, and a name kept by mistake is only kept
        var names = all.Select(p => Path.GetFileName(p.TrimEnd('/'))).ToHashSet(StringComparer.Ordinal);
        var candidates = scratch.MemberDirectories().Where(p => !names.Contains(Path.GetFileName(p))).ToList();
        var keep = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in candidates)
        {
            if (causes.Count > 0)
            {
                keep[path] = $"owners-unknown: {causes[0]}";
            }
            else if (keys.Contains(Path.GetFileName(path)))
            {
                keep[path] = "live-registration";
            }
        }

        return scratch.SweepMemberDirectories(candidates, now, OrphanRetention, commit, keep, "orphan") with { OrphanCauses = causes };
    }

    private static RegistrationsListing Listing(IMemberLiveness? liveness)
    {
        if (liveness is null)
        {
            return new RegistrationsListing(null, 0);
        }

        try
        {
            return liveness.CheckedRegistrations();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new RegistrationsListing(null, 0);
        }
    }

    /// <summary>
    /// The record-named tmp paths of every team home <paramref name="dirs"/> resolve to, other than <paramref name="ownHome"/> (already read).
    /// A dir that is gone is skipped: its records went with it. A home whose teams or any team record cannot be read adds a cause.
    /// </summary>
    private static List<string> NamedAcrossHomes(IRosterCore roster, IFileReader files, IEnumerable<string> dirs, string ownHome, List<string> causes)
    {
        var named = new List<string>();
        var homes = new HashSet<string>(StringComparer.Ordinal) { ownHome.TrimEnd('/') };
        foreach (var dir in dirs.Distinct(StringComparer.Ordinal))
        {
            try
            {
                if (files.Stat(dir) is null)
                {
                    continue;
                }

                var home = roster.TeamHome(dir);
                if (!homes.Add(home.TrimEnd('/')))
                {
                    continue;
                }

                if (roster.ListTeamNamesChecked(home) is not { } teams)
                {
                    causes.Add($"team home {home} cannot be read");
                    continue;
                }

                foreach (var team in teams.Where(t => !string.IsNullOrEmpty(t)))
                {
                    var record = roster.ReadTeamRecord(home, team);
                    if (record.IsNull)
                    {
                        if (roster.TeamExistsAt(roster.TeamPath(home, team)))
                        {
                            causes.Add($"team home {home} cannot be read");
                        }

                        continue;
                    }

                    named.AddRange(TmpPaths(record));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                causes.Add($"team home {dir} cannot be read");
            }
        }

        return named;
    }

    /// <summary>The tmp paths a team record's members name, <c>none (…)</c> left out.</summary>
    private static IEnumerable<string> TmpPaths(JsonValue record) =>
        record.Member("members") is { IsArray: true } list
            ? list.AsArray().Select(row => row.Member("tmp")).Where(t => t is { IsText: true } && !t.Value.AsString().StartsWith("none (", StringComparison.Ordinal)).Select(t => t!.Value.AsString())
            : [];

    /// <summary>
    /// The tmp keys (<see cref="MemberTmpKeys"/>) of every member address a registration that is not proven dead holds, by the team id its
    /// team file records (else the file's stem). Liveness is judged first, so a proven-dead registration is ignored whatever its shape. A
    /// registration that is not proven dead and has no <c>name@team</c> address, no team file for one, or a team file that cannot be read
    /// adds a cause naming its session.
    /// </summary>
    private static HashSet<string> ProtectedKeys(IRosterCore roster, IMemberLiveness? liveness, IReadOnlyList<JsonObject> registrations, List<string> causes)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (liveness is null)
        {
            return keys;
        }

        foreach (var registration in registrations)
        {
            var session = registration.Get("session_id") is { IsText: true } id ? id.AsString() : "(no session id)";
            var addresses = Addresses(registration);
            if (ProvenDead(liveness, registration, addresses))
            {
                continue;
            }

            if (addresses.Count == 0)
            {
                causes.Add($"registration {session} has no address");
                continue;
            }

            foreach (var address in addresses)
            {
                if (Split(address) is not { } parts)
                {
                    causes.Add($"registration {session} has an address that is not name@team: {address}");
                    continue;
                }

                if (MeshModule.RegistrationTeamFileOf(registration, address) is not { } file)
                {
                    causes.Add($"registration {session} has no team file");
                    continue;
                }

                JsonValue record;
                try
                {
                    record = roster.ReadTeamFileAt(file);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    record = JsonValue.Null;
                }

                if (record.IsNull)
                {
                    causes.Add($"registration {session} names a team file that cannot be read: {file}");
                    continue;
                }

                var teamId = record.Member("team_id") is { IsText: true } tid ? tid.AsString() : Path.GetFileNameWithoutExtension(file);
                keys.UnionWith(MemberTmpKeys(teamId, parts.Name));
            }
        }

        return keys;
    }

    /// <summary>
    /// Whether the registration's session is proven gone: by <c>ForMember</c> over this one registration when its first address is
    /// <c>name@team</c>, else by the verdict on the pid and start it records. Anything else, unknown included, is not proven dead.
    /// </summary>
    private static bool ProvenDead(IMemberLiveness liveness, JsonObject registration, List<string> addresses)
    {
        if (addresses.Count > 0 && Split(addresses[0]) is { } first)
        {
            return liveness.ForMember(first.Name, first.Team, [registration]) is { ProvenDead: true };
        }

        return registration.Get("pid") is { IsNumber: true } pid && pid.AsNumber() is var n && n == Math.Floor(n) && n is > 0 and <= int.MaxValue
            && liveness.PidVerdict((int)n, registration.Get("pid_start") is { IsText: true } start ? start.AsString() : null) == Ah.Core.Time.LivenessVerdict.ProvenDead;
    }

    /// <summary>The addresses a registration names, as <c>ForMember</c> matches them: <c>addresses</c>, else <c>address</c>.</summary>
    private static List<string> Addresses(JsonObject registration)
    {
        if (registration.Get("addresses") is { IsArray: true } list)
        {
            return [.. list.AsArray().Where(a => a.IsText).Select(a => a.AsString())];
        }

        return registration.Get("address") is { IsText: true } single ? [single.AsString()] : [];
    }

    private static (string Name, string Team)? Split(string address)
    {
        var at = address.LastIndexOf('@');
        return at > 0 && at < address.Length - 1 ? (address[..at], address[(at + 1)..]) : null;
    }

    /// <summary>The alias names a member's tmp may take, shortest first: 8, 12 and 16 hex characters of SHA-256(team id, 0, member).</summary>
    internal static IReadOnlyList<string> MemberTmpKeys(string teamId, string member)
    {
        var bytes = new List<byte>(System.Text.Encoding.UTF8.GetBytes(teamId)) { 0 };
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(member));
        var hex = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([.. bytes]));
        return [hex[..8], hex[..12], hex[..16]];
    }
}
