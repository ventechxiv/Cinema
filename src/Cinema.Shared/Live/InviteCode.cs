using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cinema.Shared.Live;

/// <summary>A watch-only invite: where to connect, which room, and a token that lets one guest watch.</summary>
public sealed record Invite(string ServerUrl, string Room, string Token, string GuestName, DateTimeOffset Expires);

/// <summary>
/// One-line invite codes (Phase 4 M3). The host signs a subscribe-only token for one room with their own
/// server keys and passes the code on (chat, Discord, …); the guest pastes it and can watch that room
/// until it expires, without ever seeing the server's API secret. Each code carries its own guest
/// identity, so two people sharing one code would push each other out: make one per guest.
/// Phase 5 replaces this with invites issued by Cinema.Server.
/// </summary>
public static class InviteCode
{
    /// <summary>Long codes (0.1.0.0–0.1.0.6): still accepted.</summary>
    public const string Prefix = "cinema-invite-1:";
    /// <summary>Short codes (A74): the token's inputs and signature only; short enough for an in-game /tell.</summary>
    public const string ShortPrefix = "cinema2:";
    private const byte ShortVersion = 2;
    private const int SignatureBytes = 32;
    public const int MaxLength = 6000;
    public static readonly TimeSpan MinLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(7);

    /// <summary>Signs a watch-only token for <paramref name="guestName"/> and packs it with the server and room.</summary>
    public static string Create(string apiKey, string apiSecret, string serverUrl, string room, string guestName, TimeSpan lifetime, DateTimeOffset now)
    {
        if (!LiveText.IsServerUrl(serverUrl, out var problem)) throw new ArgumentException(problem, nameof(serverUrl));
        if (!IsAllowedScheme(serverUrl.Trim())) throw new ArgumentException("Invites need an encrypted (wss://) address unless the server is on this PC or your home network.", nameof(serverUrl));
        if (!LiveText.IsRoomName(room)) throw new ArgumentException("Invalid room name.", nameof(room));
        if (!LiveText.IsDisplayName(guestName)) throw new ArgumentException("Invalid guest name.", nameof(guestName));
        if (lifetime < MinLifetime || lifetime > MaxLifetime) throw new ArgumentOutOfRangeException(nameof(lifetime));
        var id = RandomNumberGenerator.GetBytes(8);
        var issued = now.ToUnixTimeSeconds();
        var life = (long)lifetime.TotalSeconds;
        var url = serverUrl.Trim();
        var unsigned = DevToken.Unsigned(apiKey, room, Identity(id), guestName, false, true, issued - 30, issued + life);
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(apiSecret), Encoding.ASCII.GetBytes(unsigned));

        using var ms = new MemoryStream();
        ms.WriteByte(ShortVersion);
        foreach (var s in new[] { url, room, guestName, apiKey })
        {
            var b = Encoding.UTF8.GetBytes(s);
            if (b.Length > 255) throw new ArgumentException("A part of the invite is too long.");
            ms.WriteByte((byte)b.Length);
            ms.Write(b);
        }
        ms.Write(id);
        Span<byte> n = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, checked((uint)issued));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n[4..], checked((uint)life));
        ms.Write(n);
        ms.Write(signature);
        return ShortPrefix + DevToken.Base64Url(ms.ToArray());
    }

    private static string Identity(byte[] id) => "guest-" + Convert.ToHexStringLower(id);

    /// <summary>Finds a short invite inside a chat message (A74), or null.</summary>
    public static string? FindShortCode(string? text)
    {
        if (text is null) return null;
        var at = text.IndexOf(ShortPrefix, StringComparison.Ordinal);
        if (at < 0) return null;
        var end = at + ShortPrefix.Length;
        while (end < text.Length && end - at < MaxLength && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '-' or '_')) end++;
        return text[at..end];
    }

    /// <summary>Rebuilds server, room and token from a short code; false if it is damaged.</summary>
    private static bool TryUnpackShort(string body, out string url, out string room, out string token)
    {
        url = room = token = "";
        byte[] data;
        try { data = FromBase64Url(body); }
        catch (FormatException) { return false; }
        if (data.Length < 1 || data[0] != ShortVersion) return false;
        var pos = 1;
        var parts = new string[4];
        for (var i = 0; i < 4; i++)
        {
            if (pos >= data.Length) return false;
            int len = data[pos++];
            if (pos + len > data.Length) return false;
            try { parts[i] = new UTF8Encoding(false, true).GetString(data, pos, len); }
            catch (ArgumentException) { return false; }
            pos += len;
        }
        if (data.Length != pos + 8 + 8 + SignatureBytes) return false;
        var id = data[pos..(pos + 8)];
        long issued = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 8));
        long life = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 12));
        var signature = data[(pos + 16)..];
        if (parts[2].Length == 0 || parts[3].Length == 0) return false;
        (url, room) = (parts[0], parts[1]);
        token = DevToken.Unsigned(parts[3], room, Identity(id), parts[2], false, true, issued - 30, issued + life) + "." + DevToken.Base64Url(signature);
        return true;
    }

    /// <summary>Reads a pasted code. Checks everything a guest can check without the secret (the server checks the signature).</summary>
    public static bool TryParse(string? text, DateTimeOffset now, out Invite? invite, out string? problem)
    {
        invite = null;
        problem = null;
        if (string.IsNullOrWhiteSpace(text)) { problem = "The clipboard is empty."; return false; }
        if (text.Length > MaxLength) { problem = "That is too long to be an invite."; return false; }
        // Chat apps may wrap long lines: drop all whitespace.
        var code = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
        string url, room, token;
        if (code.StartsWith(ShortPrefix, StringComparison.Ordinal))
        {
            if (!TryUnpackShort(code[ShortPrefix.Length..], out url, out room, out token))
            { problem = "The invite is damaged or cut off (copy it again in full)."; return false; }
        }
        else if (code.StartsWith(Prefix, StringComparison.Ordinal))
        {
            Dictionary<string, string>? fields;
            try { fields = JsonSerializer.Deserialize<Dictionary<string, string>>(FromBase64Url(code[Prefix.Length..])); }
            catch (Exception e) when (e is FormatException or JsonException) { problem = "The invite is damaged (copy it again in full)."; return false; }
            if (fields is null || !fields.TryGetValue("u", out url!) || !fields.TryGetValue("r", out room!) || !fields.TryGetValue("t", out token!))
            { problem = "The invite is incomplete (copy it again in full)."; return false; }
        }
        else { problem = "That is not a KittyCast invite (it should start with \"cinema2:\")."; return false; }

        if (!LiveText.IsServerUrl(url, out var urlProblem)) { problem = "The invite's server address is not valid: " + urlProblem; return false; }
        if (!IsAllowedScheme(url)) { problem = "The invite's server address is not encrypted (ws://) and not on your network; it was refused."; return false; }
        if (!LiveText.IsRoomName(room)) { problem = "The invite's room name is not valid."; return false; }
        if (!DevToken.LooksLikeToken(token)) { problem = "The invite's token is not valid."; return false; }

        // Read the token's claims (unverified: only the server can check the signature).
        string name;
        DateTimeOffset expires;
        try
        {
            using var doc = JsonDocument.Parse(FromBase64Url(token.Split('.')[1]));
            var root = doc.RootElement;
            var video = root.GetProperty("video");
            if (video.GetProperty("room").GetString() != room) { problem = "The invite's token is for a different room."; return false; }
            if (video.TryGetProperty("canPublish", out var pub) && pub.ValueKind != JsonValueKind.False)
            { problem = "This invite would let you broadcast; watch invites never do, so it was refused."; return false; }
            expires = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("exp").GetInt64());
            name = root.TryGetProperty("name", out var n) && n.GetString() is { } s && LiveText.IsDisplayName(s) ? s : "Guest";
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            problem = "The invite's token is damaged.";
            return false;
        }
        if (expires <= now) { problem = $"This invite expired ({expires.ToLocalTime():g}). Ask for a new one."; return false; }

        invite = new Invite(url, room, token, name, expires);
        return true;
    }

    /// <summary>wss:// anywhere; ws:// only to this PC or a home-network (private) address.</summary>
    internal static bool IsAllowedScheme(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "wss") return true;
        if (LiveText.IsLocal(url)) return true;
        if (!IPAddress.TryParse(uri.Host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    internal static byte[] FromBase64Url(string s)
    {
        var b64 = s.Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
        return Convert.FromBase64String(b64);
    }
}
