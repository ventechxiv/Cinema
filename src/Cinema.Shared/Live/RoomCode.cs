using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Cinema.Shared.Live;

/// <summary>A pasted room code: where to ask, which room, and the room's password.</summary>
public sealed record RoomCodeInfo(string ServerUrl, string Room, string Password);

/// <summary>What a joiner sends to the host's <see cref="RoomCode.JoinPath"/>.</summary>
public sealed record RoomJoinRequest(
    [property: JsonPropertyName("room")] string? Room,
    [property: JsonPropertyName("password")] string? Password,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("guest"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Guest = null); // A167: GuestBans.GuestId

/// <summary>The host's answer: a watch-only token, or why not.</summary>
public sealed record RoomJoinReply(
    [property: JsonPropertyName("token")] string? Token,
    [property: JsonPropertyName("error")] string? Error);

/// <summary>A103: what a saved room asks the host's <see cref="RoomCode.StatusPath"/>.</summary>
public sealed record RoomStatusRequest(
    [property: JsonPropertyName("room")] string? Room,
    [property: JsonPropertyName("password")] string? Password);

/// <summary>A103: the host's answer: whether the room is live and how many watch. Nothing else.</summary>
public sealed record RoomStatusReply(
    [property: JsonPropertyName("live")] bool Live,
    [property: JsonPropertyName("viewers")] int Viewers);

/// <summary>
/// A81: reusable room codes for group watch parties. Unlike invites (one signed token per guest),
/// a room code holds no token: it holds the room's password. Each joiner's Cinema sends that password
/// and the joiner's own display name (Settings) to the host's server, which answers with a watch-only
/// token under a fresh random identity, so nobody can push another viewer out.
/// "New room code" on the host changes the password, and old codes stop working.
/// </summary>
public static class RoomCode
{
    public const string Prefix = "cinema-room:";
    /// <summary>Where joiners ask; Caddy passes it to the host's companion.</summary>
    public const string JoinPath = "/cinema/join";
    /// <summary>A103: where saved rooms ask whether the room is live (same companion port as joins).</summary>
    public const string StatusPath = "/cinema/status";
    /// <summary>A167: what a banned joiner is told, with status 410 (403 would say that the code is old).</summary>
    public const string BannedText = "The host isn't letting you into this room.";
    public const int PasswordBytes = 16;
    public const int MaxRequestBytes = 2048;
    private const byte Version = 1;
    /// <summary>A token only has to last until the joiner connects; reconnects after this need a fresh one.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);

    public static string NewPassword() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(PasswordBytes));

    public static bool IsPassword(string? s) =>
        s is { Length: PasswordBytes * 2 } && s.All(char.IsAsciiHexDigitLower);

    public static string Create(string serverUrl, string room, string password)
    {
        var url = serverUrl.Trim();
        if (!LiveText.IsServerUrl(url, out var problem)) throw new ArgumentException(problem, nameof(serverUrl));
        if (!InviteCode.IsAllowedScheme(url)) throw new ArgumentException("Room codes need an encrypted (wss://) address unless the server is on your home network.", nameof(serverUrl));
        if (!LiveText.IsRoomName(room)) throw new ArgumentException("Invalid room name.", nameof(room));
        if (!IsPassword(password)) throw new ArgumentException("Invalid room password.", nameof(password));
        using var ms = new MemoryStream();
        ms.WriteByte(Version);
        foreach (var s in new[] { url, room })
        {
            var b = Encoding.UTF8.GetBytes(s);
            if (b.Length > 255) throw new ArgumentException("A part of the room code is too long.");
            ms.WriteByte((byte)b.Length);
            ms.Write(b);
        }
        ms.Write(Convert.FromHexString(password));
        return Prefix + DevToken.Base64Url(ms.ToArray());
    }

    /// <summary>Finds a room code inside a chat message, or null.</summary>
    public static string? Find(string? text)
    {
        if (text is null) return null;
        var at = text.IndexOf(Prefix, StringComparison.Ordinal);
        if (at < 0) return null;
        var end = at + Prefix.Length;
        while (end < text.Length && end - at < 600 && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '-' or '_')) end++;
        return text[at..end];
    }

    public static bool TryParse(string? text, out RoomCodeInfo? info, out string? problem)
    {
        info = null;
        problem = null;
        if (string.IsNullOrWhiteSpace(text)) { problem = "The clipboard is empty."; return false; }
        var code = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (!code.StartsWith(Prefix, StringComparison.Ordinal) || code.Length > 600) { problem = "That is not a KittyCast room code."; return false; }
        byte[] data;
        try { data = InviteCode.FromBase64Url(code[Prefix.Length..]); }
        catch (FormatException) { problem = "The room code is damaged (copy it again in full)."; return false; }
        if (data.Length < 1 || data[0] != Version) { problem = "This room code is from a different KittyCast version."; return false; }
        var pos = 1;
        var parts = new string[2];
        for (var i = 0; i < 2; i++)
        {
            if (pos >= data.Length) { problem = "The room code is cut off (copy it again in full)."; return false; }
            int len = data[pos++];
            if (pos + len > data.Length) { problem = "The room code is cut off (copy it again in full)."; return false; }
            try { parts[i] = new UTF8Encoding(false, true).GetString(data, pos, len); }
            catch (ArgumentException) { problem = "The room code is damaged."; return false; }
            pos += len;
        }
        if (data.Length != pos + PasswordBytes) { problem = "The room code is cut off (copy it again in full)."; return false; }
        var (url, room) = (parts[0], parts[1]);
        if (!LiveText.IsServerUrl(url, out var urlProblem)) { problem = "The room code's server address is not valid: " + urlProblem; return false; }
        if (!InviteCode.IsAllowedScheme(url)) { problem = "The room code's server address is not encrypted and not on your network; it was refused."; return false; }
        if (!LiveText.IsRoomName(room)) { problem = "The room code's room name is not valid."; return false; }
        info = new RoomCodeInfo(url, room, Convert.ToHexStringLower(data.AsSpan(pos, PasswordBytes)));
        return true;
    }

    /// <summary>wss://host → https://host/cinema/join (ws:// → http:// for a server on the home network).</summary>
    public static Uri JoinUri(string serverUrl)
    {
        var uri = new Uri(serverUrl.Trim());
        var b = new UriBuilder(uri) { Scheme = uri.Scheme == "wss" ? "https" : "http", Path = JoinPath, Query = "" };
        if (uri.IsDefaultPort) b.Port = -1;
        return b.Uri;
    }

    /// <summary>A103: wss://host → https://host/cinema/status.</summary>
    public static Uri StatusUri(string serverUrl)
    {
        var join = JoinUri(serverUrl);
        return new UriBuilder(join) { Path = StatusPath }.Uri;
    }

    /// <summary>
    /// A103, host side: answers a status request. Returns the HTTP status and the reply (null = no body detail).
    /// 400 for a malformed request; 403 for a wrong password (no detail); otherwise 200 with live/viewers.
    /// With no room open the host cannot check the password and answers "not live" (nothing to protect).
    /// A right password for a room the host no longer uses also answers "not live".
    /// </summary>
    public static (int Status, RoomStatusReply? Reply) AnswerStatus(RoomStatusRequest? request, string? openRoom, string? openPassword,
        Func<string, (bool Live, int Viewers)> liveFor)
    {
        if (request is null || !IsPassword(request.Password) || !LiveText.IsRoomName(request.Room)) return (400, null);
        if (openRoom is null || openPassword is null) return (200, new(false, 0));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(request.Password!), Encoding.ASCII.GetBytes(openPassword)))
            return (403, null);
        if (!string.Equals(request.Room, openRoom, StringComparison.Ordinal)) return (200, new(false, 0));
        var (live, viewers) = liveFor(openRoom);
        return (200, new(live, live ? Math.Clamp(viewers, 0, LiveLimits.MaxViewers) : 0));
    }

    /// <summary>
    /// Host side: checks a join request against the open room and its password and mints a watch-only token.
    /// The password is compared in constant time; the name must be a valid display name.
    /// </summary>
    public static RoomJoinReply Answer(RoomJoinRequest? request, string openRoom, string openPassword, string apiKey, string apiSecret, DateTimeOffset now)
    {
        if (request is null) return new(null, "Bad request.");
        if (!IsPassword(request.Password)
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(request.Password!), Encoding.ASCII.GetBytes(openPassword)))
            return new(null, "This room code no longer works. Ask the host for the current one.");
        if (!string.Equals(request.Room, openRoom, StringComparison.Ordinal))
            return new(null, "This room code is for a room the host is not using now. Ask the host for the current one.");
        var name = request.Name?.Trim() ?? "";
        if (!LiveText.IsDisplayName(name)) return new(null, "Set a display name in KittyCast's Settings first.");
        var identity = "room-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        return new(DevToken.Mint(apiKey, apiSecret, openRoom, identity, name, canPublish: false, canSubscribe: true, now, TokenLifetime), null);
    }
}
