using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Ah.Abstractions;
using Ah.Core.Json;

namespace Ah.Daemon;

/// <summary>
/// One <c>GET /ui/v1/stream</c> connection (desk-stream P2, adr-79): the client subscribes with <c>sub</c> messages
/// (<c>{"op":"sub","since","epoch","add","remove"}</c>) and the loop sends the events long-poll's reply, one document per frame, from
/// the same view handler <c>/ui/v1/view</c> reaches, plus <c>applied</c>: the sub messages applied when that
/// reply was asked for. The subscription is owned by the loop; the inbound reader only queues and signals.
/// </summary>
internal sealed class UiStream : IDisposable
{
    /// <summary>Streams one listener holds at once; past it the oldest is closed 1013.</summary>
    // ponytail: past 64 copies they evict each other in turn again; the upgrade is refusing the newcomer
    internal const int Cap = 64;

    /// <summary>The largest client message taken (Herdr's message limit).</summary>
    internal const int MaxMessageBytes = 8 * 1024 * 1024;

    internal static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(30);

    private const WebSocketCloseStatus TryAgainLater = (WebSocketCloseStatus)1013;

    private readonly WebSocket _ws;
    private readonly Func<RouteRequest, CancellationToken, Task<RouteResponse>> _view;
    private readonly Action _touch;
    private readonly CancellationTokenSource _evict = new();
    private readonly Channel<Sub> _inbox = Channel.CreateUnbounded<Sub>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Lock _gate = new();
    private CancellationTokenSource? _turn;
    private WebSocketCloseStatus _status = WebSocketCloseStatus.NormalClosure;

    internal UiStream(WebSocket ws, Func<RouteRequest, CancellationToken, Task<RouteResponse>> view, Action touch)
    {
        _ws = ws;
        _view = view;
        _touch = touch;
    }

    private sealed record Sub(long Since, string? Epoch, string[] Add, string[] Remove);

    /// <summary>Closes this stream 1013: a newer one went past the cap.</summary>
    internal void Evict()
    {
        _status = TryAgainLater;
        try
        {
            _evict.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the stream has ended
        }
    }

    /// <summary>Runs the connection until the client leaves, <paramref name="stop"/> fires (closed 1000), or it is evicted or fails.</summary>
    internal async Task RunAsync(CancellationToken stop)
    {
        using var conn = CancellationTokenSource.CreateLinkedTokenSource(stop, _evict.Token);
        // a cancelled receive aborts a .NET WebSocket, so the reader is never cancelled: the close handshake ends it
        var reader = ReadAsync(conn);
        try
        {
            Sub first;
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(conn.Token))
            {
                wait.CancelAfter(FirstWait);
                try
                {
                    first = await _inbox.Reader.ReadAsync(wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!conn.IsCancellationRequested)
                {
                    _status = WebSocketCloseStatus.PolicyViolation; // nothing in 10 s
                    return;
                }
                catch (ChannelClosedException)
                {
                    return; // the reader ended it (a close, or not a sub message)
                }
            }

            await LoopAsync(first, conn).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (conn.IsCancellationRequested)
        {
            // stopping, evicted, or the client left
        }
        catch (WebSocketException)
        {
            _status = WebSocketCloseStatus.InternalServerError;
        }
        finally
        {
            await CloseAsync(reader).ConfigureAwait(false);
        }
    }

    public void Dispose() => _evict.Dispose();

    // the inbound side: queue each sub and cut the poll in flight short, so the change goes out on the next turn
    private async Task ReadAsync(CancellationTokenSource conn)
    {
        await Task.Yield();
        try
        {
            while (await ReceiveAsync(CancellationToken.None).ConfigureAwait(false) is { } sub)
            {
                _ = _inbox.Writer.TryWrite(sub);
                lock (_gate)
                {
                    _turn?.Cancel();
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException)
        {
            // the connection is ending
        }
        finally
        {
            _ = _inbox.Writer.TryComplete();
            // a client that closed, or sent what is not a sub message, ends the loop
            if (!conn.IsCancellationRequested)
            {
                if (_ws.State == WebSocketState.Open)
                {
                    _status = WebSocketCloseStatus.PolicyViolation;
                }

                try
                {
                    await conn.CancelAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // the loop has already ended
                }
            }
        }
    }

    private async Task LoopAsync(Sub first, CancellationTokenSource conn)
    {
        var since = first.Since;
        var epoch = first.Epoch;
        var set = new List<string>();
        var fresh = new List<string>();
        Apply(set, null, first);
        var applied = 1; // sub messages applied
        var acknowledged = 0; // the count the last frame carried
        var lastFrame = Environment.TickCount64;
        while (!conn.IsCancellationRequested)
        {
            using var turn = CancellationTokenSource.CreateLinkedTokenSource(conn.Token);
            lock (_gate)
            {
                _turn = turn;
            }

            // published before the drain: a sub arriving after it cancels this turn
            while (_inbox.Reader.TryRead(out var sub))
            {
                Apply(set, fresh, sub);
                applied++;
            }

            // a message no frame has acknowledged: this turn answers at once and its reply is sent, news or not
            var owed = applied > acknowledged;
            RouteResponse reply;
            try
            {
                reply = await _view(Request(since, epoch, set, fresh, owed ? TimeSpan.Zero : Heartbeat), turn.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!conn.IsCancellationRequested)
            {
                continue; // a handler that throws on a cut-short turn: the adds stay fresh for the next one
            }
            finally
            {
                lock (_gate)
                {
                    _turn = null;
                }
            }

            fresh.Clear();
            if (conn.IsCancellationRequested)
            {
                return;
            }

            if (reply.Status != 200 || !JsonText.TryParse(reply.Body.Span, out var parsed) || !parsed.IsMap
                || parsed.AsObject().Get("seq") is not { IsNumber: true } seq)
            {
                _status = WebSocketCloseStatus.InternalServerError;
                return;
            }

            var doc = parsed.AsObject();
            var resync = doc.Get("resync") is { IsBool: true } r && r.AsBool();
            var news = resync || Count(doc, "slices") > 0 || Count(doc, "removed") > 0;
            if (news || owed || Environment.TickCount64 - lastFrame >= Heartbeat.TotalMilliseconds)
            {
                await SendAsync(WithApplied(reply.Body.Span, applied), conn).ConfigureAwait(false);
                if (conn.IsCancellationRequested)
                {
                    return;
                }

                acknowledged = applied;
                lastFrame = Environment.TickCount64;
                _touch();
                await Task.Delay(Pace, conn.Token).ConfigureAwait(false);
            }

            since = resync ? 0 : (long)seq.AsNumber();
            epoch = doc.Get("epoch") is { IsText: true } e ? e.AsString() : epoch;
        }
    }

    // the reply's own bytes with `applied` as the first member: the body is a JSON object that has members (`seq` was read from it)
    private static byte[] WithApplied(ReadOnlySpan<byte> body, int applied) =>
        [.. Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{{\"applied\":{applied},")), .. body[(body.IndexOf((byte)'{') + 1)..]];

    private static int Count(JsonObject doc, string key) => doc.Get(key) is { IsArray: true } a ? a.AsArray().Count : 0;

    // adds join the set; with `fresh`, they are also sent next turn whatever their version (the first message's adds are not)
    private static void Apply(List<string> set, List<string>? fresh, Sub sub)
    {
        foreach (var token in sub.Remove)
        {
            _ = set.Remove(token);
            _ = fresh?.Remove(token);
        }

        foreach (var token in sub.Add)
        {
            if (!set.Contains(token))
            {
                set.Add(token);
            }

            if (fresh is not null && !fresh.Contains(token))
            {
                fresh.Add(token);
            }
        }
    }

    private static RouteRequest Request(long since, string? epoch, List<string> set, List<string> fresh, TimeSpan wait)
    {
        static string Encode(IEnumerable<string> tokens) => Uri.EscapeDataString(string.Join(',', tokens));
        var query = new StringBuilder("path=%2Fevents&since=").Append(since.ToString(CultureInfo.InvariantCulture))
            .Append("&wait=").Append(((int)wait.TotalSeconds).ToString(CultureInfo.InvariantCulture))
            .Append("&sub=").Append(Encode(set));
        if (epoch is not null)
        {
            _ = query.Append("&epoch=").Append(Uri.EscapeDataString(epoch));
        }

        if (fresh.Count > 0)
        {
            _ = query.Append("&fresh=").Append(Encode(fresh));
        }

        return new RouteRequest("GET", "/v1/view", query.ToString(), new Dictionary<string, string>(), default, new Dictionary<string, string>());
    }

    // bounded by the send limit only: a cancelled send aborts the socket, and a stop must still be able to send its close
    private async Task SendAsync(ReadOnlyMemory<byte> body, CancellationTokenSource conn)
    {
        using var limit = new CancellationTokenSource(SendLimit);
        try
        {
            await _ws.SendAsync(body, WebSocketMessageType.Text, true, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // a client that has not taken a frame in 30 s: the socket is aborted, nothing more can be sent on it
            _status = WebSocketCloseStatus.InternalServerError;
            await conn.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>One whole client message as a sub message; null for a close, or for anything that is not a sub message.</summary>
    private async Task<Sub?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var got = await _ws.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (got.MessageType != WebSocketMessageType.Text)
            {
                return null;
            }

            if (message.Length + got.Count > MaxMessageBytes)
            {
                return null;
            }

            message.Write(buffer, 0, got.Count);
            if (got.EndOfMessage)
            {
                return Parse(message.GetBuffer().AsSpan(0, (int)message.Length));
            }
        }
    }

    private static Sub? Parse(ReadOnlySpan<byte> bytes)
    {
        if (!JsonText.TryParse(bytes, out var parsed) || !parsed.IsMap)
        {
            return null;
        }

        var o = parsed.AsObject();
        if (o.Get("op") is not { IsText: true } op || op.AsString() != "sub"
            || Tokens(o.Get("add")) is not { } add || Tokens(o.Get("remove")) is not { } remove)
        {
            return null;
        }

        var since = 0L;
        if (o.Get("since") is { IsNull: false } s)
        {
            if (!s.IsNumber || s.AsNumber() < 0 || Math.Floor(s.AsNumber()) != s.AsNumber() || s.AsNumber() >= long.MaxValue)
            {
                return null;
            }

            since = (long)s.AsNumber();
        }

        string? epoch = null;
        if (o.Get("epoch") is { IsNull: false } e)
        {
            if (!e.IsText)
            {
                return null;
            }

            epoch = e.AsString();
        }

        return new Sub(since, epoch, add, remove);
    }

    // an absent list is empty; a list holds only non-empty strings without a comma (the sub query's separator)
    private static string[]? Tokens(JsonValue? value)
    {
        if (value is null || value.Value.IsNull)
        {
            return [];
        }

        if (!value.Value.IsArray)
        {
            return null;
        }

        var tokens = new List<string>();
        foreach (var item in value.Value.AsArray())
        {
            if (!item.IsText || item.AsString() is not { Length: > 0 } token || token.Contains(',', StringComparison.Ordinal))
            {
                return null;
            }

            tokens.Add(token);
        }

        return [.. tokens];
    }

    // sends the close (with its code), then gives the client 2 s to answer it, which ends the reader; else the socket is aborted
    private async Task CloseAsync(Task reader)
    {
        if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await _ws.CloseOutputAsync(_status, null, limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException)
            {
                _ws.Abort();
            }
        }

        if (await Task.WhenAny(reader, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false) != reader)
        {
            _ws.Abort();
            await reader.ConfigureAwait(false);
        }
    }
}
