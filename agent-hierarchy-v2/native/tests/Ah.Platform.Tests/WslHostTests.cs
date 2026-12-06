using System.Text;
using Ah.Abstractions;

namespace Ah.Platform.Tests;

/// <summary>ah2-1129/1131 §3.1-3.2: the WSL predicate reads only a variable and one file, and the Windows profile comes from cmd.exe only on WSL.</summary>
public sealed class WslHostTests
{
    private sealed class Runner(Func<IReadOnlyList<string>, string?> answer) : IProcessRunner
    {
        public List<string> Argvs { get; } = [];

        public ProcessResult Run(ProcessRequest request)
        {
            Argvs.Add(string.Join(' ', request.Argv));
            return answer(request.Argv) is { } stdout
                ? new ProcessResult(0, null, false, false, Encoding.UTF8.GetBytes(stdout), Array.Empty<byte>())
                : new ProcessResult(1, null, false, false, Array.Empty<byte>(), Array.Empty<byte>());
        }
    }

    private static string? Windows(IReadOnlyList<string> argv) => argv switch
    {
        [_, "/d", "/c", _] => "C:\\Users\\jim\r\nC:\\Users\\jim\\AppData\\Local\r\n",
        ["wslpath", "-u", "C:\\Users\\jim"] => "/mnt/c/Users/jim\n",
        ["wslpath", "-u", "C:\\Users\\jim\\AppData\\Local"] => "/mnt/c/Users/jim/AppData/Local\n",
        _ => null,
    };

    private static IWslHost Host(Dictionary<string, string> vars, Func<string, string?> read, Runner runner, bool linux, Func<string, bool>? exists = null) =>
        PlatformModule.CreateWslHost(n => vars.GetValueOrDefault(n), read, exists ?? (_ => false), runner, linux);

    [Fact]
    public void WslDistroNameOnLinuxIsWsl()
    {
        Assert.True(Host(new() { ["WSL_DISTRO_NAME"] = "Ubuntu" }, _ => null, new Runner(_ => null), linux: true).IsWsl);
    }

    [Fact]
    public void AMicrosoftKernelReleaseOnLinuxIsWsl()
    {
        Assert.True(Host([], p => p == "/proc/sys/kernel/osrelease" ? "5.15.153.1-Microsoft-standard-WSL2\n" : null, new Runner(_ => null), linux: true).IsWsl);
    }

    [Fact]
    public void MacOsIsNotWslAndReadsNoFileEvenWithTheVariableSet()
    {
        var reads = 0;
        var runner = new Runner(Windows);
        var host = Host(new() { ["WSL_DISTRO_NAME"] = "Ubuntu" }, _ => { reads++; return "microsoft"; }, runner, linux: false);

        Assert.False(host.IsWsl);
        Assert.Null(host.Profile);
        Assert.Equal(0, reads);
        Assert.Empty(runner.Argvs);
    }

    [Fact]
    public void PlainLinuxWithoutMicrosoftOrTheVariableIsNotWslAndRunsNothing()
    {
        var runner = new Runner(Windows);
        var host = Host([], _ => "6.8.0-45-generic\n", runner, linux: true);

        Assert.False(host.IsWsl);
        Assert.Null(host.HerdrAppExe);
        Assert.Empty(runner.Argvs);
    }

    [Fact]
    public void OnWslTheProfileComesFromCmdAndWslpathOnceAndFindsTheExe()
    {
        var runner = new Runner(Windows);
        var exe = "/mnt/c/Users/jim/AppData/Local/Programs/herdr-app/herdr-app.exe";
        var host = Host(new() { ["WSL_DISTRO_NAME"] = "Ubuntu", ["PATH"] = "/usr/bin" }, _ => null, runner, linux: true, exists: p => p == exe);

        Assert.Equal(new WindowsProfile("/mnt/c/Users/jim", "/mnt/c/Users/jim/AppData/Local"), host.Profile);
        Assert.Equal(exe, host.HerdrAppExe);
        Assert.Equal(3, runner.Argvs.Count);
        Assert.StartsWith("/mnt/c/Windows/System32/cmd.exe /d /c ", runner.Argvs[0], StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnexpandedVariableIsAFailure()
    {
        var runner = new Runner(argv => argv[1] == "/d" ? "C:\\Users\\jim\r\n%LOCALAPPDATA%\r\n" : Windows(argv));
        var host = Host(new() { ["WSL_DISTRO_NAME"] = "Ubuntu" }, _ => null, runner, linux: true);

        Assert.Null(host.Profile);
        Assert.Single(runner.Argvs);
    }

    [Fact]
    public void ACmdThatFailsGivesNoProfile()
    {
        Assert.Null(Host(new() { ["WSL_DISTRO_NAME"] = "Ubuntu" }, _ => null, new Runner(_ => null), linux: true).Profile);
    }
}
