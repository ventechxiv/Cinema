using System.Text.Json;

namespace Cinema.Shared.Live;

/// <summary>
/// A175: an online server for players who can't host at home (CGNAT): their own free LiveKit Cloud project. It is an own
/// server with a known address form, so going live and invites work as with any other. Room codes don't: nobody answers them there.
/// </summary>
public static class CloudServer
{
    public const string SignUpUrl = "https://cloud.livekit.io";
    private const string HostSuffix = ".livekit.cloud";

    /// <summary>LiveKit's free plan, per calendar month (livekit.com/pricing, January 2027). At the limit it stops; it doesn't charge.</summary>
    public const int FreeMinutes = 5_000;
    public const int FreeGigabytes = 50;

    public static bool IsCloud(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == "wss" && uri.IsDefaultPort
        && uri.Host.Length > HostSuffix.Length && uri.Host.EndsWith(HostSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The pasted project address as wss://name.livekit.cloud: also accepts it with https:// or nothing in front.</summary>
    public static bool TryAddress(string? text, out string url, out string? problem)
    {
        url = "";
        var typed = text?.Trim() ?? "";
        if (typed.Length == 0) { problem = "Paste your project's address first."; return false; }
        if (typed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) typed = "wss://" + typed[8..];
        else if (!typed.Contains("://", StringComparison.Ordinal)) typed = "wss://" + typed;
        if (!LiveText.IsServerUrl(typed, out problem)) return false;
        if (!IsCloud(typed) || new Uri(typed).AbsolutePath != "/")
        {
            problem = "That is not a LiveKit Cloud project address. It looks like wss://your-project.livekit.cloud.";
            return false;
        }
        url = "wss://" + new Uri(typed).Host;
        return true;
    }

    /// <summary>What is wrong with the pasted keys, as far as can be told without asking LiveKit; null when they look right.</summary>
    public static string? KeyProblem(string key, string secret)
    {
        if (key.Length == 0 || secret.Length == 0) return "Paste both the API key and the API secret.";
        if (!IsPlain(key) || !IsPlain(secret)) return "The API key and secret are only letters and digits. Copy them again.";
        if (secret.Length < 32)
            return key.Length >= 32 ? "The API key and secret look swapped." : "The API secret looks cut off. Copy it again in full.";
        return key.Length > 128 || secret.Length > 256 ? "The API key or secret is too long. Copy them again." : null;
    }

    private static bool IsPlain(string s) => s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>LiveKit's own list of open rooms: the smallest question that only works when address, key and secret belong together.</summary>
    public static Uri CheckUri(string url) => new("https://" + new Uri(url).Host + "/twirp/livekit.RoomService/ListRooms");

    /// <summary>A one-minute pass for <see cref="CheckUri"/> only: it can't join a room. The secret itself is never sent.</summary>
    public static string CheckToken(string key, string secret, DateTimeOffset now)
    {
        var header = DevToken.Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "HS256", ["typ"] = "JWT" }));
        var body = DevToken.Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = key,
            ["nbf"] = now.ToUnixTimeSeconds() - 30,
            ["exp"] = now.ToUnixTimeSeconds() + 60,
            ["video"] = new Dictionary<string, object> { ["roomList"] = true },
        }));
        return $"{header}.{body}.{DevToken.Sign(secret, header + "." + body)}";
    }

    /// <summary>The answer to the check in plain words; null when it worked. An unknown project also answers 401.</summary>
    public static string? CheckProblem(int status) => status switch
    {
        200 => null,
        401 or 403 => "LiveKit didn't accept these. Check that the address, key and secret are all from the same project, and that your PC's clock is right.",
        429 => "LiveKit is refusing requests right now. This month's free allowance may be used up.",
        >= 500 => "LiveKit has a problem right now. Try again in a few minutes.",
        _ => $"LiveKit gave an answer KittyCast doesn't know ({status}). Check the address.",
    };

    /// <summary>Hours one viewer can watch at this bitrate before the free data is used up.</summary>
    public static int FreeViewerHours(int kbps) => kbps <= 0 ? 0 : (int)(FreeGigabytes * 8_000_000L / kbps / 3600);
}
