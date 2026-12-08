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
    public const string Prefix = "cinema-invite-1:";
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
        var identity = "guest-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var token = DevToken.Mint(apiKey, apiSecret, room, identity, guestName, canPublish: false, canSubscribe: true, now, lifetime);
        var json = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["u"] = serverUrl.Trim(), ["r"] = room, ["t"] = token });
        return Prefix + DevToken.Base64Url(json);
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
        if (!code.StartsWith(Prefix, StringComparison.Ordinal)) { problem = "That is not a Cinema invite (it should start with \"cinema-invite-1:\")."; return false; }

        Dictionary<string, string>? fields;
        try { fields = JsonSerializer.Deserialize<Dictionary<string, string>>(FromBase64Url(code[Prefix.Length..])); }
        catch (Exception e) when (e is FormatException or JsonException) { problem = "The invite is damaged (copy it again in full)."; return false; }
        if (fields is null || !fields.TryGetValue("u", out var url) || !fields.TryGetValue("r", out var room) || !fields.TryGetValue("t", out var token))
        { problem = "The invite is incomplete (copy it again in full)."; return false; }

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
    private static bool IsAllowedScheme(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "wss") return true;
        if (LiveText.IsLocal(url)) return true;
        if (!IPAddress.TryParse(uri.Host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    private static byte[] FromBase64Url(string s)
    {
        var b64 = s.Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
        return Convert.FromBase64String(b64);
    }
}
