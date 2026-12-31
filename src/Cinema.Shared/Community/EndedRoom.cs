namespace Cinema.Shared.Community;

/// <summary>
/// A160: whether the broadcast in the watched room is over: someone was live there and has been gone for a minute. The player
/// then only sits in an empty room, so another trusted room may take over. A room where nobody was live yet is being waited for.
/// </summary>
public sealed class EndedRoom
{
    public static readonly TimeSpan After = TimeSpan.FromMinutes(1);

    private string? room;
    private DateTime? lastHost;

    /// <summary>Once per frame. <paramref name="watched"/> is null while not watching.</summary>
    public void Update(string? watched, bool hasHost, DateTime nowUtc)
    {
        if (watched != room) (room, lastHost) = (watched, null);
        if (watched is not null && hasHost) lastHost = nowUtc;
    }

    public bool IsOver(DateTime nowUtc) => lastHost is { } at && nowUtc - at >= After;
}
