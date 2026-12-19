#pragma warning disable xUnit1051 // the rig owns its own deadlines

using System.Net.WebSockets;
using System.Text;
using Ah.Abstractions;
using Ah.Core.Json;

namespace Ah.Daemon.Tests;

/// <summary><c>GET /ui/v1/stream</c> (desk-stream P2): the events long-poll's reply per frame over a WebSocket on the bridge.</summary>
public sealed class UiStreamTests
{
    /// <summary>A stand-in events handler: since 0 sends slice a; a fresh token is sent at once; else it waits for a publish or the wait.</summary>
    private sealed class FakeEvents
    {
        private readonly System.Threading.Channels.Channel<bool> _publish = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        private long _seq = 1;

        public List<Dictionary<string, string>> Asked { get; } = [];

        public void Publish() => _publish.Writer.TryWrite(true);

        public async Task<RouteResponse> Handle(RouteRequest request, CancellationToken ct)
        {
            var q = QueryString.Parse(request.Query);
            lock (Asked)
            {
                Asked.Add(q);
            }

            if (q["since"] == "0")
            {
                return Doc("a");
            }

            if (q.TryGetValue("fresh", out var fresh))
            {
                return Doc(fresh.Split(','));
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(TimeSpan.FromSeconds(int.Parse(q["wait"], System.Globalization.CultureInfo.InvariantCulture)));
            try
            {
                _ = await _publish.Reader.ReadAsync(wait.Token);
                return Doc("b");
            }
            catch (OperationCanceledException)
            {
                // the wait ran out, or a sub message cut it short: the delta up to now, here none
            }

            return Doc();
        }

        private RouteResponse Doc(params string[] ids)
        {
            var slices = string.Join(',', ids.Select(static id => $"{{\"id\":\"{id}\"}}"));
            return UiRig.JsonResponse(200, $"{{\"epoch\":\"e1\",\"seq\":{Interlocked.Increment(ref _seq)},\"resync\":false,\"slices\":[{slices}],\"removed\":[]}}");
        }
    }

    private static async Task<ClientWebSocket> ConnectAsync(int port)
    {
        var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ui/v1/stream"), CancellationToken.None);
        return ws;
    }

    private static Task SendAsync(ClientWebSocket ws, string text) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The slice ids of the next frame; null when the server closed instead.</summary>
    private static async Task<string?> FrameAsync(ClientWebSocket ws, TimeSpan within, int? applied = null)
    {
        using var deadline = new CancellationTokenSource(within);
        var buffer = new byte[64 * 1024];
        var got = await ws.ReceiveAsync(buffer, deadline.Token);
        if (got.MessageType == WebSocketMessageType.Close)
        {
            return null;
        }

        Assert.True(got.EndOfMessage);
        var doc = JsonText.Parse(buffer.AsSpan(0, got.Count));
        if (applied is { } count)
        {
            Assert.Equal(count, (int)doc.Member("applied")!.Value.AsNumber());
        }

        return string.Join(',', doc.Member("slices")!.Value.AsArray().Select(static s => s.Member("id")!.Value.AsString()));
    }

    [Fact]
    public async Task AStreamSendsTheFirstFrameAPushedChangeAnAddAsFreshAndAHeartbeat()
    {
        var rig = UiRig.Create();
        await using var owner = rig;
        var events = new FakeEvents();
        rig.View = events.Handle;
        var grant = await rig.LeaseAsync();
        using var ws = await ConnectAsync(grant.Port);

        await SendAsync(ws, "{\"op\":\"sub\",\"since\":0,\"epoch\":null,\"add\":[\"view:summary\"]}");
        Assert.Equal("a", await FrameAsync(ws, Until.Deadline, applied: 1));

        events.Publish();
        Assert.Equal("b", await FrameAsync(ws, Until.Deadline));

        await SendAsync(ws, "{\"op\":\"sub\",\"add\":[\"team:d/t\"],\"remove\":[\"view:summary\"]}");
        Assert.Equal("team:d/t", await FrameAsync(ws, Until.Deadline, applied: 2));
        lock (events.Asked)
        {
            Assert.Equal("team:d/t", events.Asked[^1]["sub"]);
            Assert.False(events.Asked[0].ContainsKey("fresh"), "the first message's adds are the subscription, not fresh");
        }

        var started = Environment.TickCount64;
        Assert.Equal(string.Empty, await FrameAsync(ws, TimeSpan.FromSeconds(15)));
        Assert.InRange(Environment.TickCount64 - started, 9_000, 12_000);
    }

    [Fact]
    public async Task AStreamPastTheCapClosesTheOldest1013AndABadFirstMessageIs1008()
    {
        var rig = UiRig.Create();
        await using var owner = rig;
        rig.View = new FakeEvents().Handle;
        var grant = await rig.LeaseAsync();
        var streams = new List<ClientWebSocket>();
        try
        {
            for (var i = 0; i <= UiStream.Cap; i++)
            {
                var ws = await ConnectAsync(grant.Port);
                streams.Add(ws);
                await SendAsync(ws, "{\"op\":\"sub\",\"since\":0,\"add\":[\"view:summary\"]}");
                Assert.Equal("a", await FrameAsync(ws, Until.Deadline));
            }

            Assert.Null(await FrameAsync(streams[0], Until.Deadline));
            Assert.Equal(1013, (int)streams[0].CloseStatus!);
            Assert.Equal(WebSocketState.Open, streams[1].State);

            using var bad = await ConnectAsync(grant.Port);
            await SendAsync(bad, "{\"op\":\"nope\"}");
            Assert.Null(await FrameAsync(bad, Until.Deadline));
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, bad.CloseStatus);
        }
        finally
        {
            foreach (var ws in streams)
            {
                ws.Dispose();
            }
        }
    }

    [Fact]
    public async Task AStreamRequestThatIsNotAnUpgradeIs400AndAForeignOriginIsRefusedBeforeTheUpgrade()
    {
        var rig = UiRig.Create();
        await using var owner = rig;
        var grant = await rig.LeaseAsync();

        using var plain = await rig.SendAsync(grant.Port, HttpMethod.Get, "/ui/v1/stream");
        Assert.Equal(400, (int)plain.StatusCode);

        using var foreign = new ClientWebSocket();
        foreign.Options.SetRequestHeader("Origin", "http://evil.example");
        var refused = await Assert.ThrowsAsync<WebSocketException>(() => foreign.ConnectAsync(new Uri($"ws://127.0.0.1:{grant.Port}/ui/v1/stream"), CancellationToken.None));
        Assert.Contains("403", refused.Message, StringComparison.Ordinal);
    }
}
