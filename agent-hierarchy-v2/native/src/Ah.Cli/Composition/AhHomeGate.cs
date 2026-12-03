using Ah.Abstractions;
using Ah.Config;
using Ah.Platform;

namespace Ah.Cli.Composition;

/// <summary>
/// Whether the state home may be used, asked once at the entry of a hook or a verb and before anything is built over it. The
/// default home is always fine; any other home outside test mode must be one the user trusted from a terminal. The trust file is
/// read from the passwd-derived default home only, by the one trust store.
/// </summary>
internal static class AhHomeGate
{
    private const string InSessionAdvice = "Ask the user to trust this home from a terminal, or to unset AH_HOME.";

    /// <summary>The verdict for <paramref name="environment"/>. Never throws for a state the rule refuses.</summary>
    internal static AhHomeVerdict Check(IAhEnvironment environment, IFileReader files, uint? uid)
    {
        var trust = ConfigModule.CreateTrustStore(
            files,
            () => ConfigModule.TrustHome(environment),
            () => uid);
        return PlatformModule.CheckAhHome(environment, files, path => trust.IsTrusted(TrustFile.Homes, path));
    }

    /// <summary>What the caller does about a home refused for <c>AH_TEST</c>: trusting a home or unsetting <c>AH_HOME</c> would not help.</summary>
    private static string TestFlagAdvice(string? configuredTest) =>
        $"AH_TEST is {Ah.Core.Text.SafeText.Render(configuredTest)}. Unset AH_TEST, or set AH_TEST=1 and AH_HOME to a directory under a new /tmp/ahprobe.<letters and digits> directory.";

    /// <summary>The text a model may read: the reason and what the user does, with no command and no path built into one.</summary>
    internal static string InSession(AhHomeVerdict verdict, string? configuredTest) =>
        $"ah: {verdict.Reason}, so ah did not run. {(verdict.RefusedForTestFlag ? TestFlagAdvice(configuredTest) : InSessionAdvice)}";

    /// <summary>
    /// The text for a verb's standard error. A model can read standard error when it is not a terminal, so only a terminal gets the
    /// line that trusts the home, with the path control-stripped and capped; anything else gets the in-session text. A home refused
    /// for <c>AH_TEST</c> gets the same advice on both, on a line of its own on a terminal.
    /// </summary>
    internal static string ForStandardError(AhHomeVerdict verdict, string? configuredHome, string? configuredTest, bool standardErrorIsTerminal)
    {
        if (!standardErrorIsTerminal)
        {
            return InSession(verdict, configuredTest);
        }

        var text = $"ah: {verdict.Reason}, so ah did not run.";
        if (verdict.RefusedForTestFlag)
        {
            return $"{text}\n{TestFlagAdvice(configuredTest)}";
        }

        return configuredHome is { Length: > 0 } && configuredHome[0] == '/'
            ? $"{text}\nTrust it once, from this terminal:  ahd home trust {Ah.Core.Text.SafeText.Render(configuredHome)}\nor unset AH_HOME to use the default home."
            : $"{text}\nUnset AH_HOME to use the default home.";
    }
}
