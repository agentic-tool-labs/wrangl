using System.Security.Cryptography;
using System.Text.Json;
using Ah.Cli.Composition;
using Ah.Platform;

namespace Ah.Cli.Tests;

/// <summary>
/// The <c>trusted_homes</c> rows of <c>tests/contracts/home-predicate.json</c> through the state-home gate and the trust store: the
/// table the sh twin (<c>bin/ah-trust.sh</c>) is run against too, so the two verdicts cannot drift.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class TrustedHomesTableTests
{
    private static readonly string TablePath = FindTable();

    private static string FindTable()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "contracts", "home-predicate.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("tests/contracts/home-predicate.json was not found above " + AppContext.BaseDirectory);
    }

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        using var doc = JsonDocument.Parse(File.ReadAllText(TablePath));
        foreach (var c in doc.RootElement.GetProperty("trusted_homes").EnumerateArray())
        {
            data.Add(c.GetProperty("id").GetString()!);
        }

        return data;
    }

    private static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheTableRowGivesItsExpectedVerdict(string id)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(TablePath));
        var row = doc.RootElement.GetProperty("trusted_homes").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);
        var rand = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var root = "/tmp/ahprobe.t" + rand;
        Directory.CreateDirectory(root, OwnerOnly);
        var outside = "/var/tmp/outside.t" + rand;
        Directory.CreateDirectory(outside, OwnerOnly);
        var io = PlatformModule.CreateIo(null);
        var files = io.Files;
        string? Sub(string? s) => s?.Replace("$ROOT", root, StringComparison.Ordinal).Replace("$OUT", outside, StringComparison.Ordinal).Replace("$RAND", rand, StringComparison.Ordinal);
        string? Real(string? s) => s?.Replace("$ROOT", files.RealPath(root), StringComparison.Ordinal).Replace("$OUT", files.RealPath(outside), StringComparison.Ordinal).Replace("$RAND", rand, StringComparison.Ordinal);
        try
        {
            var passwd = Path.Combine(root, "pw");
            Directory.CreateDirectory(passwd);
            if (row.TryGetProperty("ops", out var ops))
            {
                foreach (var op in ops.EnumerateArray())
                {
                    var path = Sub(op.GetProperty("path").GetString())!;
                    switch (op.GetProperty("op").GetString())
                    {
                        case "mkdir":
                            Directory.CreateDirectory(path);
                            break;
                        case "write":
                            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                            var content = Sub(op.GetProperty("content").GetString())!;
                            if (op.TryGetProperty("pad_to", out var pad))
                            {
                                while (System.Text.Encoding.UTF8.GetByteCount(content) < pad.GetInt32())
                                {
                                    content += "#\n";
                                }

                                content = content[..pad.GetInt32()];
                            }

                            File.WriteAllText(path, content);
                            break;
                        case "symlink":
                            File.CreateSymbolicLink(path, Sub(op.GetProperty("target").GetString())!);
                            break;
                        case "chmod":
                            File.SetUnixFileMode(path, (UnixFileMode)Convert.ToInt32(op.GetProperty("mode").GetString(), 8));
                            break;
                        default:
                            throw new InvalidOperationException("unknown op in " + id);
                    }
                }
            }

            var vars = new Dictionary<string, string?>
            {
                ["AH_TEST"] = Text(row, "ah_test"),
                ["AH_HOME"] = Sub(Text(row, "ah_home")),
                ["HOME"] = outside + "/injected-home",
            };
            var uid = PlatformModule.CurrentUid();
            var env = PlatformModule.CreateEnvironment(n => vars.GetValueOrDefault(n), null, files, uid, () => passwd);

            var verdict = AhHomeGate.Check(env, files, uid);

            var expect = row.GetProperty("expect");
            Assert.Equal(expect.GetProperty("accepted").GetBoolean(), verdict.Accepted);
            var testMode = expect.TryGetProperty("test_mode", out var tm) && tm.GetBoolean();
            if (verdict.Accepted && !testMode && Text(expect, "home") is { } home)
            {
                Assert.Equal(Real(home), verdict.Home);
            }

            if (!verdict.Accepted && Text(expect, "reason") is { } reason)
            {
                Assert.Equal(reason, verdict.Reason);
            }
        }
        finally
        {
            File.SetUnixFileMode(root, OwnerOnly);
            Directory.Delete(root, true);
            Directory.Delete(outside, true);
        }
    }

    private const string NotExactlyOne = "AH_TEST is not exactly 1";
    private const string HomeNotSet = "AH_HOME is not set";
    private const string NotASandbox = "AH_HOME is not inside a /tmp/ahprobe.<letters and digits> directory that this user owns and that group and other cannot write";

    /// <summary>
    /// <c>AH_TEST</c>, <c>AH_HOME</c> and the reason of the refusal, null when the rule does not apply. <c>$ROOT</c> is a sandbox,
    /// <c>$GW</c> a group-writable one, <c>$OUT</c> is outside any sandbox and <c>$DEF</c> is the default home; <c>$OUT/other</c>
    /// and <c>$GW/ah</c> are trusted, <c>$OUT/h</c> is not.
    /// </summary>
    public static TheoryData<string?, string?, string?> TestFlagCases() => new()
    {
        { null, null, null },
        { "", null, null },
        { "0", null, null },
        { "0", "$OUT/h", null },
        { "1", "$ROOT/ah", null },
        { "1AH_HOME=$ROOT/ah-home", null, NotExactlyOne },
        { "true", null, NotExactlyOne },
        { "yes", "$DEF", NotExactlyOne },
        { " 1", null, NotExactlyOne },
        { "1 ", "$DEF", NotExactlyOne },
        { "11", "$ROOT/ah", NotExactlyOne },
        { "01", null, NotExactlyOne },
        { "2", "$OUT/h", NotExactlyOne },
        { "1", null, HomeNotSet },
        { "1", "", HomeNotSet },
        { "1", "   ", HomeNotSet },
        { "1", "$DEF", NotASandbox },
        { "1", "$OUT/other", NotASandbox },
        { "1", "$GW/ah", NotASandbox },
        { "1", "$OUT/h", NotASandbox },
        { "1", "rel/x", NotASandbox },
    };

    /// <summary>What a gated verb writes to standard error when the home is refused for <c>AH_TEST</c>; the advice is on its own line on a terminal.</summary>
    private static string Refusal(string why, string test) =>
        $"ah: AH_TEST is set but test mode does not hold: {why}, so ah did not run.{(Console.IsErrorRedirected ? " " : "\n")}AH_TEST is \"{test}\". Unset AH_TEST, or set AH_TEST=1 and AH_HOME to a directory under a new /tmp/ahprobe.<letters and digits> directory.\n";

    [Theory]
    [MemberData(nameof(TestFlagCases))]
    public void AGatedVerbIsRefusedWhenTheTestFlagIsSetAndTestModeDoesNotHold(string? ahTest, string? ahHome, string? why)
    {
        using var rig = new FlagRig();
        var test = rig.Sub(ahTest);

        var got = rig.Verb(test, ahHome, "gate");

        if (why is not null)
        {
            Assert.Equal((2, string.Empty, Refusal(why, test!)), got);
        }
        else if (test == "1")
        {
            // test mode: the same call without AH_TEST is refused, so there is nothing to compare with
            Assert.Equal((0, string.Empty), (got.Exit, got.Err));
        }
        else
        {
            Assert.Equal(rig.Verb(null, ahHome, "gate"), got);
            Assert.Equal(ahHome is null ? 0 : 2, got.Exit);
        }
    }

    [Theory]
    [InlineData("1AH_HOME=$ROOT/ah-home", null, NotExactlyOne)]
    [InlineData("1", null, HomeNotSet)]
    [InlineData("1", "$OUT/h", NotASandbox)]
    public void ARefusalForTheTestFlagStopsAGatedVerbLetsWhereAnswerAndLeavesAHookSilentWithNoRow(string ahTest, string? ahHome, string why)
    {
        using var rig = new FlagRig();
        var test = rig.Sub(ahTest)!;

        Assert.Equal((2, string.Empty, Refusal(why, test)), rig.Verb(test, ahHome, "gate"));
        Assert.Equal(0, rig.Verb(test, ahHome, "where").Exit);

        var (exit, output, rows) = rig.Hook(test, ahHome);
        Assert.Equal((0, string.Empty), (exit, output));
        // the recorder stands in for the hook-errors log: no row handed to it is the proof that none is written
        Assert.Empty(rows);
    }

    [Fact]
    public void OnATerminalTheTestFlagAdviceIsOnItsOwnLineAndNamesNoTrustCommand()
    {
        var verdict = new AhHomeVerdict(false, string.Empty, "AH_TEST is set but test mode does not hold: " + NotASandbox);

        var text = AhHomeGate.ForStandardError(verdict, "/var/tmp/h", "1", standardErrorIsTerminal: true);

        Assert.Equal(
            $"ah: AH_TEST is set but test mode does not hold: {NotASandbox}, so ah did not run.\nAH_TEST is \"1\". Unset AH_TEST, or set AH_TEST=1 and AH_HOME to a directory under a new /tmp/ahprobe.<letters and digits> directory.",
            text);
    }

    [Fact]
    public void NegativeOnATerminalAnotherRefusalKeepsItsTrustLine()
    {
        var verdict = new AhHomeVerdict(false, string.Empty, "AH_HOME is not the default home and is not trusted");

        var text = AhHomeGate.ForStandardError(verdict, "/var/tmp/h", "0", standardErrorIsTerminal: true);

        Assert.Equal(
            "ah: AH_HOME is not the default home and is not trusted, so ah did not run.\nTrust it once, from this terminal:  ahd home trust \"/var/tmp/h\"\nor unset AH_HOME to use the default home.",
            text);
    }

    [Fact]
    public void NegativeAnUntrustedHomeWithoutTheTestFlagStillLeavesItsOneHookErrorsRow()
    {
        using var rig = new FlagRig();

        var (exit, output, rows) = rig.Hook(null, "$OUT/h");

        Assert.Equal((0, string.Empty), (exit, output));
        Assert.Equal("ah: AH_HOME is not the default home and is not trusted, so ah did not run. Ask the user to trust this home from a terminal, or to unset AH_HOME.", Assert.Single(rows));
    }

    /// <summary>
    /// A passwd home outside any sandbox (so its default home is not a test-mode home), a sandbox, a group-writable sandbox, and a
    /// trusted and an untrusted home, with <c>ah</c> and a hook run in process over them.
    /// </summary>
    private sealed class FlagRig : IDisposable
    {
        private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private readonly string _root;
        private readonly string _groupWritable;
        private readonly string _outside;
        private readonly string _passwd;

        internal FlagRig()
        {
            var rand = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            _root = "/tmp/ahprobe.t" + rand;
            _groupWritable = "/tmp/ahprobe.g" + rand;
            _outside = "/var/tmp/outside.t" + rand;
            _passwd = _outside + "/pw";
            DefaultHome = _passwd + "/.claude/ah2";
            foreach (var dir in new[] { _root + "/ah", _groupWritable + "/ah", _outside + "/other", _outside + "/h", DefaultHome })
            {
                Directory.CreateDirectory(dir, OwnerOnly);
            }

            File.SetUnixFileMode(_root, OwnerOnly);
            File.SetUnixFileMode(_groupWritable, OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
            File.WriteAllText(DefaultHome + "/trusted-homes", $"{_outside}/other\n{_groupWritable}/ah\n");
            File.SetUnixFileMode(DefaultHome + "/trusted-homes", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        internal string DefaultHome { get; }

        internal string? Sub(string? s) => s?.Replace("$ROOT", _root, StringComparison.Ordinal).Replace("$GW", _groupWritable, StringComparison.Ordinal)
            .Replace("$OUT", _outside, StringComparison.Ordinal).Replace("$DEF", DefaultHome, StringComparison.Ordinal);

        private CliContext Context(string? test, string? ahHome)
        {
            var vars = new Dictionary<string, string?> { ["AH_TEST"] = test, ["AH_HOME"] = Sub(ahHome), ["HOME"] = _outside + "/injected-home" };
            var uid = PlatformModule.CurrentUid();
            var env = PlatformModule.CreateEnvironment(n => vars.GetValueOrDefault(n), null, PlatformModule.CreateIo(null).Files, uid, () => _passwd);
            return new CliContext(env, new RecordingExec(), new FakeRunner(), "ah", "/opt/ah", _passwd, uid);
        }

        internal (int Exit, string Out, string Err) Verb(string? test, string? ahHome, string verb)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exit = CliApp.Run([verb], Context(test, ahHome), stdout, stderr, []);
            return (exit, stdout.ToString(), stderr.ToString());
        }

        /// <summary>Runs the sessionstart hook over a recording log: its exit code, everything it printed, and the rows it logged.</summary>
        internal (int Exit, string Output, List<string> Rows) Hook(string? test, string? ahHome)
        {
            var log = new Rows();
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exit = Ah.Cli.Verbs.HookVerb.Run(Context(test, ahHome), ["sessionstart"], stdout, stderr, compose: c => HookComposition.Create(c) with { ErrorLog = log });
            return (exit, stdout.ToString() + stderr.ToString(), log.Messages);
        }

        public void Dispose()
        {
            foreach (var dir in new[] { _root, _groupWritable, _outside })
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }

        private sealed class Rows : Ah.Abstractions.IHookErrorLog
        {
            internal List<string> Messages { get; } = [];

            public void Log(string source, string message) => Messages.Add(message);

            public void Log(Ah.Abstractions.HookErrorRecord record) => Messages.Add(record.Message);
        }
    }
}
