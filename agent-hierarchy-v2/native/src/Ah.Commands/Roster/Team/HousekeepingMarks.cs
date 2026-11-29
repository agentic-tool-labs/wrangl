using Ah.Abstractions;
using Ah.Core.Text;

namespace Ah.Commands;

/// <summary>
/// The housekeeping re-plan marks (spec housekeeping Amendment 5): the mtime of <c>&lt;team home&gt;/housekeeping-replan-&lt;component&gt;</c>.
/// Raising one is a touch with every error swallowed; it never blocks and never changes the raiser's output or exit code.
/// </summary>
internal static class HousekeepingMarks
{
    internal const string Scratch = "scratch";

    internal const string Streams = "streams";

    /// <summary>The component name of a team home's work-tree plan: <c>worktrees-</c> and 16 hex of the repo's real path.</summary>
    internal static string Worktrees(IFileReader files, string teamHome)
    {
        var repo = RepoOf(teamHome);
        var real = RealPathResolver.ThroughLongestExistingPrefix(files, repo.TrimEnd('/')) ?? repo;
        return "worktrees-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(real)))[..16];
    }

    /// <summary>The repo a team home's work-tree plan is about: the main checkout the home belongs to (never a linked tree), else the home itself.</summary>
    internal static string RepoOf(string teamHome) => AhPaths.RepoRootOf(teamHome) ?? teamHome;

    internal static string PathOf(string teamHome, string component) => Path.Combine(teamHome, "housekeeping-replan-" + component);

    /// <summary>Touches each of <paramref name="components"/>' marks under <paramref name="teamHome"/>; never throws.</summary>
    internal static void Raise(string teamHome, params string[] components)
    {
        foreach (var component in components)
        {
            try
            {
                var path = PathOf(teamHome, component);
                using (File.Open(path, FileMode.OpenOrCreate, FileAccess.Write))
                {
                }

                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // a missed mark is covered by the 12 h catch-all
            }
        }
    }

    /// <summary>The marks a stream event raises: the team home's <c>streams</c> and its repo's <c>worktrees</c>.</summary>
    internal static void RaiseStream(RosterContext c)
    {
        try
        {
            Raise(c.TeamHome, Streams, Worktrees(c.Services.Files, c.TeamHome));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // never fails the verb that raised it
        }
    }
}
