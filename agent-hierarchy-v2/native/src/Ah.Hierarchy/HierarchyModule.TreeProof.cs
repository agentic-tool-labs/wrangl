using System.Text;
using Ah.Abstractions;

namespace Ah.Hierarchy;

/// <summary>One git run in a tree: whether it succeeded, its stdout, what went wrong, and whether the runner cut the output at its cap.</summary>
public sealed record GitResult(bool Ok, string Stdout, string Detail, bool Truncated = false);

/// <summary>A tree's HEAD, whether it is dirty, and why git could not read it (then HEAD is null and it is not dirty).</summary>
public sealed record TreeReading(string? Head, bool Dirty, string? Failure);

/// <summary>Why <see cref="HierarchyModule.Unshipped"/> finds a tree not shipped: commits past every shipped ref, or a state it cannot tell.</summary>
public enum UnshippedKind
{
    Commits,
    Unknown,
}

/// <summary>
/// ah2-1108: the git-only core of the release proof <c>ah roster dismiss</c> runs, shared with the worktree gate's own-tree pass. Every
/// call takes the tree and the process runner; a git error or anything unreadable is never clean.
/// </summary>
public static partial class HierarchyModule
{
    /// <summary>Runs git in <paramref name="tree"/> with the repo-redirecting variables unset and a 30 s timeout.</summary>
    public static GitResult TreeGit(IProcessRunner runner, string tree, params string[] argv)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var result = runner.Run(new ProcessRequest(["env", "-u", "GIT_DIR", "-u", "GIT_WORK_TREE", "-u", "GIT_INDEX_FILE", "-u", "GIT_COMMON_DIR", "-u", "GIT_CONFIG_PARAMETERS", "-u", "GIT_CONFIG_COUNT", "git", "-C", tree, .. argv], Timeout: TimeSpan.FromSeconds(30)));
        var stderr = Encoding.UTF8.GetString(result.Stderr.Span).Trim();
        var ok = result.ExitCode == 0 && !result.TimedOut;
        return new GitResult(ok, Encoding.UTF8.GetString(result.Stdout.Span), stderr.Length > 0 ? stderr : result.TimedOut ? "git timed out" : "git failed", result.Truncated && !result.TimedOut);
    }

    /// <summary>The tree's HEAD and whether it is dirty; with <paramref name="dirt"/>, dirty only when it says the status listing is.</summary>
    public static TreeReading TreeState(IProcessRunner runner, string tree, Func<GitResult, bool>? dirt = null)
    {
        var head = TreeGit(runner, tree, "rev-parse", "HEAD");
        if (!head.Ok)
        {
            return new TreeReading(null, false, $"git could not read the work tree {tree}: " + head.Detail);
        }

        var status = TreeGit(runner, tree, "status", "--porcelain", "--untracked-files=all", "--ignore-submodules=none");
        if (!status.Ok && !status.Truncated)
        {
            return new TreeReading(null, false, $"git could not read the work tree {tree}: " + status.Detail);
        }

        // the runner stops git once its output passes the cap; only whether anything is listed matters here, and more than the cap is listed
        var dirty = dirt is not null ? dirt(status) : status.Truncated || status.Stdout.Trim().Length > 0;
        return new TreeReading(head.Stdout.Trim(), dirty, null);
    }

    /// <summary>
    /// Why the tree holds work that is not on a non-backup <c>origin</c> ref, or null when every commit of its HEAD is. With no <c>origin</c>,
    /// shipped is judged against <paramref name="baseBranch"/> when it names a local branch (ah2-1342: a stream member against its stream's
    /// base), else against the local main line (<see cref="MainLine"/>). Reads the refs as they are, never fetches; a git error or
    /// anything unreadable is not clean.
    /// </summary>
    public static (string Text, UnshippedKind Kind)? Unshipped(IProcessRunner runner, string tree, string? baseBranch = null)
    {
        if (!TreeGit(runner, tree, "config", "--get", "remote.origin.url").Ok)
        {
            var onBase = baseBranch is { Length: > 0 } && GitHeadOf(runner, tree, baseBranch) is not null ? baseBranch : null;
            if ((onBase ?? MainLine(runner, tree)) is not { } branch)
            {
                return ("no origin remote and no local main line: cannot tell if shipped", UnshippedKind.Unknown);
            }

            var local = TreeGit(runner, tree, "rev-list", "--count", "HEAD", "--not", "refs/heads/" + branch);
            if (!local.Ok || !int.TryParse(local.Stdout.Trim(), out var k))
            {
                return ($"cannot tell if shipped: {local.Detail}", UnshippedKind.Unknown);
            }

            return k == 0 ? null : ($"unshipped commits ({k} not on {branch})", UnshippedKind.Commits);
        }

        var count = TreeGit(runner, tree, "rev-list", "--count", "HEAD", "--not", "--exclude=origin/ah/wip/*", "--remotes=origin");
        if (!count.Ok || !int.TryParse(count.Stdout.Trim(), out var n))
        {
            return ($"cannot tell if shipped: {count.Detail}", UnshippedKind.Unknown);
        }

        return n == 0 ? null : ($"unshipped commits ({n} not on origin)", UnshippedKind.Commits);
    }

    /// <summary>The commit <c>refs/heads/&lt;branch&gt;</c> names, or null when there is no such branch.</summary>
    public static string? GitHeadOf(IProcessRunner runner, string root, string branch) =>
        TreeGit(runner, root, "rev-parse", "--verify", "--quiet", "refs/heads/" + branch + "^{commit}") is { Ok: true } r && r.Stdout.Trim() is { Length: > 0 } sha
            ? sha
            : null;

    /// <summary>
    /// The commit <paramref name="refName"/> names as given, by git's own lookup order (so a golden of <c>origin/main</c> resolves), or null
    /// when it does not resolve or starts with <c>-</c>. For the golden/release ref; a local branch stays <see cref="GitHeadOf"/>.
    /// </summary>
    public static string? GitRefOf(IProcessRunner runner, string root, string refName) =>
        !refName.StartsWith('-') && TreeGit(runner, root, "rev-parse", "--verify", "--quiet", refName + "^{commit}") is { Ok: true } r && r.Stdout.Trim() is { Length: > 0 } sha
            ? sha
            : null;

    /// <summary>
    /// The branch each work tree of the repo has checked out, and whether it is locked (<c>git worktree list --porcelain</c>); empty
    /// when git fails.
    /// </summary>
    public static List<(string Path, string? Branch, bool Locked)> GitWorktrees(IProcessRunner runner, string root)
    {
        var listed = TreeGit(runner, root, "worktree", "list", "--porcelain");
        var entries = new List<(string Path, string? Branch, bool Locked)>();
        if (!listed.Ok)
        {
            return entries;
        }

        foreach (var line in listed.Stdout.Split('\n'))
        {
            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                entries.Add((line["worktree ".Length..], null, false));
            }
            else if (entries.Count > 0 && line.StartsWith("branch refs/heads/", StringComparison.Ordinal))
            {
                entries[^1] = entries[^1] with { Branch = line["branch refs/heads/".Length..] };
            }
            else if (entries.Count > 0 && (line == "locked" || line.StartsWith("locked ", StringComparison.Ordinal)))
            {
                entries[^1] = entries[^1] with { Locked = true };
            }
        }

        return entries;
    }

    /// <summary>
    /// The repo's local default branch: the branch its main checkout (the first entry of <c>git worktree list</c>) is on; when that
    /// cannot be told, <c>main</c>, then <c>master</c>, whichever exists. Null when none does.
    /// </summary>
    private static string? MainLine(IProcessRunner runner, string tree) =>
        GitWorktrees(runner, tree).FirstOrDefault().Branch is { Length: > 0 } branch && GitHeadOf(runner, tree, branch) is not null
            ? branch
            : FallbackMainLines.FirstOrDefault(b => GitHeadOf(runner, tree, b) is not null);

    private static readonly string[] FallbackMainLines = ["main", "master"];
}
