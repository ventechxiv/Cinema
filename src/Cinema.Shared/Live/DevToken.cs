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
        bool canPublish, bool canSubscribe, DateTimeOffset now, TimeSpan? lifetime = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(apiKey);
        ArgumentException.ThrowIfNullOrEmpty(apiSecret);
        ArgumentException.ThrowIfNullOrEmpty(room);
        ArgumentException.ThrowIfNullOrEmpty(identity);
        var life = lifetime ?? DefaultLifetime;
        var payload = new Dictionary<string, object>
        {
            ["iss"] = apiKey,
            ["sub"] = identity,
            ["name"] = displayName,
            ["nbf"] = now.ToUnixTimeSeconds() - 30, // tolerate a little clock skew
            ["exp"] = (now + life).ToUnixTimeSeconds(),
            ["video"] = new Dictionary<string, object>
            {
                ["room"] = room,
                ["roomJoin"] = true,
                ["canPublish"] = canPublish,
                ["canSubscribe"] = canSubscribe,
                ["canPublishData"] = false,
            },
        };
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "HS256", ["typ"] = "JWT" }));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signature = Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(apiSecret), Encoding.ASCII.GetBytes(header + "." + body)));
        return $"{header}.{body}.{signature}";
    }

    /// <summary>Shape check only (three base64url parts, bounded length). The server verifies the signature.</summary>
    public static bool LooksLikeToken(string? token) =>
        token is { Length: > 20 and <= LiveLimits.MaxTokenLength }
        && token.Count(c => c == '.') == 2
        && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
