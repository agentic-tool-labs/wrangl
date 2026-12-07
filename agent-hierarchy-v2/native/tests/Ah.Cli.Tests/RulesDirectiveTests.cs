using System.Text.RegularExpressions;
using Ah.Abstractions;
using Ah.Cli.Verbs;
using Ah.Config;

namespace Ah.Cli.Tests;

/// <summary>
/// orch-seat S4: <c>ah rules directive</c> prints the seat's tool-mapping preamble, then exactly what <c>BuildOrchestratorDirective</c> returns,
/// then the index; and every Claude tool the directive names in backticks has a line in the preamble.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RulesDirectiveTests : IDisposable
{
    private readonly Sandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private string Project => Path.Combine(_sandbox.Root, "proj");

    /// <summary>The real plugin root of this checkout: the directive's identity comes from its agent files.</summary>
    private static string RealPluginRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "agents", "orchestrator.md")) && Directory.Exists(Path.Combine(dir.FullName, "native")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("no plugin root above " + AppContext.BaseDirectory);
    }

    private (CliContext Context, Composition.ServiceGraph Graph, IAhEnvironment Env) Compose(string config)
    {
        Directory.CreateDirectory(Path.Combine(Project, ".git"));
        Directory.CreateDirectory(Path.Combine(Project, ".claude", "ah2"));
        File.WriteAllText(Path.Combine(Project, ".claude", "ah2", "agent-hierarchy.json"), config);
        var env = new FakeEnv(
            _sandbox.Home,
            _sandbox.AhHome,
            new Dictionary<string, string?> { ["AH_HOME"] = _sandbox.AhHome, ["HOME"] = _sandbox.Home, ["AH_DAEMON"] = "off" },
            new PluginInfo(RealPluginRoot(), "wrangl", "1.0.0", "1"));
        var graph = Composition.ServiceGraph.Build(Ah.Platform.PlatformModule.CreateIo(null), env, new FakeRunner(), new Ah.TestKit.FakeDaemonClient());
        var context = new CliContext(env, new RecordingExec(), new FakeRunner(), "ah", _sandbox.Executable("install/ah"), _sandbox.Home, Ah.Platform.PlatformModule.CurrentUid(), Services: new Lazy<Composition.ServiceGraph>(graph));
        return (context, graph, env);
    }

    /// <summary>The same function the hook path's <c>session-directive</c> and <c>session-index</c> units call.</summary>
    private (string Directive, string Full, string Index) Expected(Composition.ServiceGraph graph, IAhEnvironment env)
    {
        var resolved = graph.Config.ResolveConfig(Project, new ResolveOptions(SessionId: null));
        var directive = ConfigModule.CreateDirectiveText(graph.Config, ConfigModule.CreateRoleContracts(graph.Config, graph.Io.Files, env), () => graph.Roster);
        var dir = graph.Config.HierarchyDir(Project);
        return (directive.BuildOrchestratorDirective(resolved, dir), directive.BuildDirective(resolved, null, dir), directive.BuildOrchestratorIndex(resolved));
    }

    private static (int Code, string Stdout, string Stderr) Run(CliContext context, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = RulesVerb.Run(context, args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void ThePrintIsThePreambleThenTheExactDirectiveThenTheIndex()
    {
        var (context, graph, env) = Compose("""{"version":1,"dispatch":"peers"}""");
        var expected = Expected(graph, env);

        var run = Run(context, "directive", "--cwd", Project);

        Assert.Equal(0, run.Code);
        Assert.Equal(Ah.Launch.LaunchModule.SeatPreamble + "\n" + expected.Directive + "\n" + expected.Index + "\n", run.Stdout);
        Assert.Equal(string.Empty, run.Stderr);
    }

    /// <summary>The drift check (Open risks): a new backticked tool name in the directive, in any dispatch mode, fails here until the preamble maps it.</summary>
    [Theory]
    [InlineData("peers")]
    [InlineData("prefer-peers")]
    [InlineData("prefer-subagents")]
    [InlineData("subagents")]
    public void EveryBacktickedClaudeToolTheDirectiveNamesHasALineInThePreamble(string mode)
    {
        var (_, graph, env) = Compose($$"""{"version":1,"dispatch":"{{mode}}"}""");
        Assert.Equal(mode, ConfigModule.DispatchMode(graph.Config.ResolveConfig(Project, new ResolveOptions(SessionId: null))));
        var expected = Expected(graph, env);

        var tools = Regex.Matches(expected.Full + "\n" + expected.Index, @"`([A-Z][A-Za-z0-9]+)(?:\([^`]*\))?`")
            .Select(m => m.Groups[1].Value).Distinct().ToList();

        Assert.NotEmpty(tools);
        Assert.All(tools, tool => Assert.True(
            Ah.Launch.LaunchModule.SeatPreamble.Contains($"`{tool}`", StringComparison.Ordinal) || Ah.Launch.LaunchModule.SeatPreamble.Contains($"`{tool}(", StringComparison.Ordinal),
            $"the directive names `{tool}` and the seat preamble does not map it"));
    }

    [Theory]
    [InlineData("subagents")]
    [InlineData("prefer-subagents")]
    public void ASubagentDispatchModeIsWarnedAheadOfThePreamble(string mode)
    {
        var (context, _, _) = Compose($$"""{"version":1,"dispatch":"{{mode}}"}""");

        var run = Run(context, "directive", "--cwd", Project);

        Assert.Equal(0, run.Code);
        Assert.StartsWith($"WARNING: dispatch is \"{mode}\" here;", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("\n" + Ah.Launch.LaunchModule.SeatPreamble + "\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativePreferPeersIsNotWarned()
    {
        var (context, _, _) = Compose("""{"version":1,"dispatch":"prefer-peers"}""");

        var run = Run(context, "directive", "--cwd", Project);

        Assert.Equal(0, run.Code);
        Assert.StartsWith(Ah.Launch.LaunchModule.SeatPreamble, run.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("directive", "--cwd")]
    [InlineData("directive", "extra")]
    [InlineData("directive", "--team", "x")]
    public void NegativeAMalformedDirectiveIsAUsageErrorAndPrintsNothing(params string[] args)
    {
        var (context, _, _) = Compose("""{"version":1}""");

        var run = Run(context, args);

        Assert.Equal(2, run.Code);
        Assert.Equal(string.Empty, run.Stdout);
    }
}
