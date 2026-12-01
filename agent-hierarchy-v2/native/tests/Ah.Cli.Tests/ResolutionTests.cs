using Ah.Cli.Delegation;

namespace Ah.Cli.Tests;

public sealed class ResolutionTests
{
    private static string Record(Sandbox sandbox, string name, string version, string scope, bool withMarker = true)
    {
        var path = Path.Combine(sandbox.Root, "cache", name, version);
        Directory.CreateDirectory(path);
        if (withMarker)
        {
            sandbox.Write($"cache/{name}/{version}/bin/ah-hook", "//\n");
        }

        return $"{{\"installPath\":\"{path}\",\"version\":\"{version}\",\"scope\":\"{scope}\"}}";
    }

    private static void Installed(Sandbox sandbox, string key, params string[] records) =>
        sandbox.Write("home/.claude/plugins/installed_plugins.json", $"{{\"plugins\":{{\"{key}\":[{string.Join(",", records)}]}}}}");

    private static ResolvedPlugin? Resolve(Harness harness) =>
        PluginResolver.Resolve(harness.Context.Env, "agent-hierarchy", null);

    [Fact]
    public void TheNewestRecordWithTheHookFileWinsOverANewerOneWithoutIt()
    {
        using var harness = new Harness();
        var older = Record(harness.Sandbox, "ah", "1.0.0", "user");
        var current = Record(harness.Sandbox, "ah", "1.2.0", "user");
        var missing = Record(harness.Sandbox, "ah", "2.0.0", "user", withMarker: false);
        Installed(harness.Sandbox, "agent-hierarchy@market", older, current, missing);

        var plugin = Resolve(harness);

        Assert.Equal(Path.Combine(harness.Sandbox.Root, "cache", "ah", "1.2.0"), plugin?.Root);
        Assert.Equal("installed", plugin?.Source);
    }

    [Fact]
    public void ADottedNumericCompareIsNotAStringCompare()
    {
        using var harness = new Harness();
        var nine = Record(harness.Sandbox, "ah", "1.9.0", "user");
        var ten = Record(harness.Sandbox, "ah", "1.10.0", "user");
        Installed(harness.Sandbox, "agent-hierarchy@market", ten, nine);

        Assert.EndsWith("1.10.0", Resolve(harness)?.Root);
    }

    [Fact]
    public void AProjectScopeRecordIsUsedOnlyWhenNoUserRecordSurvives()
    {
        using var harness = new Harness();
        var user = Record(harness.Sandbox, "ah", "1.0.0", "user");
        var project = Record(harness.Sandbox, "ah", "9.0.0", "project");
        Installed(harness.Sandbox, "agent-hierarchy@market", user, project);
        Assert.EndsWith("1.0.0", Resolve(harness)?.Root);

        var userWithoutMarker = Record(harness.Sandbox, "ah", "1.5.0", "user", withMarker: false);
        Installed(harness.Sandbox, "agent-hierarchy@market", userWithoutMarker, project);
        Assert.EndsWith("9.0.0", Resolve(harness)?.Root);
    }

    [Fact]
    public void ARecordOfAnotherPluginIsIgnored()
    {
        using var harness = new Harness();
        var other = Record(harness.Sandbox, "other", "9.0.0", "user");
        Installed(harness.Sandbox, "other-plugin@market", other);

        Assert.Null(Resolve(harness));
    }

    [Fact]
    public void TheInstallRecordIsReadFromTheConfiguredClaudeDirNotTheHomeOne()
    {
        using var harness = new Harness();
        Installed(harness.Sandbox, "agent-hierarchy@market", Record(harness.Sandbox, "ah", "9.0.0", "user"));
        var demo = Record(harness.Sandbox, "demo", "1.0.0", "user");
        harness.Sandbox.Write("demo-claude/plugins/installed_plugins.json", $"{{\"plugins\":{{\"agent-hierarchy@market\":[{demo}]}}}}");
        harness.Variables["CLAUDE_CONFIG_DIR"] = Path.Combine(harness.Sandbox.Root, "demo-claude");

        Assert.Equal(Path.Combine(harness.Sandbox.Root, "cache", "demo", "1.0.0"), Resolve(harness)?.Root);
    }

    [Fact]
    public void TheEnvironmentOverrideWinsOverAnInstalledRecord()
    {
        using var harness = new Harness();
        var installed = Record(harness.Sandbox, "ah", "1.0.0", "user");
        Installed(harness.Sandbox, "agent-hierarchy@market", installed);
        harness.Sandbox.InstallPlugin();
        harness.Variables["AH_PLUGIN_ROOT"] = harness.Sandbox.PluginRoot;
        harness.Variables["AH_TEST"] = "1";

        var plugin = Resolve(harness);

        Assert.Equal(harness.Sandbox.PluginRoot, plugin?.Root);
        Assert.Equal("env", plugin?.Source);
    }

    [Fact]
    public void AnOverrideWithoutTheHookFileIsIgnored()
    {
        using var harness = new Harness();
        Directory.CreateDirectory(harness.Sandbox.PluginRoot);
        harness.Variables["AH_PLUGIN_ROOT"] = harness.Sandbox.PluginRoot;
        harness.Variables["AH_TEST"] = "1";

        Assert.Null(Resolve(harness));
    }

    [Fact]
    public void TheStampsRootIsTheLastResort()
    {
        using var harness = new Harness();
        harness.Sandbox.InstallPlugin();

        var plugin = PluginResolver.Resolve(harness.Context.Env, "agent-hierarchy", harness.Sandbox.PluginRoot);

        Assert.Equal("stamp", plugin?.Source);
    }

    [Fact]
    public void AReleaseIsPreferredToItsPrereleaseWhicheverIsListedFirst()
    {
        using var harness = new Harness();
        var pre = Record(harness.Sandbox, "ah", "2.5.0-pre.1", "user");
        var release = Record(harness.Sandbox, "ah", "2.5.0", "user");
        Installed(harness.Sandbox, "agent-hierarchy@market", pre, release);
        Assert.EndsWith("2.5.0", Resolve(harness)?.Root);

        Installed(harness.Sandbox, "agent-hierarchy@market", release, pre);
        Assert.EndsWith("2.5.0", Resolve(harness)?.Root);
    }

    [Fact]
    public void AhDoctorRunsTheNewestInstalledRootsInstallerWhateverRootItRunsFrom()
    {
        using var harness = new Harness();
        harness.Sandbox.InstallPlugin(version: "1.0.0");
        harness.Variables["AH_PLUGIN_ROOT"] = harness.Sandbox.PluginRoot;
        harness.Variables["AH_TEST"] = "1";
        harness.Sandbox.Write("cache/wrangl/2.0.0/scripts/install.sh", "#!/bin/sh\n");
        Installed(harness.Sandbox, "wrangl@m", Record(harness.Sandbox, "wrangl", "2.0.0", "user"));

        var (code, _, _) = harness.Run("ah", "doctor", "--fix", "--restart-daemon");

        Assert.Equal(0, code);
        Assert.Equal(["/bin/bash", Path.Combine(harness.Sandbox.Root, "cache", "wrangl", "2.0.0", "scripts", "install.sh"), "--doctor", "--apply", "--restart-daemon"], harness.Exec.Argv);
    }

    [Theory]
    [InlineData("1.0.0", false)] // the record (2.0.0) has no installer: the caller's older root is the fallback
    [InlineData("9.0.0", true)] // a dev tree newer than every record runs its own script though the record has one
    public void AhDoctorRunsTheCallersRootWhenItIsNewerOrTheRecordHasNoInstaller(string callerVersion, bool recordHasInstaller)
    {
        using var sandbox = new Sandbox();
        sandbox.InstallPlugin(version: callerVersion);
        sandbox.Write("plugin/scripts/install.sh", "#!/bin/sh\n");
        Installed(sandbox, "wrangl@m", Record(sandbox, "wrangl", "2.0.0", "user"));
        if (recordHasInstaller)
        {
            sandbox.Write("cache/wrangl/2.0.0/scripts/install.sh", "#!/bin/sh\n");
        }

        var env = new FakeEnv(sandbox.Home, sandbox.AhHome, new Dictionary<string, string?> { ["HOME"] = sandbox.Home }, new Ah.Abstractions.PluginInfo(sandbox.PluginRoot, "wrangl", "1.0.0", "4"));
        var exec = new RecordingExec();
        var context = new CliContext(env, exec, new FakeRunner(), "ah", sandbox.Executable("install/ah"), sandbox.Home, 501);

        Assert.Throws<ExecCalled>(() => Ah.Cli.Verbs.InstallDoctorVerb.Run(context, [], new StringWriter(), new StringWriter()));

        Assert.Equal(["/bin/bash", Path.Combine(sandbox.PluginRoot, "scripts", "install.sh"), "--doctor"], exec.Argv);
    }

    [Fact]
    public void AhDoctorStartsTheInstallerWithTheFirstExecutableBashOnPath()
    {
        using var sandbox = new Sandbox();
        sandbox.InstallPlugin(version: "1.0.0");
        sandbox.Write("plugin/scripts/install.sh", "#!/bin/bash\n");
        var notExecutable = sandbox.Write("first/bash", "#!/bin/sh\n"); // nearest non-match: a file named bash that cannot be run
        var bash = sandbox.Executable("second/bash");
        var path = $"{Path.GetDirectoryName(notExecutable)}:{Path.GetDirectoryName(bash)}";
        var env = new FakeEnv(sandbox.Home, sandbox.AhHome, new Dictionary<string, string?> { ["HOME"] = sandbox.Home, ["PATH"] = path }, new Ah.Abstractions.PluginInfo(sandbox.PluginRoot, "wrangl", "1.0.0", "4"));
        var exec = new RecordingExec();
        var context = new CliContext(env, exec, new FakeRunner(), "ah", sandbox.Executable("install/ah"), sandbox.Home, 501);

        Assert.Throws<ExecCalled>(() => Ah.Cli.Verbs.InstallDoctorVerb.Run(context, [], new StringWriter(), new StringWriter()));

        Assert.Equal([bash, Path.Combine(sandbox.PluginRoot, "scripts", "install.sh"), "--doctor"], exec.Argv);
    }

    [Fact]
    public void AhDoctorFixDetachStartsTheRebuildFromTheNewestRootAndExecsNothing()
    {
        using var harness = new Harness();
        harness.Sandbox.InstallPlugin(version: "1.0.0");
        harness.Variables["AH_PLUGIN_ROOT"] = harness.Sandbox.PluginRoot;
        harness.Variables["AH_TEST"] = "1";
        harness.Sandbox.Write("cache/wrangl/2.0.0/scripts/install.sh", "#!/bin/sh\nexit 0\n");
        harness.Sandbox.Write("cache/wrangl/2.0.0/.claude-plugin/plugin.json", "{\"name\":\"wrangl\",\"version\":\"2.0.0\"}");
        Installed(harness.Sandbox, "wrangl@m", Record(harness.Sandbox, "wrangl", "2.0.0", "user"));
        harness.Sandbox.Write("home/.claude/ah2/install.json", $"{{\"version\":\"1.0.0\",\"contract\":0,\"plugin_root\":\"{harness.Sandbox.PluginRoot}\",\"auto_rebuild\":true,\"last_rebuild\":null}}");

        var (code, stdout, _) = harness.Run("ah", "doctor", "--fix", "--detach");

        Assert.Equal(0, code);
        Assert.Contains("rebuild started", stdout, StringComparison.Ordinal);
        Assert.Contains("run ah doctor again to see the result", stdout, StringComparison.Ordinal);
        Assert.Contains("\"version\":\"2.0.0\"", File.ReadAllText(Path.Combine(harness.Sandbox.AhHome, "install.json")), StringComparison.Ordinal);
        Assert.False(harness.Exec.Called);
    }

    [Theory]
    [InlineData("--restart-daemon")]
    [InlineData("--detach")]
    [InlineData("--fix", "--restart-daemon", "--detach")]
    [InlineData("--fixx")]
    public void AhDoctorFlagsOutsideItsUsageAreAUsageErrorAndRunNothing(params string[] flags)
    {
        using var harness = new Harness();

        var (code, _, stderr) = harness.Run(["ah", "doctor", .. flags]);

        Assert.Equal(2, code);
        Assert.Contains("usage: ah doctor", stderr, StringComparison.Ordinal);
        Assert.False(harness.Exec.Called);
    }

    [Theory]
    [InlineData("2.0.0", "2.0.0", "1.0.0", true)] // the binary at the newest, the root older
    [InlineData("2.0.0", "1.0.0", "2.0.0", true)] // the root at the newest, the binary older
    [InlineData("2.0.0", "2.0.0", "2.0.0", false)]
    [InlineData("2.0.0", "3.0.0", "3.0.0", false)] // a dev tree ahead of every record
    [InlineData(null, "1.0.0", "1.0.0", false)] // no record
    [InlineData("2.0.0", null, null, false)] // neither version known
    public void BehindIsTheBinaryOrTheRootOlderThanTheNewestRecord(string? newest, string? binary, string? root, bool behind) =>
        Assert.Equal(behind, PluginResolver.Behind(newest, binary, root));

    [Fact]
    public void ADogfoodBuildOfAPrereleaseBeatsThePrereleaseAndLosesToTheRelease()
    {
        using var harness = new Harness();
        var pre = Record(harness.Sandbox, "ah", "2.5.0-pre.1", "user");
        var build = Record(harness.Sandbox, "ah", "2.5.0-pre.1.10", "user");
        var older = Record(harness.Sandbox, "ah", "2.5.0-pre.1.9", "user");
        Installed(harness.Sandbox, "agent-hierarchy@market", pre, older, build);
        Assert.EndsWith("2.5.0-pre.1.10", Resolve(harness)?.Root);
    }
}
