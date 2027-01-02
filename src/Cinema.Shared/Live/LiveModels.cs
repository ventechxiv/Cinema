namespace Cinema.Shared.Live;

/// <summary>Connection state of a broadcast or a watch session.</summary>
public enum LiveState
{
    Off,
    Connecting,
    /// <summary>Broadcast: publishing. Watch: in the room (with or without a broadcaster to show).</summary>
    Live,
    Reconnecting,
    Failed,
}

/// <summary>What the broadcaster publishes. Width/height are the largest size; the picture keeps its aspect.</summary>
/// <param name="HardwareEncoder">Encode on the graphics card when it can (falls back to software on its own).</param>
public sealed record LiveVideoSettings(int MaxWidth, int MaxHeight, int Fps, int BitrateKbps, bool HardwareEncoder = true);

public static class LiveLimits
{
    public const int MaxUrlLength = 256;
    public const int MaxTokenLength = 4096;
    public const int MaxRoomLength = 64;
    public const int MaxNameLength = 32;
    public const int MinBitrateKbps = 200;
    public const int MaxBitrateKbps = 20_000;
    public const int MaxViewers = 10_000;
    /// <summary>At most this many viewer names are sent to the plugin (the count is still exact).</summary>
    public const int MaxListedViewers = 50;
}

/// <summary>Checks for user-typed server addresses and names. Everything is also re-checked in the companion.</summary>
public static class LiveText
{
    /// <summary>A108: "Listening: room" when the broadcast has sound and no picture (Radio), else null.</summary>
    public static string? Listening(Ipc.WatchStatus? status, string? room) =>
        status is { Broadcaster: not null, HasVideo: false, HasAudio: true } ? $"Listening: {room ?? "?"}" : null;

    /// <summary>A108: the audio line of the listening stats, e.g. "Audio 129 kbps · 0.4% made up (packets lost or late)".</summary>
    public static string AudioHealth(int kbps, double concealedPercent) =>
        $"Audio {kbps} kbps · " + (concealedPercent < 0.05 ? "clean" : $"{concealedPercent:0.0}% made up (packets lost or late)");

    /// <summary>A LiveKit server URL: ws:// or wss://, a host, optional port/path, no user info, query or fragment.</summary>
    public static bool IsServerUrl(string? url, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(url)) { problem = "Enter the server address."; return false; }
        if (url.Length > LiveLimits.MaxUrlLength) { problem = "The server address is too long."; return false; }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) { problem = "That is not a valid address."; return false; }
        if (uri.Scheme is not ("ws" or "wss")) { problem = "The address must start with ws:// or wss://."; return false; }
        if (string.IsNullOrEmpty(uri.Host)) { problem = "The address has no host."; return false; }
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        { problem = "Remove anything after the host and path (no user name, ? or #)."; return false; }
        return true;
    }

    /// <summary>True for addresses that only reach this PC (ws:// is fine there; elsewhere wss:// is advised).</summary>
    public static bool IsLocal(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.IsLoopback || uri.Host == "localhost");

    /// <summary>A140: a server for display. An IP address is somebody's home: it is never shown, <paramref name="ifAddress"/> is.</summary>
    public static string ServerLabel(string? url, string ifAddress)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0) return "?";
        if (uri.IsLoopback) return "this PC";
        return uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 ? ifAddress : uri.Host;
    }

    /// <summary>A140: takes IP addresses out of a message (connection errors name the host's), except this PC's own 127.0.0.1.</summary>
    public static string HideAddresses(string text) => AddressLike.Replace(text, m =>
        System.Net.IPAddress.TryParse(m.Value.Trim('[', ']'), out var ip) && !System.Net.IPAddress.IsLoopback(ip) ? "(address hidden)" : m.Value);

    private static readonly System.Text.RegularExpressions.Regex AddressLike = new(
        @"(?<![\d.])\d{1,3}(?:\.\d{1,3}){3}(?![\d.]*\d)|\[[0-9A-Fa-f:.]{3,45}\]|(?<![\w:])(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?![\w:])",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Room names: letters, digits, space, dash, underscore; 1–64 characters.</summary>
    public static bool IsRoomName(string? room) =>
        room is { Length: > 0 and <= LiveLimits.MaxRoomLength } && room == room.Trim()
        && room.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_');

    /// <summary>Status text for the plugin: control characters and IP addresses removed, at most 200 characters (IPC strings are capped).</summary>
    public static string? ShortDetail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = new string(HideAddresses(text).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return clean.Length <= 200 ? clean : clean[..199] + "…";
    }

    /// <summary>
    /// A97: the name a right-click invite gives the guest. "Guest" unless the host opted in to the player's
    /// first name (which is then sent to the server inside the invite's pass).
    /// </summary>
    public static string RightClickGuestName(string characterName, bool useFirstName)
    {
        return useFirstName ? FirstName(characterName) ?? "Guest" : "Guest";
    }

    /// <summary>The first word of a character name, or null when there is none that can be shown.</summary>
    public static string? FirstName(string? characterName)
    {
        var first = characterName?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return IsDisplayName(first) ? first : null;
    }

    /// <summary>
    /// A166: the name others in a room see: the one typed in Settings, otherwise the character's first name
    /// (unless switched off), otherwise a generic one. Never the surname or the world.
    /// </summary>
    public static string RoomName(string? chosen, string? characterName, bool useFirstName)
    {
        var typed = chosen?.Trim();
        if (IsDisplayName(typed)) return typed!;
        return (useFirstName ? FirstName(characterName) : null) ?? DefaultRoomName;
    }

    public const string DefaultRoomName = "KittyCast user";

    /// <summary>A167: why watching ended when the host took this player out (the plugin then doesn't auto-join for a while).</summary>
    public const string RemovedByHost = "The host removed you from the room.";

    /// <summary>Display names shown to others: printable, 1–32 characters.</summary>
    public static bool IsDisplayName(string? name) =>
        name is { Length: > 0 and <= LiveLimits.MaxNameLength } && name == name.Trim() && !name.Any(char.IsControl);

    /// <summary>
    /// Adds what to do to a companion failure when the server refused the keys or the token (HTTP 401):
    /// the raw LiveKit text ("401 Unauthorized - invalid API key") doesn't say which setting is wrong.
    /// </summary>
    public static string Explain(string detail, bool watching)
    {
        var refused = detail.Contains("401", StringComparison.Ordinal)
            || detail.Contains("invalid API key", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase);
        if (!refused)
            return detail.Contains("429", StringComparison.Ordinal) || detail.Contains("quota", StringComparison.OrdinalIgnoreCase)
                ? detail + " (If this room is on an online server, its free monthly allowance may be used up.)" : detail;
        return detail + (watching
            ? " (The server refused the pass: if you joined with an invite, ask for a new one; for your own server, check its keys in Settings.)"
            : " (The server refused your keys: in Settings, press \"Use this PC's KittyCast server\", or enter that server's own key and secret. For an online server, set it up again there.)");
    }
}
