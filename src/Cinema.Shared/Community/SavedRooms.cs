using Cinema.Shared.Live;

namespace Cinema.Shared.Community;

/// <summary>A102: a room the player joined with a room code, kept on the Community tab (saved in the plugin's settings).</summary>
[Serializable]
public sealed class SavedRoom
{
    /// <summary>The room code as joined (server, room, password).</summary>
    public string Code { get; set; } = "";
    public string Room { get; set; } = "";
    /// <summary>The host's display name as last seen while watching (chosen by them; untrusted, shown via SafeLabel).</summary>
    public string Host { get; set; } = "";
    public DateTime LastJoinedUtc { get; set; }
    /// <summary>A105: tell the player when this room goes live (off by default).</summary>
    public bool Notify { get; set; }
}

/// <summary>A102: the saved-rooms list: at most 20, newest join first, one entry per server and room.</summary>
public static class SavedRooms
{
    public const int Max = 20;

    /// <summary>"server|room": one entry per room, so a "New room code" replaces the old code instead of adding a row.</summary>
    public static string? KeyOf(string code) =>
        RoomCode.TryParse(code, out var info, out _) ? KeyOf(info!) : null;

    public static string KeyOf(RoomCodeInfo info) => info.ServerUrl.TrimEnd('/').ToLowerInvariant() + "|" + info.Room;

    /// <summary>Saves (or refreshes) a room after a successful room-code join. Keeps its Notify choice and host name.</summary>
    public static SavedRoom Remember(List<SavedRoom> rooms, string code, DateTime nowUtc, string? host = null)
    {
        if (!RoomCode.TryParse(code, out var info, out var problem)) throw new ArgumentException(problem, nameof(code));
        var key = KeyOf(info!);
        var entry = rooms.FirstOrDefault(r => KeyOf(r.Code) == key);
        if (entry is null)
        {
            entry = new SavedRoom();
            rooms.Insert(0, entry);
        }
        else
        {
            rooms.Remove(entry);
            rooms.Insert(0, entry);
        }
        entry.Code = code;
        entry.Room = info!.Room;
        entry.LastJoinedUtc = nowUtc;
        if (Clean(host) is { } h) entry.Host = h;
        rooms.RemoveAll(r => KeyOf(r.Code) is null); // damaged entries from a hand-edited file
        while (rooms.Count > Max) rooms.RemoveAt(rooms.Count - 1);
        return entry;
    }

    /// <summary>Records the host's display name for the room with this code (WatchStatus.Broadcaster).</summary>
    public static bool SetHost(List<SavedRoom> rooms, string code, string? host)
    {
        var key = KeyOf(code);
        var entry = key is null ? null : rooms.FirstOrDefault(r => KeyOf(r.Code) == key);
        if (entry is null || Clean(host) is not { } h || entry.Host == h) return false;
        entry.Host = h;
        return true;
    }

    public static bool Forget(List<SavedRoom> rooms, string code)
    {
        var key = KeyOf(code);
        return key is not null && rooms.RemoveAll(r => KeyOf(r.Code) == key) > 0;
    }

    public static SavedRoom? Find(IEnumerable<SavedRoom> rooms, string code)
    {
        var key = KeyOf(code);
        return key is null ? null : rooms.FirstOrDefault(r => KeyOf(r.Code) == key);
    }

    private static string? Clean(string? name)
    {
        var n = name?.Trim();
        return n is { Length: > 0 } && LiveText.IsDisplayName(n) ? n : null;
    }
}
