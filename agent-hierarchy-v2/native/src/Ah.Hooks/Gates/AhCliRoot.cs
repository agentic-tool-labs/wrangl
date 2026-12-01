using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Core.Shell;
using Ah.Core.Text;

namespace Ah.Hooks.Gates;

/// <summary>
/// The one filesystem check of an ah invocation the grammar (<see cref="AhCli"/>, in <c>Ah.Core.Shell</c>) read: whether its script
/// is really this plugin's own.
/// </summary>
internal static class AhCliRoot
{
    /// <summary>
    /// The script must really be this plugin's own: under the hook's own installed root or a sibling directory of it (the
    /// plugin-cache parent two versions share).
    /// </summary>
    public static bool ScriptUnderRoot(string? scriptPath, string? ownRoot, IFileReader files)
    {
        if (scriptPath is null || ownRoot is null)
        {
            return false;
        }

        string real;
        string root;
        try
        {
            real = files.RealPath(scriptPath);
            root = files.RealPath(ownRoot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }

        var name = NodePath.Basename(real);
        var isAh = AhCli.IsAhBinary(real);
        var isAhd = AhCli.IsAhdBinary(real);
        if (!isAh && !isAhd && AhCli.ScriptOf(name) is null)
        {
            return false;
        }

        var realRoot = NodePath.Dirname(NodePath.Dirname(real));
        var expected = isAh ? NodePath.Join(realRoot, "bin", "ah") : isAhd ? NodePath.Join(realRoot, "bin", "ahd") : NodePath.Join(realRoot, "hooks", name);
        if (expected != real)
        {
            return false;
        }

        return realRoot == root || IsSiblingOfSamePlugin(realRoot, root, files);
    }

    /// <summary>
    /// Another directory of this same plugin: next to the own root, a directory, and holding a plugin manifest whose
    /// <c>name</c> equals, byte for byte, the own root's. Any failure to read or parse either manifest is a refusal.
    /// </summary>
    private static bool IsSiblingOfSamePlugin(string candidate, string ownRoot, IFileReader files)
    {
        if (NodePath.Dirname(candidate) != NodePath.Dirname(ownRoot))
        {
            return false;
        }

        try
        {
            if (files.Stat(candidate)?.Kind != FileKind.Directory)
            {
                return false;
            }

            var own = ManifestName(ownRoot, files);
            var other = ManifestName(candidate, files);
            return own is not null && other is not null && string.Equals(own, other, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static string? ManifestName(string root, IFileReader files)
    {
        try
        {
            var manifest = JsonText.Parse(files.ReadText(NodePath.Join(root, ".claude-plugin", "plugin.json")));
            return manifest.Member("name") is { IsText: true } name ? name.AsString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
