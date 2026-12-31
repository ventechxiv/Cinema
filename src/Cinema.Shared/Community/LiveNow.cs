using Cinema.Shared.Live;

namespace Cinema.Shared.Community;

/// <summary>A104: what the last status check of a saved room found.</summary>
public enum LiveNowState
{
    /// <summary>Not asked yet.</summary>
    Unknown,
    Live,
    Offline,
    /// <summary>No answer (host PC off, network, timeout): asked again with backoff up to 15 minutes.</summary>
    Unreachable,
    /// <summary>The host's KittyCast has no status endpoint (404): not asked again until the plugin reloads.</summary>
    TooOld,
    /// <summary>The host made a new room code (403): this code no longer works.</summary>
    OldCode,
}

public readonly record struct LiveNowResult(LiveNowState State, int Viewers = 0);

/// <summary>
/// A104: when each saved room is asked whether it is live. At most once a minute per room, at most
/// <see cref="SavedRooms.Max"/> rooms, exponential backoff to 15 minutes for rooms that do not answer,
/// and never again for hosts too old to answer. Not thread-safe: the poller holds a lock.
/// </summary>
public sealed class LiveNowSchedule
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(15);

    private sealed class Entry
    {
        public LiveNowResult Last;
        public long DueMs;
        public int Failures;
        public LiveNowState LastAnswer; // Live or Offline, whichever the host said last
    }

    private readonly Dictionary<string, Entry> rooms = new(StringComparer.Ordinal);

    /// <summary>Keeps only these rooms (the saved list); new ones are due at once.</summary>
    public void SetRooms(IEnumerable<string> keys, long nowMs)
    {
        var wanted = keys.Distinct().Take(SavedRooms.Max).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in rooms.Keys.Where(k => !wanted.Contains(k)).ToList()) rooms.Remove(gone);
        foreach (var k in wanted) rooms.TryAdd(k, new Entry { DueMs = nowMs });
    }

    /// <summary>Rooms to ask now. Each is then not due again until it gets a result.</summary>
    public IReadOnlyList<string> TakeDue(long nowMs)
    {
        var due = rooms.Where(kv => kv.Value.Last.State != LiveNowState.TooOld && kv.Value.DueMs <= nowMs).Select(kv => kv.Key).ToList();
        foreach (var k in due) rooms[k].DueMs = long.MaxValue; // in flight
        return due;
    }

    /// <summary>A160: a room that was live and then can't be reached counts as ended after this many checks (about 3 minutes).</summary>
    public const int GoneAfter = 3;

    /// <summary>
    /// Records an answer. True when the room just went from not live (Offline or Unreachable) to Live. A short hiccup of
    /// someone's internet while it stays live does not count (A160): that would announce, or join, every live room again.
    /// </summary>
    public bool Report(string key, LiveNowResult result, long nowMs)
    {
        if (!rooms.TryGetValue(key, out var e)) return false;
        var before = e.Last.State;
        var hiccup = before == LiveNowState.Unreachable && e.LastAnswer == LiveNowState.Live && e.Failures < GoneAfter;
        e.Last = result;
        switch (result.State)
        {
            case LiveNowState.Unreachable:
                e.Failures++;
                e.DueMs = nowMs + BackoffMs(e.Failures);
                break;
            case LiveNowState.TooOld:
                e.DueMs = long.MaxValue;
                break;
            default:
                e.Failures = 0;
                e.DueMs = nowMs + (long)Every.TotalMilliseconds;
                break;
        }
        if (result.State is LiveNowState.Live or LiveNowState.Offline) e.LastAnswer = result.State;
        return result.State == LiveNowState.Live && (before is LiveNowState.Offline or LiveNowState.Unreachable) && !hiccup;
    }

    public LiveNowResult StateOf(string key) => rooms.TryGetValue(key, out var e) ? e.Last : default;

    /// <summary>When the room is asked next (for "Can't reach · retrying in 4 min"); null when never.</summary>
    public long? NextDueMs(string key) =>
        rooms.TryGetValue(key, out var e) && e.DueMs != long.MaxValue ? e.DueMs : null;

    /// <summary>1, 2, 4, 8 minutes … capped at 15.</summary>
    public static long BackoffMs(int failures) =>
        (long)Math.Min(MaxBackoff.TotalMilliseconds, Every.TotalMilliseconds * Math.Pow(2, Math.Clamp(failures - 1, 0, 10)));

    /// <summary>Maps an HTTP answer to a state: 200 = the body says; 403 = old code; 404 = too old;
    /// 502/503/504 = the host's server is up but its KittyCast is not answering (offline); anything else = unreachable.</summary>
    public static LiveNowResult FromHttp(int status, bool? live, int viewers) => status switch
    {
        200 when live is { } l => new(l ? LiveNowState.Live : LiveNowState.Offline, l ? Math.Clamp(viewers, 0, LiveLimits.MaxViewers) : 0),
        403 => new(LiveNowState.OldCode),
        404 => new(LiveNowState.TooOld),
        502 or 503 or 504 => new(LiveNowState.Offline),
        _ => new(LiveNowState.Unreachable),
    };
}

/// <summary>
/// A105: "went live" notifications: at most one per room per 30 minutes, and held while the player is in
/// combat or a duty (shown once that ends). Not thread-safe: called from the draw thread.
/// </summary>
public sealed class LiveNotifyGate
{
    public static readonly TimeSpan PerRoom = TimeSpan.FromMinutes(30);
    private readonly Dictionary<string, DateTime> lastShown = new(StringComparer.Ordinal);
    private readonly List<string> held = [];

    /// <summary>A room went live: queue it unless one was shown for it in the last 30 minutes.</summary>
    public void WentLive(string key, DateTime nowUtc)
    {
        if (lastShown.TryGetValue(key, out var t) && nowUtc - t < PerRoom) return;
        if (!held.Contains(key)) held.Add(key);
    }

    /// <summary>The notifications to show now (none while busy); each counts as shown.</summary>
    public IReadOnlyList<string> TakeReady(bool busy, DateTime nowUtc)
    {
        if (busy || held.Count == 0) return [];
        var ready = held.Where(k => !lastShown.TryGetValue(k, out var t) || nowUtc - t >= PerRoom).ToList();
        held.Clear();
        foreach (var k in ready) lastShown[k] = nowUtc;
        return ready;
    }
}
