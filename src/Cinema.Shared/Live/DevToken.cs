using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cinema.Shared.Live;

/// <summary>
/// LiveKit access tokens signed locally with a server's API key and secret (HS256 JWT, LiveKit's
/// documented claim layout). <b>Development only (Phase 4):</b> whoever holds the secret can join any
/// room on that server, so this is meant for your own self-hosted or local test server. Phase 5
/// replaces it with short-lived tokens issued by Cinema.Server; the secret then never leaves the server.
/// </summary>
public static class DevToken
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(6);

    public static string Mint(string apiKey, string apiSecret, string room, string identity, string displayName,
        bool canPublish, bool canSubscribe, DateTimeOffset now, TimeSpan? lifetime = null, bool roomAdmin = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(apiKey);
        ArgumentException.ThrowIfNullOrEmpty(apiSecret);
        ArgumentException.ThrowIfNullOrEmpty(room);
        ArgumentException.ThrowIfNullOrEmpty(identity);
        var life = lifetime ?? DefaultLifetime;
        var unsigned = Unsigned(apiKey, room, identity, displayName, canPublish, canSubscribe,
            now.ToUnixTimeSeconds() - 30, // tolerate a little clock skew
            (now + life).ToUnixTimeSeconds(), roomAdmin);
        return unsigned + "." + Sign(apiSecret, unsigned);
    }

    /// <summary>HS256 signature of "header.body", base64url.</summary>
    public static string Sign(string apiSecret, string unsigned) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(apiSecret), Encoding.ASCII.GetBytes(unsigned)));

    /// <summary>
    /// "header.body" of a token, byte for byte the same for the same inputs: short invites (A74) carry only
    /// the inputs and the signature, and the guest rebuilds the token with this.
    /// </summary>
    public static string Unsigned(string apiKey, string room, string identity, string displayName,
        bool canPublish, bool canSubscribe, long notBefore, long expires, bool roomAdmin = false)
    {
        var video = new Dictionary<string, object>
        {
            ["room"] = room,
            ["roomJoin"] = true,
            ["canPublish"] = canPublish,
            ["canSubscribe"] = canSubscribe,
            ["canPublishData"] = false,
        };
        if (roomAdmin) video["roomAdmin"] = true; // A167: only the broadcaster's own pass; absent from every guest's
        var payload = new Dictionary<string, object>
        {
            ["iss"] = apiKey,
            ["sub"] = identity,
            ["name"] = displayName,
            ["nbf"] = notBefore,
            ["exp"] = expires,
            ["video"] = video,
        };
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "HS256", ["typ"] = "JWT" }));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        return header + "." + body;
    }

    /// <summary>A103: the room a token is for (its "video.room" claim), without checking the signature; null if unreadable.</summary>
    public static string? RoomOf(string? token)
    {
        if (!LooksLikeToken(token)) return null;
        try
        {
            var body = InviteCode.FromBase64Url(token!.Split('.')[1]);
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("video", out var video) && video.TryGetProperty("room", out var room)
                && room.ValueKind == JsonValueKind.String ? room.GetString() : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
    }

    /// <summary>A167: who a token is for (its "sub" claim), without checking the signature; null if unreadable.</summary>
    public static string? IdentityOf(string? token)
    {
        if (!LooksLikeToken(token)) return null;
        try
        {
            using var doc = JsonDocument.Parse(InviteCode.FromBase64Url(token!.Split('.')[1]));
            return doc.RootElement.TryGetProperty("sub", out var sub) && sub.ValueKind == JsonValueKind.String ? sub.GetString() : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
    }

    /// <summary>Shape check only (three base64url parts, bounded length). The server verifies the signature.</summary>
    public static bool LooksLikeToken(string? token) =>
        token is { Length: > 20 and <= LiveLimits.MaxTokenLength }
        && token.Count(c => c == '.') == 2
        && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
