using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Core.Text;

namespace Ah.Hierarchy;

/// <summary>
/// The unshipped check's settings (spec unshipped-tracked-notify D1, adr-120): which branches the watch reads (<c>tracked</c>, <c>all</c>,
/// <c>off</c>), how a finding reaches the user (<c>notify</c>, <c>needs-you</c>), and whether closing a team or stream asks about its branches.
/// </summary>
public sealed record UnshippedSettings(string Scope, string Surface, bool AskAtDismiss)
{
    public static readonly UnshippedSettings Default = new("tracked", "notify", true);

    public bool Notify => Surface == "notify";
}

/// <summary>
/// Reads <c>unshipped.{scope,surface,ask_at_dismiss}</c> from the project's then the user's <c>agent-hierarchy.json</c>, as
/// <see cref="MemoryConfig"/> reads <c>memory.adapter</c>: per key the first layer that sets it decides; an unreadable layer is skipped;
/// a bad value reads as that key's default.
/// </summary>
internal static class UnshippedConfig
{
    public static UnshippedSettings Read(IFileReader files, string dir, string? userHome)
    {
        var paths = new List<string> { NodePath.Join(dir, "agent-hierarchy.json") };
        if (!string.IsNullOrEmpty(userHome))
        {
            paths.Add(NodePath.Join(userHome, ".claude", "ah2", "agent-hierarchy.json"));
        }

        JsonValue? scope = null, surface = null, ask = null;
        foreach (var path in paths)
        {
            try
            {
                if (!files.Exists(path) || JsonText.Parse(files.ReadText(path)).Member("unshipped") is not { IsMap: true } o)
                {
                    continue;
                }

                scope ??= o.Member("scope");
                surface ??= o.Member("surface");
                ask ??= o.Member("ask_at_dismiss");
            }
            catch (Exception e) when (e is JsonParseException or IOException or UnauthorizedAccessException)
            {
                // an unreadable layer says nothing; the next one, or the default, applies
            }
        }

        var d = UnshippedSettings.Default;
        return new UnshippedSettings(
            scope is { IsText: true } s && s.AsString() is "tracked" or "all" or "off" ? s.AsString() : d.Scope,
            surface is { IsText: true } f && f.AsString() is "notify" or "needs-you" ? f.AsString() : d.Surface,
            ask switch
            {
                { IsText: true } a when a.AsString() == "off" => false,
                { IsText: true } a when a.AsString() == "on" => true,
                { IsBool: true } b => b.AsBool(),
                _ => d.AskAtDismiss,
            });
    }
}
