using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cinema.Shared.Live;

/// <summary>
/// A175: an online server for players who can't host at home (CGNAT): their own free LiveKit Cloud project. It is an own
/// server with a known address form, so going live and invites work as with any other. Room codes don't: nobody answers them there.
/// </summary>
public static class CloudServer
{
    public const string SignUpUrl = "https://cloud.livekit.io";

    /// <summary>A177: the API keys page of the project last used ("p_" is LiveKit's own stand-in for it); asks to sign in first when needed.</summary>
    public const string KeysUrl = "https://cloud.livekit.io/projects/p_/settings/keys";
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

    /// <summary>
    /// A177: finds the address, key and secret in whatever was copied from LiveKit's site: one of them, or a block with all three
    /// (such as LIVEKIT_URL=… lines). A part that isn't there, or that there are several of, is null: nothing is guessed.
    /// </summary>
    public static (string? Url, string? Key, string? Secret) FindPasted(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 20_000) return default;
        var url = Only(PastedAddress.Matches(text).Select(m => TryAddress(m.Value, out var found, out _) ? found : null));
        var rest = PastedAddress.Replace(text, " ");
        return (url, Only(PastedKey.Matches(rest).Select(m => m.Value)), Only(PastedSecret.Matches(rest).Select(m => m.Value)));

        static string? Only(IEnumerable<string?> found)
        {
            var different = found.OfType<string>().Distinct(StringComparer.Ordinal).Take(2).ToArray();
            return different.Length == 1 ? different[0] : null;
        }
    }

    private const RegexOptions Plain = RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;
    private static readonly Regex PastedAddress = new(@"(?<![\w.@/-])((wss|https)://)?[a-z0-9][a-z0-9-]*\.livekit\.cloud(?![\w.-]*\w)", Plain | RegexOptions.IgnoreCase);
    private static readonly Regex PastedKey = new(@"(?<![\w.-])API[A-Za-z0-9]{8,28}(?![\w-]|\.\w)", Plain);
    private static readonly Regex PastedSecret = new(@"(?<![\w.-])[A-Za-z0-9]{32,128}(?![\w-]|\.\w)", Plain);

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
        401 or 403 => "LiveKit didn't accept these. Check that the secret is the one made with that key, that the address is from the same project, and that your PC's clock is right.",
        429 => "LiveKit is refusing requests right now. This month's free allowance may be used up.",
        >= 500 => "LiveKit has a problem right now. Try again in a few minutes.",
        _ => $"LiveKit gave an answer KittyCast doesn't know ({status}). Check the address.",
    };

    /// <summary>Hours of broadcast with this many viewers until the free data or the free minutes run out, whichever is first.</summary>
    public static int FreeHours(int kbps, int viewers) => kbps <= 0 || viewers <= 0 ? 0
        : (int)Math.Min(FreeGigabytes * 8_000_000.0 / kbps / 3600 / viewers, FreeMinutes / 60.0 / (viewers + 1)); // the broadcaster's minutes count too
}
