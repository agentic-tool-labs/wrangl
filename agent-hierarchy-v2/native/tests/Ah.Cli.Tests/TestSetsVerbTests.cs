using Ah.Abstractions;
using Ah.Cli.Composition;
using Ah.Cli.Verbs;
using Ah.Core.Json;
using Ah.Platform;
using Ah.TestKit;

namespace Ah.Cli.Tests;

/// <summary><c>ah test sets</c>: a repo's test sets are recorded once, and every work tree of the repo reads the same row.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class TestSetsVerbTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly CliContext _context;
    private readonly string _main;
    private readonly string _tree;
    private readonly string _other;

    public TestSetsVerbTests()
    {
        // a main checkout, one work tree of it, and a second repo, as git lays them out on disk
        _main = Path.Combine(_sandbox.Root, "r");
        _tree = Path.Combine(_sandbox.Root, "w");
        _other = Path.Combine(_sandbox.Root, "q");
        Directory.CreateDirectory(Path.Combine(_main, ".git", "worktrees", "w"));
        File.WriteAllText(Path.Combine(_main, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(_main, ".git", "worktrees", "w", "HEAD"), "ref: refs/heads/feat-w\n");
        File.WriteAllText(Path.Combine(_main, ".git", "worktrees", "w", "commondir"), "../..\n");
        File.WriteAllText(Path.Combine(_main, ".git", "worktrees", "w", "gitdir"), Path.Combine(_tree, ".git") + "\n");
        Directory.CreateDirectory(_tree);
        File.WriteAllText(Path.Combine(_tree, ".git"), "gitdir: " + Path.Combine(_main, ".git", "worktrees", "w") + "\n");
        Directory.CreateDirectory(Path.Combine(_other, ".git"));
        File.WriteAllText(Path.Combine(_other, ".git", "HEAD"), "ref: refs/heads/main\n");
        foreach (var checkout in new[] { _main, _tree, _other })
        {
            Directory.CreateDirectory(Path.Combine(checkout, ".claude", "ah2"));
        }

        var variables = new Dictionary<string, string?> { ["AH_TEST"] = "1", ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home };
        var env = new FakeEnv(_sandbox.Home, _sandbox.AhHome, variables, new PluginInfo(_sandbox.PluginRoot, "wrangl", "1.0.0", "1"));
        var runner = FakeRunner.KnowingSelf();
        var graph = ServiceGraph.Build(PlatformModule.CreateIo(null), env, runner, new FakeDaemonClient { Reply = _ => new DaemonReply(0, default, "down") });
        _context = new CliContext(env, new RecordingExec(), runner, "ahd", _sandbox.Executable("install/ahd"), _sandbox.Home, 501, null, new Lazy<ServiceGraph>(graph));
    }

    public void Dispose() => _sandbox.Dispose();

    private (int Code, string Out, string Err) Run(string cwd, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = TestVerb.Run(_context, ["sets", .. args, "--cwd", cwd], stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static string Commands(string json) => JsonText.Stringify(JsonText.Parse(json).Member("commands")!.Value, 0);

    [Fact]
    public void DefineShowReplaceAndDropAndAWorkTreeReadsTheMainCheckoutsRow()
    {
        // "--cwd" sits before "--" in a define: every word after "--" is a command
        (int Code, string Out, string Err) Define(string cwd, string name, params string[] commands)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = TestVerb.Run(_context, ["sets", "define", name, "--cwd", cwd, "--", .. commands], stdout, stderr);
            return (code, stdout.ToString(), stderr.ToString());
        }

        var first = Define(_tree, "full", "dotnet test a", "bash tests/x.sh");
        Assert.True(first.Code == 0, first.Err);
        Assert.Equal(string.Empty, first.Err);
        Assert.Equal("[\"dotnet test a\",\"bash tests/x.sh\"]", Commands(first.Out));
        Assert.Equal("user", JsonText.Parse(first.Out).Member("by")!.Value.AsString());

        // defined from the work tree, read from the main checkout: one row
        Assert.Equal(Commands(first.Out), Commands(Run(_main, "show", "full").Out));
        Assert.Equal(Commands(first.Out), Commands(Run(_tree, "show", "full").Out));
        Assert.Single(JsonText.Parse(Run(_main, "show").Out).AsArray());

        // the nearest inputs that must not match: a second repo has its own row, and a name never defined is empty with exit 0
        Assert.Empty(JsonText.Parse(Run(_other, "show").Out).AsArray());
        var unknown = Run(_main, "show", "quick");
        Assert.Equal(0, unknown.Code);
        Assert.Equal("[]", Commands(unknown.Out));

        // the same commands again: no warning; other commands: one warning naming the old ones and who recorded them, and the write happens
        Assert.Equal(string.Empty, Define(_main, "full", "dotnet test a", "bash tests/x.sh").Err);
        var replaced = Define(_main, "full", "dotnet test b");
        Assert.Equal(0, replaced.Code);
        Assert.Contains("replaced [\"dotnet test a\",\"bash tests/x.sh\"], recorded by user", replaced.Err, StringComparison.Ordinal);
        Assert.Equal("[\"dotnet test b\"]", Commands(Run(_tree, "show", "full").Out));

        // a second repo's define leaves the first repo's set alone
        Assert.Equal(0, Define(_other, "full", "make test").Code);
        Assert.Equal("[\"dotnet test b\"]", Commands(Run(_main, "show", "full").Out));

        Assert.Equal(0, Run(_tree, "drop", "full").Code);
        Assert.Equal("[]", Commands(Run(_main, "show", "full").Out));
        Assert.Equal("[\"make test\"]", Commands(Run(_other, "show", "full").Out));
        Assert.Equal(0, Run(_main, "drop", "never").Code);
    }

    [Theory]
    [InlineData("define", "bad/name", "--", "x")]
    [InlineData("define", "-x", "--", "x")]
    [InlineData("define", "full")]
    [InlineData("define", "full", "--")]
    [InlineData("show", "a", "b")]
    [InlineData("drop")]
    [InlineData("list")]
    public void NegativeAMalformedCallIsAUsageErrorAndWritesNothing(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(2, TestVerb.Run(_context, ["sets", "--cwd", _main, .. args], stdout, stderr));
        Assert.Empty(JsonText.Parse(Run(_main, "show").Out).AsArray());
    }

    [Fact]
    public void NegativeTheStallDomainStillRefusesAKeyBesideTheTestSetsPrefix()
    {
        var g = _context.Services!.Value;
        _ = Assert.Throws<IOException>(() => StallStore.Put(g, "test.sets:", "x"));
        _ = Assert.Throws<IOException>(() => StallStore.Put(g, "test.other:k", "x"));
    }

    /// <summary>adr-66: the level row and the change rows are written in process with the daemon down, and read back by key and by prefix.</summary>
    [Fact]
    public void ALevelRowAndItsChangeRowsRoundTripWithTheDaemonDownAndAKeyOutsideEveryPrefixIsStillRefused()
    {
        var g = _context.Services!.Value;
        var home = _context.Env.AhHome;
        var level = StallStore.TestLevel("/private/tmp/ahprobe.x/slots");
        StallStore.Put(g, level, "{\"tokens\":8,\"run_cap\":\"none\"}");
        var first = StallStore.TestChange(DateTimeOffset.FromUnixTimeSeconds(100));
        var second = StallStore.TestChange(DateTimeOffset.FromUnixTimeSeconds(100));
        StallStore.Put(g, second, "{\"n\":2}");
        StallStore.Put(g, first, "{\"n\":1}");

        Assert.True(StallStore.TryRead(home, level, out var stored));
        Assert.Equal("{\"tokens\":8,\"run_cap\":\"none\"}", stored);
        Assert.True(StallStore.TryReadPrefix(home, StallStore.TestChangePrefix, out var changes));
        Assert.Equal(["{\"n\":1}", "{\"n\":2}"], changes);

        // the nearest inputs that must not match: the bare prefixes, and a key one character off them
        _ = Assert.Throws<IOException>(() => StallStore.Put(g, "test.level:", "x"));
        _ = Assert.Throws<IOException>(() => StallStore.Put(g, StallStore.TestChangePrefix, "x"));
        _ = Assert.Throws<IOException>(() => StallStore.Put(g, "test.levels", "x"));
    }
}
