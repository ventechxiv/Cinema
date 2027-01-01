using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;

namespace Cinema.Capture.Hosting;

/// <summary>
/// A81: answers room-code joins. Listens on 127.0.0.1 only; Caddy passes https://host/cinema/join here,
/// and (A103) https://host/cinema/status, which tells saved rooms whether the room is live.
/// Each request carries the room, the room's password and the joiner's display name; a match gets a
/// watch-only token (<see cref="RoomCode.Answer"/>). Deliberately small: POST only, a sized or chunked
/// body of at most 2 KB, 5 s per request, and per-client limits (<see cref="RoomJoinLimiter"/>, A86).
/// </summary>
internal sealed class RoomJoinService : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly Action<RoomCodeStatus> report;
    private readonly object gate = new();
    private RoomCodeOpen? open;
    private TcpListener? listener;
    private CancellationTokenSource? cts;
    private Task? loop;
    private int joined;
    private string? lastJoiner;
    private readonly RoomJoinLimiter limiter = new();
    private readonly RoomJoinLimiter statusLimiter = RoomJoinLimiter.ForStatus(); // A103
    private readonly Func<string, (bool Live, int Viewers)> liveFor;
    private readonly GuestBans bans; // A167

    /// <param name="liveFor">A103: whether this PC is broadcasting live to the room, and how many watch.</param>
    public RoomJoinService(Action<RoomCodeStatus> report, Func<string, (bool Live, int Viewers)> liveFor, GuestBans bans)
    {
        this.report = report;
        this.bans = bans;
        this.liveFor = liveFor;
    }

    public void Open(RoomCodeOpen request)
    {
        lock (gate) open = request;
        if (listener is null)
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, HostPlan.RoomJoinPort);
                listener.Start(16);
                cts = new CancellationTokenSource();
                loop = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
                Log.Info($"Room codes: answering joins for room \"{request.Room}\".");
            }
            catch (SocketException ex)
            {
                listener = null;
                Log.Warn($"Room codes: port {HostPlan.RoomJoinPort} is in use ({ex.SocketErrorCode}); room codes will not work.");
                report(new RoomCodeStatus(false, $"Room codes cannot work: port {HostPlan.RoomJoinPort} on this PC is in use by another program.", joined, lastJoiner));
                return;
            }
        }
        else Log.Info($"Room codes: now for room \"{request.Room}\".");
        Report();
    }

    public async Task CloseAsync()
    {
        lock (gate) open = null;
        await StopListenerAsync();
        Report();
    }

    private void Report()
    {
        bool isOpen;
        lock (gate) isOpen = open is not null && listener is not null;
        report(new RoomCodeStatus(isOpen, isOpen ? null : "Room codes are off.", joined, lastJoiner));
    }

    private async Task AcceptLoopAsync(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await l.AcceptTcpClientAsync(ct); }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        await HandleAsync(client.GetStream(), timeout.Token);
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
                    catch (Exception ex) { Log.Warn($"Room codes: a join request failed ({ex.GetType().Name})."); }
                }
            }, ct);
        }
    }

    private async Task HandleAsync(NetworkStream stream, CancellationToken ct)
    {
        // Headers: read until the blank line, at most 8 KB.
        var buffer = new byte[8192];
        var filled = 0;
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            if (filled >= buffer.Length) { await ReplyAsync(stream, 431, new(null, "Request too large."), ct); return; }
            var n = await stream.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), ct);
            if (n == 0) return;
            filled += n;
            headerEnd = buffer.AsSpan(0, filled).IndexOf("\r\n\r\n"u8);
        }
        var lines = Encoding.ASCII.GetString(buffer, 0, headerEnd).Split("\r\n");
        var requestLine = lines[0].Split(' ');
        var isStatus = requestLine.Length >= 2 && requestLine[1] == RoomCode.StatusPath; // A103
        if (requestLine.Length < 2 || requestLine[0] != "POST" || (requestLine[1] != RoomCode.JoinPath && !isStatus))
        { await ReplyAsync(stream, 404, new(null, "Not found."), ct); return; }
        var lengthLine = lines.FirstOrDefault(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
        var chunked = lines.Any(h => h.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase)
            && h.Contains("chunked", StringComparison.OrdinalIgnoreCase));
        var length = 0;
        if (!chunked && (lengthLine is null || !int.TryParse(lengthLine[15..].Trim(), out length) || length is < 2 or > RoomCode.MaxRequestBytes))
        { await ReplyAsync(stream, 411, new(null, "Bad request."), ct); return; }

        var client = RoomJoinLimiter.ClientOf(lines.Skip(1));
        bool admitted;
        var limits = isStatus ? statusLimiter : limiter; // A103: status checks have their own per-client limit
        lock (gate) admitted = limits.TryAdmit(client, Environment.TickCount64);
        if (!admitted)
        { await ReplyAsync(stream, 429, new(null, "Too many tries; wait a minute and try again."), ct); return; }

        // The body: Content-Length bytes, or chunked (.NET clients and proxies send that), capped at 2 KB.
        var raw = new List<byte>(buffer.AsSpan(headerEnd + 4, filled - headerEnd - 4).ToArray());
        byte[]? body = null;
        while (true)
        {
            body = chunked ? Dechunk(raw, RoomCode.MaxRequestBytes) : raw.Count >= length ? raw.GetRange(0, length).ToArray() : null;
            if (body is not null) break;
            if (raw.Count > RoomCode.MaxRequestBytes + 512) { await ReplyAsync(stream, 413, new(null, "Request too large."), ct); return; }
            var n = await stream.ReadAsync(buffer.AsMemory(0, 1024), ct);
            if (n == 0) return;
            raw.AddRange(buffer.AsSpan(0, n).ToArray());
        }
        if (body.Length is < 2 or > RoomCode.MaxRequestBytes) { await ReplyAsync(stream, 400, new(null, "Bad request."), ct); return; }
        if (isStatus)
        {
            await AnswerStatusAsync(stream, body, client, ct);
            return;
        }
        RoomJoinRequest? request;
        try { request = JsonSerializer.Deserialize<RoomJoinRequest>(body, Json); }
        catch (JsonException) { await ReplyAsync(stream, 400, new(null, "Bad request."), ct); return; }

        RoomCodeOpen? current;
        lock (gate) current = open;
        if (current is null) { await ReplyAsync(stream, 503, new(null, "The host is not taking room-code joins right now."), ct); return; }
        var reply = RoomCode.Answer(request, current.Room, current.Password, current.ApiKey, current.ApiSecret, DateTimeOffset.UtcNow);
        if (reply.Token is null)
        {
            lock (gate) limiter.RecordWrong(client, Environment.TickCount64);
            await ReplyAsync(stream, 403, reply, ct);
            return;
        }
        var name = request!.Name!.Trim();
        // A167: only now, so that the answer tells nothing to someone without the room code.
        var address = client == RoomJoinLimiter.Direct ? null : client;
        var install = GuestBans.IsHex(request.Guest) ? request.Guest : null;
        if (bans.IsBanned(address, install))
        {
            Log.Info($"Room codes: {name} is banned and was not let in.");
            await ReplyAsync(stream, 410, new(null, RoomCode.BannedText), ct);
            return;
        }
        if (DevToken.IdentityOf(reply.Token) is { } identity) bans.Remember(identity, address, install);
        lock (gate) { joined++; lastJoiner = name; }
        Log.Info($"Room codes: {name} joined with the room code.");
        Report();
        await ReplyAsync(stream, 200, reply, ct);
    }

    /// <summary>A103: live status for saved rooms: {live, viewers} and nothing else; a wrong password gets 403 with no detail.</summary>
    private async Task AnswerStatusAsync(NetworkStream stream, byte[] body, string client, CancellationToken ct)
    {
        RoomStatusRequest? request;
        try { request = JsonSerializer.Deserialize<RoomStatusRequest>(body, Json); }
        catch (JsonException) { request = null; }
        RoomCodeOpen? current;
        lock (gate) current = open;
        var (status, reply) = RoomCode.AnswerStatus(request, current?.Room, current?.Password,
            bans.IsBanned(client == RoomJoinLimiter.Direct ? null : client, null) ? _ => (false, 0) : liveFor); // A167: not live, for them
        if (status == 403) lock (gate) statusLimiter.RecordWrong(client, Environment.TickCount64);
        await WriteAsync(stream, status, reply is null ? "{}"u8.ToArray() : JsonSerializer.SerializeToUtf8Bytes(reply), ct);
    }

    /// <summary>
    /// Decodes a chunked body: null while incomplete, the body once the last (0) chunk arrived, or an
    /// empty array when it is malformed or over <paramref name="max"/> bytes (answered as a bad request).
    /// </summary>
    internal static byte[]? Dechunk(List<byte> raw, int max)
    {
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(raw);
        var crlf = "\r\n"u8;
        var body = new List<byte>();
        var pos = 0;
        while (true)
        {
            var eol = span[pos..].IndexOf(crlf);
            if (eol < 0) return span.Length - pos > 32 ? [] : null;
            var sizeText = Encoding.ASCII.GetString(span.Slice(pos, eol)).Split(';')[0].Trim();
            if (sizeText.Length is 0 or > 6 || !int.TryParse(sizeText, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var size)) return [];
            pos += eol + 2;
            if (size == 0) return [.. body];
            if (body.Count + size > max) return [];
            if (span.Length < pos + size + 2) return null;
            body.AddRange(span.Slice(pos, size).ToArray());
            if (!span.Slice(pos + size, 2).SequenceEqual(crlf)) return [];
            pos += size + 2;
        }
    }

    private static Task ReplyAsync(NetworkStream stream, int status, RoomJoinReply reply, CancellationToken ct) =>
        WriteAsync(stream, status, JsonSerializer.SerializeToUtf8Bytes(reply), ct);

    private static async Task WriteAsync(NetworkStream stream, int status, byte[] body, CancellationToken ct)
    {
        var reason = status switch
        {
            200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 410 => "Gone", 411 => "Length Required",
            413 => "Content Too Large", 429 => "Too Many Requests", 431 => "Request Header Fields Too Large", _ => "Service Unavailable",
        };
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, ct);
        await stream.WriteAsync(body, ct);
    }

    private async Task StopListenerAsync()
    {
        var (l, c, t) = (listener, cts, loop);
        listener = null;
        cts = null;
        loop = null;
        if (l is null) return;
        c?.Cancel();
        l.Stop();
        if (t is not null) { try { await t.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { } }
        c?.Dispose();
        Log.Info("Room codes: no longer answering joins.");
    }

    public async ValueTask DisposeAsync() => await StopListenerAsync();
}
