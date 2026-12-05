namespace Ah.Daemon.Tests;

/// <summary>ah2-1112: the Desk's events poll carries every tab's subs in the request line; the socket takes as long a line as the bridge.</summary>
public sealed class RequestLineTests
{
    private static Task<Harness> StartAsync() => Harness.StartAsync(Sandbox.Create(), o => o.Routes.Add(TestRoutes.Echo("GET /v1/view")));

    /// <summary>An encoded <c>sub</c> value of at least <paramref name="bytes"/> bytes of valid slice ids.</summary>
    private static string Subs(int bytes)
    {
        var ids = new List<string>();
        string sub;
        do
        {
            ids.Add($"member:dir{ids.Count}/team/member-{ids.Count}");
            sub = Uri.EscapeDataString(string.Join(',', ids));
        }
        while (sub.Length < bytes);

        return sub;
    }

    [Fact]
    public async Task APollWithA16KBSubListIsAnswered()
    {
        await using var h = await StartAsync();

        var sub = Subs(16 * 1024);
        var reply = await h.GetAsync($"/v1/view?path=%2Fevents&since=0&wait=0&sub={sub}");

        Assert.True(sub.Length >= 16 * 1024);
        Assert.Equal(200, reply.Status);
    }

    [Fact]
    public async Task NegativeARequestLineOverTheBridgeLimitIsStillRefused()
    {
        await using var h = await StartAsync();

        var reply = await h.GetAsync($"/v1/view?path=%2Fevents&since=0&wait=0&sub={Subs(UiSession.MaxRequestLineBytes)}");

        Assert.NotEqual(200, reply.Status);
    }
}
