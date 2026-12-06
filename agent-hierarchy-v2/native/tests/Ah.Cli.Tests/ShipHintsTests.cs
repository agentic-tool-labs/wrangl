using Ah.Hierarchy;

namespace Ah.Cli.Tests;

/// <summary>ah2-1218, A20.3: the one A12.2 hint builder every caller (the periodic check, <c>ah work</c>, backlog and checklist writes) goes through.</summary>
public sealed class ShipHintsTests
{
    private static T Boom<T>() => throw new InvalidOperationException("lookup failed");

    [Fact]
    public void EveryCandidateIsBuiltAndNegativeAFailedLookupSkipsOnlyItsOwnCandidateAndIsReported()
    {
        var failed = new List<string>();
        void Sink(string candidate, string message) => failed.Add($"{candidate}: {message}");

        var slugs = new Dictionary<string, string?> { ["r1"] = null, ["r2"] = "feat-x", ["r3"] = "later" };
        var all = HierarchyModule.ShipHintsOf(() => "ah/stream", ["r1", "r2", "r3"], id => slugs[id], () => ["c1"], Sink);
        Assert.Equal("ah/stream", all.StreamBranch);
        Assert.Equal("feat-x", all.RefSlug);
        Assert.Equal(["c1"], all.LoggedCommits!);
        Assert.Empty(failed);

        // a failed stream lookup skips the stream only, and is reported
        var noStream = HierarchyModule.ShipHintsOf(Boom<string?>, ["r2"], id => slugs[id], () => ["c1"], Sink);
        Assert.Null(noStream.StreamBranch);
        Assert.Equal("feat-x", noStream.RefSlug);
        Assert.Equal(["c1"], noStream.LoggedCommits!);
        Assert.Equal(["stream branch: lookup failed"], failed);

        // a failed slug or log lookup skips that candidate, never the others, and each is reported
        failed.Clear();
        var noSlug = HierarchyModule.ShipHintsOf(() => "ah/stream", ["r2"], _ => Boom<string?>(), Boom<IReadOnlyList<string>>, Sink);
        Assert.Equal("ah/stream", noSlug.StreamBranch);
        Assert.Null(noSlug.RefSlug);
        Assert.Empty(noSlug.LoggedCommits!);
        Assert.Equal(["ref slug: lookup failed", "logged commits: lookup failed"], failed);
    }
}
