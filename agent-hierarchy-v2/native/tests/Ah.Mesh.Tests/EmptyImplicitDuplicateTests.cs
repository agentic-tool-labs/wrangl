using Ah.Abstractions;
using Ah.TestKit;

namespace Ah.Mesh.Tests;

/// <summary>S3 (adr-81): an empty implicit duplicate of a team name never makes an address ambiguous while exactly one same-named file is not one.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class EmptyImplicitDuplicateTests
{
    private const string Live = "{\"members\":[{\"name\":\"imp\",\"role\":\"implementor\",\"kind\":\"claude\"}],\"orchestrator\":{\"pid\":1}}\n";
    private const string EmptyImplicit = "{\"implicit\":true,\"members\":[],\"orchestrator\":{\"pid\":1}}\n";
    private const string EmptyExplicit = "{\"members\":[],\"orchestrator\":{\"pid\":1}}\n";

    /// <summary>Two hierarchy dirs, each with a <c>wrangl</c> team file, as the caller context sees them.</summary>
    private static (IMailbox Mailbox, RequestContext Context, string A, string B) Two(string a, string b)
    {
        var sandbox = UnitSandbox.Create();
        var dirA = sandbox.Root + "/a";
        var dirB = sandbox.Root + "/b";
        foreach (var (dir, text) in new[] { (dirA, a), (dirB, b) })
        {
            Directory.CreateDirectory(dir + "/teams");
            File.WriteAllText(dir + "/teams/wrangl.json", text);
        }

        var vars = new Dictionary<string, string> { ["HOME"] = sandbox.Home, ["AH_HOME"] = sandbox.Root + "/ah" };
        var mailbox = MeshFixture.Create(vars, DateTimeOffset.Parse("2026-01-01T12:00:00.000Z", System.Globalization.CultureInfo.InvariantCulture), sandbox.Root).Mailbox;
        return (mailbox, new RequestContext(sandbox.Root, dirA, dirB, string.Empty), dirA + "/teams/wrangl.json", dirB + "/teams/wrangl.json");
    }

    [Theory]
    [InlineData("orchestrator@wrangl")]
    [InlineData("chief@wrangl")]
    [InlineData("imp@wrangl")]
    [InlineData("implementor@wrangl")]
    public void AnEmptyImplicitDuplicateYieldsToTheLiveFile(string address)
    {
        // the stray file first, so a first-match pick would land in its box
        var (mailbox, context, stray, live) = Two(EmptyImplicit, Live);

        var resolved = mailbox.ResolveAddress(address, context);

        Assert.Null(resolved.Failure);
        Assert.Equal(live, resolved.Value!.TeamPath);
        Assert.Equal(EmptyImplicit, File.ReadAllText(stray));
    }

    [Fact]
    public void LiveFileFirstAlsoResolvesToIt()
    {
        var (mailbox, context, live, _) = Two(Live, EmptyImplicit);

        Assert.Equal(live, mailbox.ResolveAddress("orchestrator@wrangl", context).Value!.TeamPath);
    }

    // S3b (Amendment 7): TeamLookup and bare-name resolution follow the same rule, stray listed first
    [Fact]
    public void TeamLookupAndBareNameSkipTheStrayToo()
    {
        var pid = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (mailbox, context, _, live) = Two(EmptyImplicit.Replace("\"pid\":1", "\"pid\":" + pid, StringComparison.Ordinal), Live.Replace("\"pid\":1", "\"pid\":" + pid, StringComparison.Ordinal));

        var team = mailbox.TeamLookup(context)("wrangl");
        Assert.Single(team!.Data.AsObject().Get("members")!.Value.AsArray());
        Assert.Equal(Path.GetDirectoryName(Path.GetDirectoryName(live)), team.Dir);

        var bare = mailbox.ResolveAddress("orchestrator", context);
        Assert.Null(bare.Failure);
        Assert.Equal(live, bare.Value!.TeamPath);
    }

    // negative: two live files with members stay ambiguous for a bare name, and TeamLookup returns the first, as before
    [Fact]
    public void BareNameStaysAmbiguousWhenNeitherFileIsEmptyImplicit()
    {
        var pid = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var first = Live.Replace("\"pid\":1", "\"pid\":" + pid, StringComparison.Ordinal);
        var (mailbox, context, pathA, _) = Two(first, "{\"members\":[{\"name\":\"z\",\"kind\":\"claude\"}],\"orchestrator\":{\"pid\":" + pid + "}}\n");

        Assert.Equal("ambiguous_address", mailbox.ResolveAddress("orchestrator", context).Failure?.Code);
        Assert.Equal(Path.GetDirectoryName(Path.GetDirectoryName(pathA)), mailbox.TeamLookup(context)("wrangl")!.Dir);
    }

    // negatives: every other multiple stays ambiguous_address, naming each file, its member count and the untrack remedy
    [Theory]
    [InlineData(Live, Live, "1 members", "1 members")]
    [InlineData(EmptyImplicit, EmptyImplicit, "0 members", "0 members")]
    [InlineData(EmptyExplicit, Live, "0 members", "1 members")]
    public void OtherMultiplesStayAmbiguous(string a, string b, string countA, string countB)
    {
        var (mailbox, context, pathA, pathB) = Two(a, b);

        var failure = mailbox.ResolveAddress("orchestrator@wrangl", context).Failure;

        Assert.Equal("ambiguous_address", failure?.Code);
        var homeA = Path.GetDirectoryName(Path.GetDirectoryName(pathA));
        var homeB = Path.GetDirectoryName(Path.GetDirectoryName(pathB));
        Assert.Contains($"{pathA} ({countA}; remedy: ah roster untrack --all --cwd {homeA} --commit)", failure!.Message, StringComparison.Ordinal);
        Assert.Contains($"{pathB} ({countB}; remedy: ah roster untrack --all --cwd {homeB} --commit)", failure.Message, StringComparison.Ordinal);
    }

    // negative: an implicit file that has a member is not empty, so it never yields
    [Fact]
    public void AnImplicitFileWithAMemberStaysAmbiguous()
    {
        var implicitWithMember = "{\"implicit\":true,\"members\":[{\"name\":\"x\",\"kind\":\"claude\"}],\"orchestrator\":{\"pid\":1}}\n";
        var (mailbox, context, _, _) = Two(implicitWithMember, Live);

        Assert.Equal("ambiguous_address", mailbox.ResolveAddress("orchestrator@wrangl", context).Failure?.Code);
    }

    // negative: one file, empty implicit, still resolves to it
    [Fact]
    public void ALoneEmptyImplicitFileResolves()
    {
        var sandbox = UnitSandbox.Create();
        var dir = sandbox.Root + "/a";
        Directory.CreateDirectory(dir + "/teams");
        File.WriteAllText(dir + "/teams/wrangl.json", EmptyImplicit);
        var vars = new Dictionary<string, string> { ["HOME"] = sandbox.Home, ["AH_HOME"] = sandbox.Root + "/ah" };
        var mailbox = MeshFixture.Create(vars, DateTimeOffset.Parse("2026-01-01T12:00:00.000Z", System.Globalization.CultureInfo.InvariantCulture), sandbox.Root).Mailbox;

        var resolved = mailbox.ResolveAddress("orchestrator@wrangl", new RequestContext(sandbox.Root, dir, string.Empty, string.Empty));

        Assert.Equal(dir + "/teams/wrangl.json", resolved.Value!.TeamPath);
    }
}
