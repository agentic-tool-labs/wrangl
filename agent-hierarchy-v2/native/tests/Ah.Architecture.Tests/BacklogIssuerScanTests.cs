using System.Text.RegularExpressions;

namespace Ah.Architecture.Tests;

/// <summary>
/// ah2-1194 (spec unshipped-tracking Amendment 3 A3.1, S3 check (f)): the backlog write op is issued from one place,
/// <c>Cli/Verbs/BacklogWrite.cs</c>, which classifies before a done or drop. A second issuer would skip that.
/// </summary>
public sealed partial class BacklogIssuerScanTests
{
    private const string Issuer = "src/Ah.Cli/Verbs/BacklogWrite.cs";

    [GeneratedRegex(@"Invoke\(\s*""progress""\s*,\s*(?:[\w.]*BacklogWriteOp\b|[\w.]*Backlog\.WriteOp\b|""backlog-write"")")]
    private static partial Regex IssuesBacklogOp();

    [Fact]
    public void OnlyTheOneIssuerInvokesTheBacklogWriteOp()
    {
        var issuers = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Workspace.NativeRoot, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Workspace.NativeRoot, file).Replace('\\', '/');
            if (!relative.Contains("/obj/", StringComparison.Ordinal) && IssuesBacklogOp().IsMatch(File.ReadAllText(file)))
            {
                issuers.Add(relative);
            }
        }

        Assert.Equal([Issuer], issuers);
    }

    [Fact]
    public void TheScanSeesAnIssueSpreadOverLinesOrByAnotherNameAndNegativeNotAnotherOp()
    {
        Assert.Matches(IssuesBacklogOp(), "g.Writer.Invoke(\n    \"progress\", HierarchyModule.BacklogWriteOp, bytes");
        Assert.Matches(IssuesBacklogOp(), "w.Invoke(\"progress\", \"backlog-write\", bytes");
        Assert.Matches(IssuesBacklogOp(), "w.Invoke(\"progress\", Backlog.WriteOp, bytes");
        Assert.DoesNotMatch(IssuesBacklogOp(), "w.Invoke(\"progress\", \"plan-append\", bytes");
    }
}
