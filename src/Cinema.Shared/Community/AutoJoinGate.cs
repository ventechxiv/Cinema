namespace Cinema.Shared.Community;

/// <summary>
/// A158: when a trusted room may join by itself. Not for 10 minutes after the player left it, so that nothing pulls them back;
/// not twice within a minute, so that repeated codes or a flapping host can't make it try over and over. A host who stops and
/// goes live again is followed. Also holds rooms that went live during combat or a duty. Draw thread only.
/// </summary>
public sealed class AutoJoinGate
{
    public static readonly TimeSpan AfterLeaving = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan BetweenTries = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, DateTime> quietUntil = new(StringComparer.Ordinal);
    private readonly List<string> waiting = [];

    /// <summary>The player pressed Leave.</summary>
    public void Left(string key, DateTime nowUtc) => quietUntil[key] = nowUtc + AfterLeaving;

    public bool IsQuiet(string key, DateTime nowUtc) => quietUntil.TryGetValue(key, out var until) && nowUtc < until;

    /// <summary>True when the room may be joined now; it then counts as tried.</summary>
    public bool TryTake(string key, DateTime nowUtc)
    {
        if (IsQuiet(key, nowUtc)) return false;
        quietUntil[key] = nowUtc + BetweenTries;
        return true;
    }

    /// <summary>A trusted room went live.</summary>
    public void WentLive(string key)
    {
        if (!waiting.Contains(key)) waiting.Add(key);
    }

    /// <summary>The rooms that went live and can be looked at now; none while the player is in combat or a duty.</summary>
    public IReadOnlyList<string> TakeReady(bool busy)
    {
        if (busy || waiting.Count == 0) return [];
        var ready = waiting.ToList();
        waiting.Clear();
        return ready;
    }
}
