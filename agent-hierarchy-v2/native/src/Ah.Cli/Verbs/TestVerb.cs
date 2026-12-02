using System.Globalization;
using Ah.Cli.Delegation;
using Ah.Core.Json;
using Ah.Watch;

namespace Ah.Cli.Verbs;

/// <summary>
/// <c>ah test run [--tokens k] [--eta e] [--label t] -- &lt;command…&gt;</c>: runs a command holding CPU tokens of the machine-wide test bucket (the plugin's
/// <c>bin/ah-test-run</c>, one implementation). <c>ah test plan --capacity B [--tokens k] [--cwd d] -- &lt;command…&gt;</c>: what the bucket does to a command,
/// one tab-separated line per fact, for that script: <c>row</c>, <c>tokens</c>, <c>elastic 1</c> when an idle bucket may grant more, <c>env NAME VALUE</c> and, when the arguments change, <c>arg WORD</c> for every word.
/// <c>ah test status [--json]</c>: who holds tokens and who waits.
/// </summary>
internal static class TestVerb
{
    internal static int Run(CliContext context, string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is not ("run" or "plan" or "status" or "level" or "prio" or "sets"))
        {
            stderr.WriteLine("ah test: usage: ah test run [--tokens k] [--eta small|medium|large|seconds] [--label text] -- <command…> | ah test plan --capacity B [--tokens k] -- <command…> | ah test status [--json] | ah test level [--tokens N] [--run-cap N|none] [--reset] [--why \"<text>\"] | ah test prio <pid> high|normal|low [--why \"<text>\"] | " + SetsUsage);
            return 2;
        }

        return args[0] switch
        {
            "sets" => Sets(context, args[1..], stdout, stderr),
            "run" => Exec(context, args[1..], stderr),
            "plan" => Plan(context, args[1..], stdout, stderr),
            "level" => Level(context, args[1..], stdout, stderr),
            "prio" => Prio(context, args[1..], stdout, stderr),
            _ => Status(context, args[1..], stdout, stderr),
        };
    }

    private const string SetsUsage = "ah test sets define <name> -- <command>… | ah test sets show [<name>] | ah test sets drop <name>";

    /// <summary>
    /// <c>ah test sets define &lt;name&gt; -- &lt;command&gt;…</c>, <c>show [&lt;name&gt;]</c>, <c>drop &lt;name&gt;</c>: a repo's test sets, recorded once in the
    /// state database under the repo's hierarchy dir key (the one its rules and backlog use), so every work tree and team of the repo
    /// reads the same row. Each word after <c>--</c> is one whole command line. Any session may run all three; a <c>define</c> over
    /// other commands warns on stderr and writes.
    /// </summary>
    private static int Sets(CliContext context, string[] rest, TextWriter stdout, TextWriter stderr)
    {
        var cut = Array.IndexOf(rest, "--");
        var head = (cut < 0 ? rest : rest[..cut]).ToList();
        var commands = cut < 0 ? [] : rest[(cut + 1)..];
        var cwd = Directory.GetCurrentDirectory();
        if (head.IndexOf("--cwd") is >= 0 and var flag && flag + 1 < head.Count)
        {
            cwd = head[flag + 1];
            head.RemoveRange(flag, 2);
        }

        var name = head.Count == 2 ? head[1] : null;
        var shaped = head.Count > 0 && head[0] switch
        {
            "define" => head.Count == 2 && commands.Length > 0 && commands.All(static c => c.Trim().Length > 0),
            "show" => head.Count <= 2 && cut < 0,
            "drop" => head.Count == 2 && cut < 0,
            _ => false,
        };
        if (!shaped || (name is not null && !IsSetName(name)))
        {
            stderr.WriteLine("ah test sets: usage: " + SetsUsage + "; a name is letters, digits, '.', '_' and '-'; nothing changed");
            return 2;
        }

        if (context.Services?.Value is not { } g)
        {
            stderr.WriteLine("ah test sets: the services have not been composed");
            return 70;
        }

        var key = Composition.StallStore.TestSets(Ah.Hierarchy.HierarchyModule.WorkDirKey(BacklogVerb.DirOf(g, cwd)));
        if (!Composition.StallStore.TryRead(context.Env.AhHome, key, out var stored))
        {
            stderr.WriteLine("ah test sets: the state database cannot be read; nothing changed");
            return 1;
        }

        var sets = stored is not null && JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(stored), out var doc) && doc.IsMap ? doc.AsObject().Clone() : new JsonObject();
        JsonObject Shown(string set) => sets.Get(set) is { IsMap: true } row
            ? new JsonObject { ["set"] = set, ["commands"] = row.Member("commands") ?? (JsonValue)new JsonArray(), ["by"] = row.Member("by") ?? JsonValue.Null, ["at"] = row.Member("at") ?? JsonValue.Null }
            : new JsonObject { ["set"] = set, ["commands"] = new JsonArray(), ["by"] = JsonValue.Null, ["at"] = JsonValue.Null };

        switch (head[0])
        {
            case "show" when name is null:
                var all = new JsonArray();
                all.AddRange(sets.Keys.Order(StringComparer.Ordinal).Select(set => (JsonValue)Shown(set)));
                stdout.Write(JsonText.Stringify(all, 0) + "\n");
                return 0;
            case "show":
                stdout.Write(JsonText.Stringify(Shown(name!), 0) + "\n");
                return 0;
            case "drop":
                var dropped = sets.Remove(name!);
                if (dropped)
                {
                    // ponytail: read-then-put, so a define of another set landing between the two is lost; a remove op in the stall domain if sets are ever written concurrently
                    Composition.StallStore.Put(g, key, sets.Count == 0 ? null : JsonText.Stringify(JsonValue.FromObject(sets), 0));
                }

                stdout.Write(JsonText.Stringify(new JsonObject { ["set"] = name!, ["dropped"] = dropped }, 0) + "\n");
                return 0;
            default:
                var list = new JsonArray();
                list.AddRange(commands.Select(static c => (JsonValue)c));
                var before = Shown(name!);
                var principal = g.Mailbox.PrincipalOf(Environment.ProcessId);
                var by = principal.Kind == Ah.Abstractions.PrincipalKind.User ? "user" : principal.Sessions.SelectMany(static s => s.Addresses).FirstOrDefault() ?? "user";
                var row = new JsonObject { ["commands"] = list, ["by"] = by, ["at"] = Ah.Core.Time.Timestamps.ToIsoString(g.Io.Clock.UtcNow) };
                Composition.StallStore.Merge(g, key, name!, row);
                if (sets.ContainsKey(name!) && JsonText.Stringify(before.Get("commands")!.Value, 0) != JsonText.Stringify(list, 0))
                {
                    stderr.WriteLine($"ah test sets: warning: {name} replaced {JsonText.Stringify(before.Get("commands")!.Value, 0)}, recorded by {(before.Get("by") is { IsText: true } who ? who.AsString() : "?")}");
                }

                sets[name!] = row;
                stdout.Write(JsonText.Stringify(Shown(name!), 0) + "\n");
                return 0;
        }
    }

    /// <summary>A set name: the characters <c>tests/run-set.sh</c> accepts in a suite name (letters, digits, <c>. _ -</c>), not starting with <c>-</c>.</summary>
    private static bool IsSetName(string name) =>
        name.Length > 0 && name[0] != '-' && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>
    /// <c>ah test prio &lt;pid&gt; high|normal|low [--why text]</c>: the place of a waiting run of the default pool among the waiters, kept as the
    /// file <c>prio</c> in its ticket. A run that already holds tokens is not moved (exit 0); a pid that is not in the default pool is exit 1.
    /// </summary>
    private static int Prio(CliContext context, string[] rest, TextWriter stdout, TextWriter stderr)
    {
        var why = rest is [_, _, "--why", var text] ? text : string.Empty;
        if (rest is not ([_, _] or [_, _, "--why", _]) || Positive(rest[0]) is not { } pid || rest[1] is not ("high" or "normal" or "low"))
        {
            stderr.WriteLine("ah test prio: usage: ah test prio <pid> high|normal|low [--why \"<text>\"]; the pid is the one ah test status shows; nothing changed");
            return 2;
        }

        if (LeadOf(context) is not { } who)
        {
            stderr.WriteLine("ah test prio: only the user, a team's chief Orchestrator or its deputy on duty changes a run's priority; nothing changed");
            return 2;
        }

        var io = context.Services?.Value.Io ?? Ah.Platform.PlatformModule.CreateIo(null);
        var root = WatchModule.SlotsRoot(context.Env);
        var mine = WatchModule.SlotRecords(io.Files, context.Env, Ah.Platform.PlatformModule.CreateProcessTable(context.Runner), static _ => [])
            .Where(r => r.State.Pool == "test" && r.Pid == pid).ToList();
        var queue = Path.Combine(root, "q");
        var ticket = mine.Any(static r => r.State.Waiting) && Directory.Exists(queue)
            ? Directory.EnumerateDirectories(queue, string.Create(CultureInfo.InvariantCulture, $"*-{pid}")).Order(StringComparer.Ordinal).FirstOrDefault()
            : null;
        if (ticket is null)
        {
            if (mine.Count == 0)
            {
                stderr.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ah test prio: pid {pid} is not in the default test pool (ah test status lists it)"));
                return 1;
            }

            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ah test prio: pid {pid} already holds its tokens; a priority only moves a waiting run; nothing changed"));
            return 0;
        }

        // the ticket's own files say what it is called and where it stands now
        var waiterFile = Path.Combine(ticket, "waiter");
        var waiter = (
            Label: io.Files.Exists(waiterFile) && JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(io.Files.ReadText(waiterFile)), out var record) && record.IsMap
                && record.Member("label") is { IsText: true } label ? label.AsString() : string.Empty,
            Priority: PoolLine(io.Files, Path.Combine(ticket, "prio")) is "high" or "low" ? PoolLine(io.Files, Path.Combine(ticket, "prio"))! : "normal");
        if (waiter.Priority == rest[1])
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ah test prio: unchanged (pid {pid} is {rest[1]})"));
            return 0;
        }

        try
        {
            PutAside(Path.Combine(ticket, "prio"), rest[1]);
        }
        catch (IOException)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ah test prio: pid {pid} is no longer waiting; nothing changed"));
            return 0;
        }

        var row = new JsonObject
        {
            ["kind"] = "prio",
            ["at"] = io.Clock.UtcNow.ToUnixTimeSeconds(),
            ["who"] = who.Who,
            ["pid"] = pid,
            ["label"] = waiter.Label,
            ["old"] = waiter.Priority,
            ["new"] = rest[1],
            ["why"] = why,
        };
        var change = string.Create(CultureInfo.InvariantCulture, $"test priority: {waiter.Label} (pid {pid}) {waiter.Priority} → {rest[1]}");
        var said = Tell(context, who, Note(change, who, At(row), why), row);
        RecordChange(context, root, row, io.Clock.UtcNow, "ah test prio", stderr);
        stdout.WriteLine(change);
        said.ForEach(stdout.WriteLine);
        return 0;
    }

    /// <summary>
    /// Writes one change row of <paramref name="root"/>'s level or of a run's priority to the state database (adr-66). A row that
    /// cannot be written is one warning; the change it records stands.
    /// </summary>
    private static void RecordChange(CliContext context, string root, JsonObject row, DateTimeOffset at, string verb, TextWriter stderr)
    {
        row["pool"] = root;
        try
        {
            Composition.StallStore.Put(context.Services!.Value, Composition.StallStore.TestChange(at), JsonText.Stringify(row, 0));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            stderr.WriteLine($"{verb}: warning: the change stands, but its row could not be recorded: {e.Message}");
        }
    }

    /// <summary>
    /// <c>ah test level [--tokens N] [--run-cap N|none] [--reset] [--why text]</c>: sets or clears the default pool's live level and run cap.
    /// The record is the level row of the state database (adr-66); the pool files <c>level</c> and <c>run-cap</c>, which the bucket's
    /// script reads at every grant attempt, are a copy of it. A file whose change lowers what a run can get is written before the row and
    /// any other after it, so a stop between the two leaves the pool at the lower value. With no flag it prints the level lines of
    /// <c>status</c>. Only the user, a top-level team's Orchestrator or its deputy on duty changes them.
    /// <paramref name="stopped"/> is called between the writes (<c>before the row</c>, <c>after the row</c>, <c>after &lt;file&gt;</c> for each file written after the row) so a test can stop there as a killed process would.
    /// </summary>
    internal static int Level(CliContext context, string[] rest, TextWriter stdout, TextWriter stderr, Action<string>? stopped = null)
    {
        int? tokens = null;
        string? runCap = null;
        var reset = false;
        var why = string.Empty;
        var bad = false;
        for (var i = 0; i < rest.Length && !bad; i++)
        {
            var value = i + 1 < rest.Length ? rest[i + 1] : null;
            switch (rest[i])
            {
                case "--reset":
                    reset = true;
                    break;
                case "--tokens" when Positive(value) is { } n:
                    tokens = n;
                    i++;
                    break;
                case "--run-cap" when value == "none" || Positive(value) is not null:
                    runCap = value == "none" ? value : Positive(value)!.Value.ToString(CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--why" when value is not null:
                    why = value;
                    i++;
                    break;
                default:
                    bad = true;
                    break;
            }
        }

        if (bad || (reset && (tokens is not null || runCap is not null)))
        {
            stderr.WriteLine("ah test level: usage: ah test level [--tokens N] [--run-cap N|none] [--reset] [--why \"<text>\"]; N is a whole number of at least 1, and --reset goes alone; nothing changed");
            return 2;
        }

        var io = context.Services?.Value.Io ?? Ah.Platform.PlatformModule.CreateIo(null);
        var root = WatchModule.SlotsRoot(context.Env);
        if (context.Services?.Value is { } graph)
        {
            Reconcile(context.Env, graph, root);
        }

        if (!reset && tokens is null && runCap is null)
        {
            var facts = Pool(context, io.Files, io.Clock.UtcNow);
            foreach (var line in LevelLines(context, facts))
            {
                stdout.WriteLine(line);
            }

            if (facts.RecordNote is { } note)
            {
                stderr.WriteLine("ah test level: " + note);
            }

            return 0;
        }

        // The record is read before the caller is: who the caller is comes from the same database, and without it the answer
        // would be "not a lead" for everyone.
        var key = Composition.StallStore.TestLevel(root);
        if (!Composition.StallStore.TryRead(context.Env.AhHome, key, out var stored))
        {
            stderr.WriteLine($"ah test level: the level record cannot be read ({Composition.StallStore.Unreadable(context.Env.AhHome)}); nothing changed; run `ahd restart`");
            return 1;
        }

        if (LeadOf(context) is not { } who)
        {
            stderr.WriteLine("ah test level: only the user, a team's chief Orchestrator or its deputy on duty changes the test token level; nothing changed");
            return 2;
        }

        var g = context.Services!.Value;

        var levelFile = Path.Combine(root, LevelFile);
        var capFile = Path.Combine(root, RunCapFile);
        var old = LevelOf(stored);
        var (oldLevel, oldCap) = (old?.Tokens, old?.RunCap);
        var newLevel = reset ? null : tokens ?? oldLevel;
        var newCap = reset ? null : runCap ?? oldCap;
        // a test never writes the machine's pool: there the row is written in the test's own home and the files are left alone
        var guarded = LivePoolFromATest(context.Env, root);
        if (newLevel == oldLevel && newCap == oldCap)
        {
            if (reset && !guarded)
            {
                File.Delete(levelFile);
                File.Delete(capFile);
            }

            stdout.WriteLine(reset ? "ah test level: nothing was set" : $"ah test level: unchanged (tokens {Shown(oldLevel, "base")}, run cap {oldCap ?? "default"})");
            return 0;
        }

        // What a run can get from each file, before and after. "Not set" is what this caller would get. The cap is judged in the lower
        // of the old and new capacity: a lowered level is in the pool before the row and a raised one only after it, so that is the
        // capacity the pool holds whenever the cap file and the row disagree.
        var baseTokens = BaseCapacity(context.Env).Tokens;
        var low = Math.Min(oldLevel ?? baseTokens, newLevel ?? baseTokens);
        int CapIn(string? cap) => cap is null ? DefaultRunCap(low) : cap == "none" ? low : Math.Min(low, int.Parse(cap, CultureInfo.InvariantCulture));
        var writes = new List<(string File, string? Text, bool Lowers)>();
        if (newLevel != oldLevel)
        {
            writes.Add((levelFile, newLevel?.ToString(CultureInfo.InvariantCulture), (newLevel ?? baseTokens) < (oldLevel ?? baseTokens)));
        }

        if (newCap != oldCap)
        {
            writes.Add((capFile, newCap, CapIn(newCap) < CapIn(oldCap)));
        }

        if (guarded)
        {
            writes.Clear();
        }

        // 1. the files that lower what a run can get; 2. the row; 3. the other files
        var before = new List<(string File, string? Was)>();
        string? failed = null;
        try
        {
            foreach (var (file, text, _) in writes.Where(static w => w.Lowers))
            {
                before.Add((file, File.Exists(file) ? File.ReadAllText(file) : null));
                PutPoolFile(root, file, text);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            failed = $"the pool could not be written ({e.Message}); nothing changed";
        }

        JsonValue Cap(string? cap) => cap is null ? JsonValue.Null : cap == "none" ? cap : int.Parse(cap, CultureInfo.InvariantCulture);
        var at = io.Clock.UtcNow;
        if (failed is null)
        {
            stopped?.Invoke("before the row");
            try
            {
                Composition.StallStore.Put(g, key, JsonText.Stringify(new JsonObject
                {
                    ["tokens"] = newLevel is { } t ? t : JsonValue.Null, ["run_cap"] = Cap(newCap), ["by"] = who.Who, ["at"] = at.ToUnixTimeSeconds(), ["why"] = why,
                }, 0));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed = $"the level could not be recorded ({e.Message}); nothing changed; run `ahd restart`";
            }
        }

        if (failed is not null)
        {
            // nothing is recorded: a file written first goes back to what it held
            foreach (var (file, was) in before)
            {
                try
                {
                    if (was is null)
                    {
                        File.Delete(file);
                    }
                    else
                    {
                        Replace(file, was);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // the file stays at the lower value; the next reconcile makes it equal to the row
                }
            }

            stderr.WriteLine($"ah test level: {failed}");
            return 1;
        }

        stopped?.Invoke("after the row");
        string? notCopied = null;
        try
        {
            // the cap before the level: the cap was judged in the lower capacity, so it is written while the pool still holds it
            foreach (var (file, text, _) in writes.Where(static w => !w.Lowers).Reverse())
            {
                PutPoolFile(root, file, text);
                stopped?.Invoke("after " + Path.GetFileName(file));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            notCopied = e.Message;
        }

        if (newLevel > Environment.ProcessorCount)
        {
            stderr.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ah test level: warning: {newLevel} tokens is more than this machine's {Environment.ProcessorCount} CPUs"));
        }

        var row = new JsonObject
        {
            ["kind"] = "level",
            ["at"] = at.ToUnixTimeSeconds(),
            ["who"] = who.Who,
            ["old"] = new JsonObject { ["tokens"] = oldLevel is { } o ? o : JsonValue.Null, ["run_cap"] = Cap(oldCap) },
            ["new"] = new JsonObject { ["tokens"] = newLevel is { } l ? l : JsonValue.Null, ["run_cap"] = Cap(newCap) },
            ["why"] = why,
        };
        var change = $"test tokens: level {Shown(oldLevel, "base")} → {Shown(newLevel, "base")}; run cap {oldCap ?? "default"} → {newCap ?? "default"}";
        var said = Tell(context, who, Note(change, who, At(row), why), row);
        RecordChange(context, root, row, at, "ah test level", stderr);
        stdout.WriteLine(change);
        said.ForEach(stdout.WriteLine);
        if (notCopied is not null)
        {
            stderr.WriteLine($"ah test level: recorded, but the pool was not updated: {notCopied}");
            return 1;
        }

        if (guarded)
        {
            stderr.WriteLine($"ah test level: recorded in this test home only: the machine's pool {root} belongs to the real home and was not changed");
        }

        return 0;
    }

    /// <summary>Whether this is a test-mode home looking at the machine's default pool directory, which a test neither writes nor reconciles.</summary>
    internal static bool LivePoolFromATest(Ah.Abstractions.IAhEnvironment env, string root) =>
        env.TestMode && Path.GetFullPath(root).TrimEnd('/') is "/private/tmp/ahprobe.slots" or "/tmp/ahprobe.slots";

    /// <summary>
    /// Makes the pool files of <paramref name="root"/> equal to its level row (adr-66, spec token-db §3.4): files that differ or are gone
    /// are written again, files the row does not set are removed, and files with no row at all are imported as the row. It never runs
    /// in a test-mode home. A failure is given to <paramref name="log"/> and never to the caller.
    /// </summary>
    internal static void Reconcile(Ah.Abstractions.IAhEnvironment env, Composition.ServiceGraph g, string root, Action<string>? log = null)
    {
        if (env.TestMode)
        {
            return;
        }

        try
        {
            var key = Composition.StallStore.TestLevel(root);
            // one more pass when the row changed while the files were written, so a level set beside this is not left overwritten
            for (var pass = 0; pass < 2; pass++)
            {
                if (!Composition.StallStore.TryRead(env.AhHome, key, out var stored))
                {
                    log?.Invoke("test level reconcile: the level record cannot be read");
                    return;
                }

                var (level, cap) = PoolFiles(g.Io.Files, root);
                if (LevelOf(stored) is not { } row)
                {
                    if (level is null && cap is null)
                    {
                        return;
                    }

                    // files from before the record existed: they become the row and stay as its copy
                    const string why = "imported from the pool files";
                    var at = g.Io.Clock.UtcNow;
                    JsonValue tokens = level is { } n ? n : JsonValue.Null;
                    JsonValue runCap = cap is null ? JsonValue.Null : cap == "none" ? cap : int.Parse(cap, CultureInfo.InvariantCulture);
                    Composition.StallStore.Put(g, key, JsonText.Stringify(new JsonObject { ["tokens"] = tokens, ["run_cap"] = runCap, ["by"] = "import", ["at"] = at.ToUnixTimeSeconds(), ["why"] = why }, 0));
                    Composition.StallStore.Put(g, Composition.StallStore.TestChange(at), JsonText.Stringify(new JsonObject
                    {
                        ["kind"] = "level", ["at"] = at.ToUnixTimeSeconds(), ["who"] = "import",
                        ["old"] = new JsonObject { ["tokens"] = JsonValue.Null, ["run_cap"] = JsonValue.Null },
                        ["new"] = new JsonObject { ["tokens"] = tokens, ["run_cap"] = runCap },
                        ["why"] = why, ["told"] = new JsonArray(), ["pool"] = root,
                    }, 0));
                    return;
                }

                if (row.Tokens == level && row.RunCap == cap)
                {
                    return;
                }

                if (row.Tokens != level)
                {
                    PutPoolFile(root, Path.Combine(root, LevelFile), row.Tokens?.ToString(CultureInfo.InvariantCulture));
                }

                if (row.RunCap != cap)
                {
                    PutPoolFile(root, Path.Combine(root, RunCapFile), row.RunCap);
                }

                if (!Composition.StallStore.TryRead(env.AhHome, key, out var again) || again == stored)
                {
                    return;
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log?.Invoke($"test level reconcile failed: {e.Message}");
        }
    }

    /// <summary>The level row of a pool: what is set (null is not set; the cap is a number or <c>none</c>) and the stored document.</summary>
    private sealed record LevelRow(int? Tokens, string? RunCap, JsonObject Doc);

    /// <summary>The level row from its stored text; null when there is no row. Text that is no object reads as a row with nothing set.</summary>
    private static LevelRow? LevelOf(string? stored)
    {
        if (stored is null)
        {
            return null;
        }

        var doc = JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(stored), out var parsed) && parsed.IsMap ? parsed.AsObject() : new JsonObject();
        var cap = doc.Get("run_cap") switch
        {
            { IsNumber: true } n when n.AsNumber() >= 1 => ((int)n.AsNumber()).ToString(CultureInfo.InvariantCulture),
            { IsText: true } t when t.AsString() == "none" => "none",
            _ => null,
        };
        return new LevelRow(doc.Get("tokens") is { IsNumber: true } k && k.AsNumber() >= 1 ? (int)k.AsNumber() : null, cap, doc);
    }

    /// <summary>What the pool files hold: the level, and the cap as a number or <c>none</c>; null where a file is absent or not valid.</summary>
    private static (int? Level, string? Cap) PoolFiles(Ah.Abstractions.IFileReader files, string root)
    {
        var capFile = Path.Combine(root, RunCapFile);
        return (PoolNumber(files, Path.Combine(root, LevelFile)),
            PoolNumber(files, capFile) is { } set ? set.ToString(CultureInfo.InvariantCulture) : PoolLine(files, capFile) == "none" ? "none" : null);
    }

    /// <summary>Makes one pool file hold <paramref name="text"/>; null removes it.</summary>
    private static void PutPoolFile(string root, string file, string? text)
    {
        if (text is null)
        {
            File.Delete(file);
            return;
        }

        Directory.CreateDirectory(root);
        PutAside(file, text);
    }

    /// <summary>The note another chief team's Orchestrator gets about a change to the machine's test tokens.</summary>
    private static string Note(string change, Lead who, string at, string why, string shared = TokensShared)
    {
        var reason = why.Length == 0 ? string.Empty : $" Why: {(why.Length > 500 ? why[..500] : why)}.";
        return $"{change}. Changed by {who.Who} at {at}.{reason} {shared} Reply to this note if it does not work for your team.";
    }

    private const string TokensShared = "The test tokens are one bucket for every team on this machine; see it with `ah test status`.";

    /// <summary>
    /// team-tuning §3.8: tells the Orchestrator of every other live chief team that <paramref name="team"/> raised a capacity cap, with
    /// the note and the send a token change uses. Returns the lines that say who was told; nothing here undoes or holds the change.
    /// </summary>
    internal static List<string> TellOtherChiefs(CliContext context, string team, string change)
    {
        var who = (LeadOf(context) ?? new Lead($"orchestrator@{team}", team, null)) with { Team = team };
        var row = new JsonObject { ["at"] = (context.Services?.Value.Io ?? Ah.Platform.PlatformModule.CreateIo(null)).Clock.UtcNow.ToUnixTimeSeconds() };
        return Tell(context, who, Note(change, who, At(row), string.Empty, "It lets that team run more sessions on this machine, which every team shares."), row);
    }

    private const string LevelFile = "level";

    private const string RunCapFile = "run-cap";

    private static int? Positive(string? text) =>
        text is not null && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 ? n : null;

    private static string Shown(int? value, string absent) => value is { } n ? n.ToString(CultureInfo.InvariantCulture) : absent;

    /// <summary>Writes <paramref name="text"/> as the one line of <paramref name="file"/> by writing a file beside it and renaming that over it.</summary>
    private static void PutAside(string file, string text) => Replace(file, text + "\n");

    /// <summary>Makes <paramref name="file"/> hold exactly <paramref name="content"/>, by writing a file beside it and renaming that over it.</summary>
    private static void Replace(string file, string content)
    {
        var aside = string.Create(CultureInfo.InvariantCulture, $"{file}.{Environment.ProcessId}.tmp");
        File.WriteAllText(aside, content);
        File.Move(aside, file, true);
    }

    /// <summary>
    /// Who the caller is when it may change the level: <c>user</c>, or its address as the Orchestrator (or the deputy on duty) of a
    /// team that is no lane; null for anyone else. The owner predicate is the roster's own (<c>IsTeamOwnedBy</c>).
    /// </summary>
    private static Lead? LeadOf(CliContext context)
    {
        if (context.Services?.Value is not { } graph)
        {
            return null;
        }

        var principal = graph.Mailbox.PrincipalOf(Environment.ProcessId);
        if (principal.Kind == Ah.Abstractions.PrincipalKind.User)
        {
            return new Lead("user", null, "user");
        }

        foreach (var team in TopTeams(graph))
        {
            foreach (var s in principal.Sessions.Where(s => graph.Roster.IsTeamOwnedBy(team.Data, new Ah.Abstractions.TeamInvoker(s.Pid, s.SessionId, s.PidStart))))
            {
                var held = s.Addresses.FirstOrDefault(a => a == $"orchestrator@{team.Team}" || a == $"chief@{team.Team}");
                return new Lead(held ?? $"orchestrator@{team.Team}", team.Team, held);
            }
        }

        return null;
    }

    /// <summary>A caller that may change the level: what the record calls it, the team it leads (none for the user), and the address it sends from when it holds one.</summary>
    private sealed record Lead(string Who, string? Team, string? From);

    /// <summary>
    /// The other chief teams live on this machine: every visible team that is no lane, whose Orchestrator process is alive, other than
    /// <paramref name="ownTeam"/> and the teams the caller's own addresses name. Null when they cannot be listed.
    /// </summary>
    private static IReadOnlyList<string>? OtherChiefTeams(CliContext context, string? ownTeam)
    {
        if (context.Services?.Value is not { } graph)
        {
            return null;
        }

        try
        {
            var own = graph.Mailbox.PrincipalOf(Environment.ProcessId).Sessions.SelectMany(static s => s.Addresses)
                .Select(static a => a[(a.IndexOf('@', StringComparison.Ordinal) + 1)..]).Append(ownTeam ?? string.Empty).ToHashSet(StringComparer.Ordinal);
            return [.. TopTeams(graph).Where(t => t.Live && !own.Contains(t.Team)).Select(static t => t.Team).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sends <paramref name="text"/> as one note to the Orchestrator of every other live chief team, through <c>ah msg send</c>, adds who
    /// was told (and who could not be) to <paramref name="row"/>, and returns the lines that say so to the caller. Nothing here undoes or holds the change.
    /// </summary>
    private static List<string> Tell(CliContext context, Lead lead, string text, JsonObject row)
    {
        var lines = new List<string>();
        var told = new JsonArray();
        row["told"] = told;
        if (OtherChiefTeams(context, lead.Team) is not { } others)
        {
            row["not_told"] = "other teams could not be listed";
            lines.Add("other teams could not be listed; nobody was told");
            return lines;
        }

        var failed = new JsonArray();
        foreach (var to in others.Select(static t => $"orchestrator@{t}"))
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = 1;
            try
            {
                code = Msg.MsgVerb.Run(context, ["send", to, "--text", text.Length > 1000 ? text[..1000] : text, .. lead.From is { } from ? new[] { "--from", from } : []], stdout, stderr);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                stderr.Write(e.Message);
            }

            if (code == 0)
            {
                told.Add(to);
            }
            else
            {
                failed.Add(to);
                lines.Add($"not told: {to} ({stderr.ToString().Split('\n')[0].Trim()})");
            }
        }

        if (failed.Count > 0)
        {
            row["not_told"] = failed;
        }

        if (others.Count > 0)
        {
            lines.Insert(0, string.Create(CultureInfo.InvariantCulture, $"shared with {others.Count} other chief team{(others.Count == 1 ? string.Empty : "s")}: {string.Join(", ", others)}; told: {(told.Count == 0 ? "nobody" : string.Join(", ", told.Select(static t => t.AsString())))}"));
        }

        return lines;
    }

    /// <summary>The teams visible from here that are no lane: their record has no <c>parent</c>.</summary>
    private static IEnumerable<Ah.Mesh.VisibleTeam> TopTeams(Composition.ServiceGraph graph) =>
        graph.Mailbox.VisibleTeams(graph.Callers.RequestContext(Directory.GetCurrentDirectory())).Where(static t => t.Data.Member("parent") is not { IsMap: true });

    /// <summary>The default pool's level facts: what <c>status</c> and <c>level</c> both print first.</summary>
    /// <remarks>
    /// The numbers are what the pool files hold, which is what a run gets. <c>Setter</c> is the level row when it and the pool both
    /// have a level; <c>Changes</c> are this pool's change rows; <c>RecordNote</c> says when the record differs from the pool or cannot be read.
    /// </remarks>
    private sealed record PoolFacts(int Capacity, int? Live, int Base, string BaseFrom, int? RunCap, string RunCapFrom, int Free, IReadOnlyList<JsonObject> Changes, JsonObject? Setter, string? RecordNote);

    private static PoolFacts Pool(CliContext context, Ah.Abstractions.IFileReader files, DateTimeOffset now)
    {
        var root = WatchModule.SlotsRoot(context.Env);
        var bucket = WatchModule.BucketStatusOf(files, context.Env, Ah.Platform.PlatformModule.CreateProcessTable(context.Runner), now.ToUnixTimeMilliseconds(), 3600 * 1000);
        var (baseTokens, baseFrom) = BaseCapacity(context.Env);
        var live = PoolNumber(files, Path.Combine(root, LevelFile));
        var capacity = live ?? (bucket.Capacity > 0 ? bucket.Capacity : baseTokens);
        var (runCap, runCapFrom) = RunCap(files, root, capacity);
        var changes = new List<JsonObject>();
        JsonObject? setter = null;
        string? note;
        var home = context.Env.AhHome;
        if (Composition.StallStore.TryRead(home, Composition.StallStore.TestLevel(root), out var stored) && Composition.StallStore.TryReadPrefix(home, Composition.StallStore.TestChangePrefix, out var rows))
        {
            changes.AddRange(rows
                .Select(static r => JsonText.TryParse(System.Text.Encoding.UTF8.GetBytes(r), out var row) && row.IsMap ? row.AsObject() : null)
                .OfType<JsonObject>().Where(r => Text(r, "pool") == root));
            var record = LevelOf(stored);
            setter = live is not null && record?.Tokens is not null ? record.Doc : null;
            // a test-mode home is never reconciled, so there the pool is whatever the test wrote
            note = record is null || context.Env.TestMode || (record.Tokens, record.RunCap) == PoolFiles(files, root)
                ? null
                : $"the record differs from the pool (recorded: tokens {Shown(record.Tokens, "base")}, run cap {record.RunCap ?? "default"}); the next `ah test run` corrects the pool";
        }
        else
        {
            note = $"the level record cannot be read ({Composition.StallStore.Unreadable(home)}); these are the pool's own facts";
        }

        return new PoolFacts(capacity, live, baseTokens, baseFrom, runCap, runCapFrom, Math.Max(0, capacity - bucket.HeldTokens), changes, setter, note);
    }

    /// <summary>The capacity line, the limiter-off line for a caller that has it off, and who set a live level.</summary>
    private static IEnumerable<string> LevelLines(CliContext context, PoolFacts p)
    {
        var cap = p.RunCap is { } c ? string.Create(CultureInfo.InvariantCulture, $"{c}") : "none";
        var source = p.Live is null ? string.Empty : "live level; ";
        yield return string.Create(CultureInfo.InvariantCulture, $"test tokens: {p.Capacity}, {p.Free} free ({source}base {p.Base}, {p.BaseFrom}; run cap {cap}, {p.RunCapFrom})");
        if (context.Env.TestLimiterOff)
        {
            yield return "the limiter is off for this caller (AH_TEST_SLOTS=0 or AH_TEST_TOKENS=0)";
        }

        if (p.Setter is { } setter)
        {
            var why = Text(setter, "why") is { Length: > 0 } w ? ": " + w : string.Empty;
            yield return $"  level set by {Text(setter, "by")} at {At(setter)}{why}";
        }
    }

    private static string Text(JsonObject row, string key) => row.Get(key) is { IsText: true } t ? t.AsString() : string.Empty;

    private static string At(JsonObject row) =>
        row.Get("at") is { IsNumber: true } n ? Ah.Core.Time.Timestamps.ToIsoString(DateTimeOffset.FromUnixTimeSeconds((long)n.AsNumber())) : "?";

    /// <summary>One row of the pool's change record as a line of <c>status</c>.</summary>
    private static string ChangeLine(JsonObject row)
    {
        string Side(string side, string key, string absent) =>
            row.Get(side) is { IsMap: true } s ? s.AsObject().Get(key) switch
            {
                { IsNumber: true } n => ((long)n.AsNumber()).ToString(CultureInfo.InvariantCulture),
                { IsText: true } t => t.AsString(),
                _ => absent,
            } : absent;
        var what = Text(row, "kind") == "prio"
            ? $"priority of {Text(row, "label")} (pid {(row.Get("pid") is { IsNumber: true } p ? ((long)p.AsNumber()).ToString(CultureInfo.InvariantCulture) : "?")}) {Text(row, "old")} → {Text(row, "new")}"
            : $"level {Side("old", "tokens", "base")} → {Side("new", "tokens", "base")}, run cap {Side("old", "run_cap", "default")} → {Side("new", "run_cap", "default")}";
        var why = Text(row, "why") is { Length: > 0 } w ? "; why: " + w : string.Empty;
        var told = row.Get("told") is { IsArray: true } a && a.AsArray().Count > 0 ? "; told " + string.Join(", ", a.AsArray().Select(static v => v.AsString())) : string.Empty;
        return $"  {At(row)} {Text(row, "who")}: {what}{why}{told}";
    }

    /// <summary>
    /// <c>ah test status [--json]</c>: the default test pool as it is now (capacity, base, run cap, free tokens, each holder, each waiter in
    /// grant order) and one line per named pool that has a live record. Reads only: it takes no lock and reaps nothing.
    /// </summary>
    private static int Status(CliContext context, string[] rest, TextWriter stdout, TextWriter stderr)
    {
        if (rest is not ([] or ["--json"]))
        {
            stderr.WriteLine("ah test status: usage: ah test status [--json]");
            return 2;
        }

        var io = context.Services?.Value.Io ?? Ah.Platform.PlatformModule.CreateIo(null);
        var table = Ah.Platform.PlatformModule.CreateProcessTable(context.Runner);
        var nowMs = (double)io.Clock.UtcNow.ToUnixTimeMilliseconds();
        var records = WatchModule.SlotRecords(io.Files, context.Env, table, static _ => []);
        var p = Pool(context, io.Files, io.Clock.UtcNow);
        var recent = p.Changes.TakeLast(5).ToList();
        if (p.RecordNote is { } note)
        {
            stderr.WriteLine("ah test status: " + note);
        }

        var others = OtherChiefTeams(context, null);
        var holders = records.Where(static r => r.State.Pool == "test" && !r.State.Waiting).OrderBy(static r => r.State.SinceMs).ToList();
        var waiters = records.Where(static r => r.State.Pool == "test" && r.State.Waiting).OrderBy(static r => r.State.Ahead).ToList();
        var pools = records.Where(static r => r.State.Pool != "test").GroupBy(static r => r.State.Pool, StringComparer.Ordinal).OrderBy(static g => g.Key, StringComparer.Ordinal).ToList();
        long Seconds(double ms) => (long)Math.Max(0, ms / 1000);

        if (rest.Length == 1)
        {
            var held = new JsonArray();
            held.AddRange(holders.Select(r => (JsonValue)new JsonObject
            {
                ["label"] = r.Label, ["pid"] = r.Pid, ["tokens"] = r.State.Tokens, ["held_s"] = Seconds(nowMs - r.State.SinceMs), ["waited_s"] = Seconds(r.State.WaitedMs),
            }));
            var queued = new JsonArray();
            queued.AddRange(waiters.Select(r => (JsonValue)new JsonObject
            {
                ["position"] = r.State.Ahead + 1, ["label"] = r.Label, ["pid"] = r.Pid, ["tokens"] = r.State.Tokens, ["priority"] = r.Priority, ["waiting_s"] = Seconds(nowMs - r.State.SinceMs),
            }));
            var named = new JsonArray();
            named.AddRange(pools.Select(static g => (JsonValue)new JsonObject
            {
                ["pool"] = g.Key, ["capacity"] = g.First().State.Capacity, ["held"] = g.Where(static r => !r.State.Waiting).Sum(static r => r.State.Tokens), ["waiting"] = g.Count(static r => r.State.Waiting),
            }));
            var changes = new JsonArray();
            changes.AddRange(recent.Select(static r => (JsonValue)r));
            var setter = p.Setter;
            var chiefs = new JsonArray();
            chiefs.AddRange((others ?? []).Select(static t => (JsonValue)t));
            stdout.Write(JsonText.Stringify(new JsonObject
            {
                ["capacity"] = p.Capacity, ["source"] = p.Live is null ? "base" : "live", ["set_by"] = setter is null ? JsonValue.Null : Text(setter, "by"),
                ["set_at"] = setter is null ? JsonValue.Null : At(setter), ["why"] = setter is null ? JsonValue.Null : Text(setter, "why"),
                ["base"] = p.Base, ["base_from"] = p.BaseFrom, ["run_cap"] = p.RunCap is { } n ? n : JsonValue.Null, ["run_cap_from"] = p.RunCapFrom,
                ["free"] = p.Free, ["limiter_off"] = context.Env.TestLimiterOff, ["holders"] = held, ["waiters"] = queued, ["pools"] = named, ["others"] = others is null ? JsonValue.Null : chiefs, ["changes"] = changes,
            }, 0) + "\n");
            return 0;
        }

        foreach (var line in LevelLines(context, p))
        {
            stdout.WriteLine(line);
        }

        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"holders: {holders.Count}"));
        foreach (var r in holders)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {r.Label} (pid {r.Pid}): {r.State.Tokens} tokens, held {Age(Seconds(nowMs - r.State.SinceMs))}, waited {Age(Seconds(r.State.WaitedMs))}"));
        }

        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"waiters: {waiters.Count}"));
        foreach (var r in waiters)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {r.State.Ahead + 1}. {r.Label} (pid {r.Pid}): wants {r.State.Tokens} tokens, priority {r.Priority}, waiting {Age(Seconds(nowMs - r.State.SinceMs))}"));
        }

        foreach (var g in pools)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"pool {g.Key}: {g.First().State.Capacity} tokens, {g.Where(static r => !r.State.Waiting).Sum(static r => r.State.Tokens)} held, {g.Count(static r => r.State.Waiting)} waiting"));
        }

        stdout.WriteLine("other chief teams: " + (others is null ? "could not be listed" : others.Count == 0 ? "none" : string.Join(", ", others)));
        if (recent.Count > 0)
        {
            stdout.WriteLine("changes:");
            foreach (var row in recent)
            {
                stdout.WriteLine(ChangeLine(row));
            }
        }

        return 0;
    }

    /// <summary>A duration as the bucket's script prints one: <c>45s</c>, <c>2m5s</c>, <c>1h3m</c>.</summary>
    private static string Age(long s) =>
        s >= 3600 ? FormattableString.Invariant($"{s / 3600}h{s % 3600 / 60}m") : s >= 60 ? FormattableString.Invariant($"{s / 60}m{s % 60}s") : FormattableString.Invariant($"{s}s");

    /// <summary>The default pool's base capacity for this caller, as <c>tests/lib-tokens.sh</c> works it out, and where it comes from.</summary>
    private static (int Tokens, string From) BaseCapacity(Ah.Abstractions.IAhEnvironment env)
    {
        foreach (var name in new[] { "AH_TEST_TOKENS", "AH_TEST_SLOTS" })
        {
            if (env.GetVariable(name) is { Length: > 0 } text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
            {
                return (n, name);
            }
        }

        return (Math.Max(2, Environment.ProcessorCount - 2), "default");
    }

    /// <summary>The first line of a pool file when it is a positive integer with no leading zero; null otherwise.</summary>
    private static int? PoolNumber(Ah.Abstractions.IFileReader files, string file) =>
        PoolLine(files, file) is { Length: > 0 } text && text[0] != '0' && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string? PoolLine(Ah.Abstractions.IFileReader files, string file) =>
        files.Exists(file) ? files.ReadText(file).Split('\n')[0].Trim() : null;

    /// <summary>The most tokens one run may take in a bucket of <paramref name="capacity"/>, as <c>tests/lib-tokens.sh</c> works it out: null when the cap is <c>none</c>.</summary>
    private static (int? Cap, string From) RunCap(Ah.Abstractions.IFileReader files, string root, int capacity)
    {
        var file = Path.Combine(root, "run-cap");
        if (PoolNumber(files, file) is { } set)
        {
            return (Math.Min(set, capacity), "set");
        }

        return PoolLine(files, file) == "none" ? (null, "set") : (DefaultRunCap(capacity), "default");
    }

    /// <summary>The run cap of a bucket of <paramref name="capacity"/> when none is set: three quarters, at least 2, never above the capacity.</summary>
    private static int DefaultRunCap(int capacity) => Math.Min(capacity, Math.Max(2, 3 * capacity / 4));

    /// <summary>What <c>bin/ah-test-run</c> sets in the command it runs under a grant of the default pool, in every home: a run that sees it is nested. Not a test-only name.</summary>
    private const string HeldMarker = "AH_TEST_SLOT_HELD";

    private static int Exec(CliContext context, string[] rest, TextWriter stderr)
    {
        // The default pool's level files are a copy of the level row; a reboot or a cleaned temporary directory loses them. A run
        // of the default pool makes them equal to the row first; a named pool has no level and a nested run takes no tokens.
        if (!context.Env.TestMode && context.Env.GetVariable("AH_SLOT_POOL") is not { Length: > 0 } && context.Env.GetVariable(HeldMarker) != "1")
        {
            try
            {
                if (context.Services?.Value is { } g)
                {
                    Reconcile(context.Env, g, WatchModule.SlotsRoot(context.Env));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // the run goes ahead on what the pool holds
            }
        }

        var plugin = PluginResolver.Resolve(context.Env, BuildInfo.PluginName, PluginResolver.StampRoot(context.Env, BuildInfo.PluginName), PluginRootOption.Requested);
        if (plugin is null)
        {
            stderr.WriteLine("ah test run: the plugin that ships bin/ah-test-run was not found");
            return 1;
        }

        var script = Path.Combine(plugin.Root, "bin", "ah-test-run");
        if (!File.Exists(script))
        {
            stderr.WriteLine($"ah test run: {script} not found; the plugin install is incomplete");
            return 1;
        }

        context.Exec.Exec([script, .. rest]);
        return 1;
    }

    private static int Plan(CliContext context, string[] rest, TextWriter stdout, TextWriter stderr)
    {
        int? capacity = null;
        int? tokens = null;
        var check = false;
        var cwd = Directory.GetCurrentDirectory();
        var i = 0;
        for (; i < rest.Length && rest[i] != "--"; i++)
        {
            var value = i + 1 < rest.Length ? rest[i + 1] : null;
            switch (rest[i])
            {
                case "--check":
                    check = true;
                    break;
                case "--capacity" when value is not null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b >= 1:
                    capacity = b;
                    i++;
                    break;
                case "--tokens" when value is not null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var k) && k >= 1:
                    tokens = k;
                    i++;
                    break;
                case "--cwd" when value is not null:
                    cwd = value;
                    i++;
                    break;
                default:
                    stderr.WriteLine($"ah test plan: unexpected {rest[i]}");
                    return 2;
            }
        }

        if (i >= rest.Length - 1 || (!check && capacity is null))
        {
            stderr.WriteLine("ah test plan: usage: ah test plan --capacity B [--tokens k] [--cwd dir] -- <command…> | ah test plan --check [--cwd dir] -- <command…>");
            return 2;
        }

        var argv = rest[(i + 1)..];
        if (check)
        {
            return Check(context, cwd, argv, stderr);
        }

        var cap = capacity!.Value;
        var plan = WatchModule.PlanTestRun(context.Env.HomeDirectory, cwd, argv, cap, tokens is { } t ? Math.Min(t, cap) : null, context.Env.GetVariable, dir => context.Services?.Value.Trust.IsTrusted(Ah.Abstractions.TrustFile.HierarchyDirs, dir) == true);
        stdout.Write($"row\t{plan.Row ?? "-"}\n");
        stdout.Write(string.Create(CultureInfo.InvariantCulture, $"tokens\t{plan.Tokens}\n"));
        if (plan.Elastic)
        {
            stdout.Write("elastic\t1\n");
        }

        foreach (var (name, value) in plan.Env.Where(static e => !HasBreak(e.Value)))
        {
            stdout.Write($"env\t{name}\t{value}\n");
        }

        if (plan.Argv is { } changed && !changed.Any(HasBreak))
        {
            foreach (var word in changed)
            {
                stdout.Write($"arg\t{word}\n");
            }
        }

        return 0;
    }

    /// <summary>Exit code for a command form that is wrong (EX_USAGE): a team member's whole-project test run.</summary>
    internal const int WrongForm = 64;

    /// <summary>Runs only the test-scope check: 0 when the command may run, <see cref="WrongForm"/> with the refusal on stderr when not.</summary>
    private static int Check(CliContext context, string cwd, string[] argv, TextWriter stderr)
    {
        var refusal = WatchModule.TestScopeRefusal(context.Env.HomeDirectory, cwd, argv, () => CallerRoleClass(context, cwd), () => Bucket(context));
        if (refusal is null)
        {
            return 0;
        }

        stderr.WriteLine(refusal);
        return WrongForm;
    }

    /// <summary>The default test bucket now; null when the limiter is off (<c>AH_TEST_SLOTS=0</c> or <c>AH_TEST_TOKENS=0</c>).</summary>
    private static BucketStatus? Bucket(CliContext context)
    {
        if (context.Env.TestLimiterOff)
        {
            return null;
        }

        var io = context.Services?.Value.Io ?? Ah.Platform.PlatformModule.CreateIo(null);
        return WatchModule.BucketStatusOf(io.Files, context.Env, Ah.Platform.PlatformModule.CreateProcessTable(context.Runner), io.Clock.UtcNow.ToUnixTimeMilliseconds(), 3600 * 1000);
    }

    /// <summary>
    /// The role class of the team member the member marker names (<c>AH_MEMBER_NAME</c>, with its team file in <c>WRANGL_TEAM_FILE</c>); null with
    /// no marker; <see cref="WatchModule.UnknownRoleClass"/> when the marker names a member whose team or role cannot be found.
    /// </summary>
    private static TestCaller? CallerRoleClass(CliContext context, string cwd)
    {
        if (context.Env.GetVariable(Ah.Mesh.MeshModule.MemberMarkerEnv) is not { Length: > 0 } member)
        {
            return null;
        }

        if (context.Services?.Value is not { } graph
            || context.Env.GetVariable("WRANGL_TEAM_FILE") is not { Length: > 0 } teamFile || !Path.IsPathRooted(teamFile))
        {
            return WatchModule.TestCallerOf(null);
        }

        var dir = Path.GetDirectoryName(teamFile) ?? string.Empty;
        var home = Path.GetFileName(dir) == "teams" ? Path.GetDirectoryName(dir) ?? dir : dir;
        var env = graph.Roster.EnvTeamFileFor([home], teamFile);
        if (!env.IsMap || env.AsObject().Get("invalid") is not null || env.AsObject().Get("teamName") is not { IsText: true } team)
        {            return WatchModule.TestCallerOf(null);
        }

        var homes = env.AsObject().Get("home") is { IsText: true } h ? new[] { home, h.AsString() } : [home];
        var resolved = graph.Config.ResolveConfig(cwd, new Ah.Config.ResolveOptions());
        // The team row (the store once it holds the teams, else the file) names the role; the grants record is the fallback.
        var teamRole = graph.Roster.ReadTeamFileAt(teamFile).Member("members") is { IsArray: true } rows
            ? rows.AsArray().Where(r => r.IsMap && r.Member("name") is { IsText: true } n && n.AsString() == member)
                .Select(r => r.Member("role") is { IsText: true } role ? role.AsString() : null).FirstOrDefault()
            : null;
        return WatchModule.TestCallerOf(Ah.Config.ConfigModule.MemberRole(Ah.Config.ConfigModule.CreateWorktreeGrants(graph.Io.Files, context.Env), homes, team.AsString(), member, resolved, teamRole));
    }

    private static bool HasBreak(string s) => s.Contains('\n', StringComparison.Ordinal) || s.Contains('\t', StringComparison.Ordinal);
}
