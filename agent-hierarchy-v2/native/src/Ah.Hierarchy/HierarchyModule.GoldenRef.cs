using Ah.Abstractions;

namespace Ah.Hierarchy;

/// <summary>Whether golden resolved, and to what.</summary>
public enum GoldenRefState
{
    Unresolved,
    Valid,
    Invalid,
}

/// <summary>Golden: <c>Ref</c> is the ref it resolved to (or the invalid configured value), null when unresolved.</summary>
public sealed record GoldenRef(GoldenRefState State, string? Ref)
{
    /// <summary>The ref as text and a stream's record name it: <c>main</c> for a default <c>refs/heads/main</c>, a configured value as written. Never for git, where a tag of that name would win (b741).</summary>
    public string? Name { get; init; } = Ref;
}

/// <summary>
/// The one reader of golden, the release ref (moved from <c>BranchHygiene</c>, ah2-1177 Amendment 3): <c>stream-done</c> and a lane's
/// launch rules read it here.
/// </summary>
public static partial class HierarchyModule
{
    /// <summary>The git config key that overrides golden.</summary>
    public const string ReleaseRefKey = "ah.releaseRef";

    /// <summary>
    /// Golden, by the first rule that yields a commit: <c>git config ah.releaseRef</c> (set but unresolvable is invalid, no
    /// fallthrough), then <c>origin/HEAD</c>'s target, then <c>origin/main</c>, <c>origin/master</c>, then local <c>main</c>,
    /// <c>master</c>. Never fetches and never asks the remote.
    /// </summary>
    public static GoldenRef ReleaseRef(IProcessRunner runner, string root) =>
        ConfiguredReleaseRef(runner, root) ?? DefaultReleaseRef(runner, root);

    /// <summary>The default ref, by its full name: <see cref="ReleaseRef"/>'s rules after the <c>ah.releaseRef</c> override, as if it were not set.</summary>
    public static GoldenRef DefaultReleaseRef(IProcessRunner runner, string root)
    {
        var candidates = new List<string>();
        if (TreeGit(runner, root, "symbolic-ref", "-q", "refs/remotes/origin/HEAD") is { Ok: true } head && head.Stdout.Trim() is { Length: > 0 } target)
        {
            candidates.Add(target);
        }

        candidates.AddRange(["refs/remotes/origin/main", "refs/remotes/origin/master", "refs/heads/main", "refs/heads/master"]);
        foreach (var candidate in candidates)
        {
            if (RefResolves(runner, root, candidate))
            {
                return new GoldenRef(GoldenRefState.Valid, candidate) { Name = ShortRef(candidate) };
            }
        }

        return new GoldenRef(GoldenRefState.Unresolved, null);
    }

    /// <summary>Rule 1 alone: the <c>ah.releaseRef</c> override, valid or invalid, or null when it is not set.</summary>
    public static GoldenRef? ConfiguredReleaseRef(IProcessRunner runner, string root)
    {
        var configured = TreeGit(runner, root, "config", "--get", ReleaseRefKey);
        return configured.Ok && configured.Stdout.Trim() is { Length: > 0 } value
            ? new GoldenRef(RefResolves(runner, root, value) ? GoldenRefState.Valid : GoldenRefState.Invalid, value)
            : null;
    }

    /// <summary>
    /// adr-119 (ah2-1466): the default ref and its commit the unshipped check also counts as shipped on, when golden (at <paramref name="goldenSha"/>)
    /// came from a valid <c>ah.releaseRef</c>; null when it did not, when the default ref does not resolve, or when it is at golden's commit.
    /// </summary>
    public static (string Ref, string Sha)? ShipDefaultRef(IProcessRunner runner, string root, string goldenSha) =>
        ConfiguredReleaseRef(runner, root) is { State: GoldenRefState.Valid }
        && DefaultReleaseRef(runner, root) is { State: GoldenRefState.Valid, Ref: { } defaultRef }
        && GitRefOf(runner, root, defaultRef) is { } sha && sha != goldenSha
            ? (defaultRef, sha)
            : null;

    /// <summary>
    /// ah2-1545, #128 Amendment 3: the ref a stream's close is judged against instead of <paramref name="golden"/>: <paramref name="laneBase"/>
    /// (its <c>--merged-into</c> target, else its base), unless that is a bare commit id, has golden's branch part, or does not resolve; null keeps golden.
    /// The one rule stream-done's close question and the close-card settle both use.
    /// </summary>
    public static string? LaneJudgeRef(IProcessRunner runner, string root, string golden, string? laneBase) =>
        laneBase is { Length: > 0 } lb && !System.Text.RegularExpressions.Regex.IsMatch(lb, "^[0-9a-f]{7,64}$")
        && ReleaseBranchPart(runner, root, lb) != ReleaseBranchPart(runner, root, golden) && GitRefOf(runner, root, lb) is not null
            ? lb
            : null;

    /// <summary>Golden's local name: <c>main</c> for <c>origin/main</c> or <c>refs/heads/main</c>.</summary>
    public static string ReleaseBranchPart(IProcessRunner runner, string root, string releaseRef)
    {
        ArgumentNullException.ThrowIfNull(releaseRef);
        if (releaseRef.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            return releaseRef["refs/heads/".Length..];
        }

        if (releaseRef.StartsWith("refs/remotes/", StringComparison.Ordinal))
        {
            var rest = releaseRef["refs/remotes/".Length..];
            var cut = rest.IndexOf('/', StringComparison.Ordinal);
            return cut > 0 ? rest[(cut + 1)..] : rest;
        }

        var slash = releaseRef.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && TreeGit(runner, root, "rev-parse", "--verify", "--quiet", "refs/remotes/" + releaseRef).Ok
            ? releaseRef[(slash + 1)..]
            : releaseRef;
    }

    /// <summary><c>origin/main</c> for <c>refs/remotes/origin/main</c>, <c>main</c> for <c>refs/heads/main</c>: for text, not for git.</summary>
    internal static string ShortRef(string fullRef) =>
        fullRef.StartsWith("refs/remotes/", StringComparison.Ordinal) ? fullRef["refs/remotes/".Length..]
        : fullRef.StartsWith("refs/heads/", StringComparison.Ordinal) ? fullRef["refs/heads/".Length..]
        : fullRef;

    private static bool RefResolves(IProcessRunner runner, string root, string value) =>
        !value.StartsWith('-') && TreeGit(runner, root, "rev-parse", "--verify", "--quiet", value + "^{commit}").Ok;
}
