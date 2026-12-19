using Ah.Abstractions;
using Ah.Core.Json;
using Ah.Hierarchy;
using Ah.StateDb;

namespace Ah.Cli.Verbs;

/// <summary>
/// The one issuer of <see cref="HierarchyModule.BacklogWriteOp"/> (spec unshipped-tracking Amendment 3 A3.1): every backlog write goes
/// through <see cref="Invoke"/>, and no other code issues the op.
/// </summary>
internal static class BacklogWrite
{
    /// <summary>
    /// Issues one backlog write with <paramref name="args"/> (which carry <c>dir</c> and <c>by</c>) under a fresh operation id. A <c>done</c>,
    /// or a <c>drop</c> without <c>abandon</c>, is classified first with <paramref name="runner"/> (Amendment 2 G4 step 2) and carries
    /// <c>ship_check</c>; without a runner that check is <c>off</c> outside a repository and <c>unverified: no-runner</c> inside one (Amendment 8). A failed branch-hint lookup's note and a
    /// substitution's warning go to <paramref name="warn"/>, one line each; the caller does not print them again.
    /// </summary>
    internal static StateResult Invoke(IStateWriter writer, RequestContext context, JsonObject args, IProcessRunner? runner = null, string? ahHome = null, Action<string>? warn = null, Func<string, string?>? requestSlug = null)
    {
        if (Closes(args) && OpArgs(args, "dir") is { } dir && OpArgs(args, "item") is { } item)
        {
            var commits = args.Get("commits") is { IsArray: true } list ? list.AsArray().Where(static c => c.IsText).Select(static c => c.AsString()).ToList() : [];
            var (current, logged) = Current(ahHome, dir, item);

            // A12.2: candidate 3 from the first ref with a request slug, candidate 4 from work_log (the one builder, A20.3); a backlog item has no stream
            var hints = HierarchyModule.ShipHintsOf(static () => null, current?.Refs, requestSlug ?? (static _ => null), () => logged,
                (candidate, message) => warn?.Invoke($"ah: note — {item}: the {candidate} lookup failed ({message}); that branch candidate was skipped"));
            args["ship_check"] = HierarchyModule.ShipCheck(runner, dir, current, commits, hints, HierarchyModule.ShipBudget);
        }

        var result = writer.Invoke("progress", HierarchyModule.BacklogWriteOp, JsonText.ToUtf8(args, 0), context, new StateCallOptions(OperationId: Guid.NewGuid().ToString("N")));
        if (warn is not null && Warning(result) is { } warning)
        {
            warn("ah: warning — " + warning);
        }

        return result;
    }

    /// <summary>The substitution warning a write returned, or null.</summary>
    private static string? Warning(StateResult result) =>
        result.Ok && result.ResultJson.Length > 0 && JsonText.Parse(result.ResultJson.Span).Member("warning") is { IsText: true } warning ? warning.AsString() : null;

    private static bool Closes(JsonObject args) =>
        args.Get("done") is { IsTruthy: true } || (args.Get("drop") is { IsText: true } && args.Get("abandon") is null or { IsNull: true });

    private static string? OpArgs(JsonObject args, string key) => args.Get(key) is { IsText: true } t && t.AsString().Length > 0 ? t.AsString() : null;

    /// <summary>The item as the database holds it now, and the commits work_log recorded for it, read outside the write's transaction; null and none when it cannot be read.</summary>
    private static (PlanItem? Item, IReadOnlyList<string> Logged) Current(string? ahHome, string dir, string item)
    {
        if (ahHome is null || StateDbModule.OpenReader(ahHome).Reader is not { } reader)
        {
            return (null, []);
        }

        using (reader)
        {
            return (HierarchyModule.BacklogGet(reader.Query, dir, item)?.Item, HierarchyModule.WorkLoggedCommits(reader.Query, dir, null, null, item));
        }
    }

    /// <summary>The request slug of message <c>id</c> in <paramref name="dir"/>'s pool (A12.2 candidate 3 for a backlog item); null when it has none.</summary>
    internal static Func<string, string?> RequestSlug(HierarchyServices hierarchy, string dir) =>
        id => hierarchy.Messages.FindByIdAndType(dir, id, "request").Member("meta")?.Member("slug") is { IsText: true } slug ? slug.AsString() : null;
}
