using Cinema.Shared.Live;

namespace Cinema.Shared.Community;

/// <summary>
/// A102: a room kept under "My rooms" on Home (saved in the plugin's settings): joined or saved for later with a
/// room code, or joined with an invite (A116), which goes away when it expires.
/// </summary>
[Serializable]
public sealed class SavedRoom
{
    /// <summary>The room code (server, room, password) or the invite (server, room, watch-only pass).</summary>
    public string Code { get; set; } = "";
    public string Room { get; set; } = "";
    /// <summary>The host's display name as last seen while watching (chosen by them; untrusted, shown via SafeLabel).</summary>
    public string Host { get; set; } = "";
    /// <summary>default = saved for later, never joined.</summary>
    public DateTime LastJoinedUtc { get; set; }
    /// <summary>A105: tell the player when this room goes live (off by default; room codes only).</summary>
    public bool Notify { get; set; }
    /// <summary>A158: join by itself when it goes live or this exact code is posted in chat (off by default; room codes only).</summary>
    public bool AutoJoin { get; set; }
    /// <summary>A159: starred: among the rooms that join by themselves, this one wins. Does nothing without AutoJoin.</summary>
    public bool Favorite { get; set; }
    /// <summary>A116: set for invites only: when the invite stops working.</summary>
    public DateTime? ExpiresUtc { get; set; }
    /// <summary>A116: an invite's server address (an expired invite can no longer be read for it).</summary>
    public string Server { get; set; } = "";

    public bool IsInvite() => ExpiresUtc is not null;
}

/// <summary>A116: the room this player is live in, pinned above the saved ones. Code is null when it can't be shared now.</summary>
public sealed record OwnRoom(string Room, string? Code, int Viewers, string Key);

/// <summary>A116: one line of "My rooms": the player's own room or a saved one.</summary>
public sealed record RoomRow(OwnRoom? Own, SavedRoom? Saved);

/// <summary>A116: what saving a room did. Dropped = the oldest room, removed because the list was full.</summary>
public sealed record SaveResult(SavedRoom Room, bool AlreadySaved, SavedRoom? Dropped);

/// <summary>A102, A116: the saved-rooms list: at most 20, newest first, one entry per server and room.</summary>
public static class SavedRooms
{
    public const int Max = 20;

    /// <summary>"server|room": one entry per room, so a "New room code" replaces the old code instead of adding a row.</summary>
    public static string? KeyOf(string code) =>
        RoomCode.TryParse(code, out var info, out _) ? KeyOf(info!) : null;

    public static string KeyOf(RoomCodeInfo info) => KeyOf(info.ServerUrl, info.Room);

    public static string KeyOf(string serverUrl, string room) => serverUrl.Trim().TrimEnd('/').ToLowerInvariant() + "|" + room;

    /// <summary>Null for a damaged entry (hand-edited file).</summary>
    public static string? KeyOf(SavedRoom room) =>
        !room.IsInvite() ? KeyOf(room.Code) : room.Server.Length > 0 && LiveText.IsRoomName(room.Room) ? KeyOf(room.Server, room.Room) : null;

    /// <summary>
    /// Saves (or refreshes) a room that was just joined and puts it first. Keeps its Notify choice and host name.
    /// <paramref name="roomCodeDead"/>: the saved room code was refused, so a working invite may replace it.
    /// </summary>
    public static SavedRoom Remember(List<SavedRoom> rooms, string code, DateTime nowUtc, string? host = null, bool roomCodeDead = false) =>
        Put(rooms, code, nowUtc, joined: true, host, roomCodeDead).Room;

    /// <summary>A116: adds a room without joining it. A room that is already there stays where it is (no second row).</summary>
    public static SaveResult SaveForLater(List<SavedRoom> rooms, string code, DateTime nowUtc, bool roomCodeDead = false) =>
        Put(rooms, code, nowUtc, joined: false, null, roomCodeDead);

    private static SaveResult Put(List<SavedRoom> rooms, string code, DateTime nowUtc, bool joined, string? host, bool roomCodeDead)
    {
        if (!PastedCode.TryParse(code, new DateTimeOffset(nowUtc, TimeSpan.Zero), out var pasted, out var problem))
            throw new ArgumentException(problem, nameof(code));
        RemoveExpired(rooms, nowUtc);
        rooms.RemoveAll(r => KeyOf(r) is null); // damaged entries from a hand-edited file
        var entry = rooms.FirstOrDefault(r => KeyOf(r) == pasted!.Key);
        var already = entry is not null;
        entry ??= new SavedRoom();
        // A room code beats an invite: it doesn't expire and can say whether the room is live.
        if (!already || pasted!.RoomCode is not null || entry.IsInvite() || roomCodeDead)
        {
            if (!SameRoomCode(entry.Code, pasted!.Code)) entry.AutoJoin = false; // A158: a new code or server is asked about again
            entry.Code = pasted!.Code;
            entry.Server = pasted.Invite is null ? "" : pasted.ServerUrl;
            entry.ExpiresUtc = pasted.Invite?.Expires.UtcDateTime;
        }
        entry.Room = pasted!.Room;
        if (joined) entry.LastJoinedUtc = nowUtc;
        if (Clean(host) is { } h) entry.Host = h;
        if (joined || !already)
        {
            rooms.Remove(entry);
            rooms.Insert(0, entry);
        }
        SavedRoom? dropped = null;
        while (rooms.Count > Max)
        {
            var at = rooms.FindLastIndex(r => !r.Favorite && r != entry); // A159: starred rooms go last
            if (at < 0) at = rooms.Count - 1;
            dropped = rooms[at];
            rooms.RemoveAt(at);
        }
        return new SaveResult(entry, already, dropped);
    }

    /// <summary>A116: takes expired invites off the list. True when something was removed (save the settings).</summary>
    public static bool RemoveExpired(List<SavedRoom> rooms, DateTime nowUtc) =>
        rooms.RemoveAll(r => r.ExpiresUtc is { } until && until <= nowUtc) > 0;

    /// <summary>A116: what "My rooms" shows: your own room first while you host, and never a second time as a saved room.</summary>
    public static IReadOnlyList<RoomRow> Rows(IEnumerable<SavedRoom> rooms, OwnRoom? own)
    {
        var rows = new List<RoomRow>();
        if (own is not null) rows.Add(new RoomRow(own, null));
        rows.AddRange(rooms.Where(r => own is null || KeyOf(r) != own.Key).Select(r => new RoomRow(null, r)));
        return rows;
    }

    /// <summary>Records the host's display name for the room with this key (WatchStatus.Broadcaster).</summary>
    public static bool SetHost(List<SavedRoom> rooms, string? key, string? host)
    {
        var entry = key is null ? null : rooms.FirstOrDefault(r => KeyOf(r) == key);
        if (entry is null || Clean(host) is not { } h || entry.Host == h) return false;
        entry.Host = h;
        return true;
    }

    /// <summary>A158: true when the player chose "join by itself" for exactly this code: same server, room and password.</summary>
    public static bool IsTrusted(IEnumerable<SavedRoom> rooms, string code) =>
        rooms.Any(r => r.AutoJoin && !r.IsInvite() && SameRoomCode(r.Code, code));

    /// <summary>A158: sets "join by itself" for a saved room code. False when that code is not saved.</summary>
    public static bool Trust(IEnumerable<SavedRoom> rooms, string code)
    {
        if (rooms.FirstOrDefault(r => !r.IsInvite() && SameRoomCode(r.Code, code)) is not { } room) return false;
        room.AutoJoin = true;
        return true;
    }

    /// <summary>
    /// A159: which of the trusted rooms that just went live to join: a starred one first. While the player is watching, only a
    /// starred room may take over, and never from another starred room.
    /// </summary>
    /// <param name="current">The saved room being watched, if it is a saved one.</param>
    public static SavedRoom? PickWentLive(IEnumerable<SavedRoom> wentLive, bool watching, SavedRoom? current) =>
        wentLive.Where(r => r.AutoJoin && !r.IsInvite() && (!watching || (r.Favorite && current is not { Favorite: true })))
            .OrderByDescending(r => r.Favorite).FirstOrDefault();

    private static bool SameRoomCode(string a, string b) =>
        RoomCode.TryParse(a, out var x, out _) && RoomCode.TryParse(b, out var y, out _) && x == y;

    public static bool Forget(List<SavedRoom> rooms, string? key) =>
        key is not null && rooms.RemoveAll(r => KeyOf(r) == key) > 0;

    public static SavedRoom? Find(IEnumerable<SavedRoom> rooms, string? key) =>
        key is null ? null : rooms.FirstOrDefault(r => KeyOf(r) == key);

    private static string? Clean(string? name)
    {
        var n = name?.Trim();
        return n is { Length: > 0 } && LiveText.IsDisplayName(n) ? n : null;
    }
}
