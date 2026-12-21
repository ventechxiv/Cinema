namespace Cinema.Shared.Capture;

/// <summary>
/// A110: one id sequence for every media session (screen captures and audio-only sessions), so a broadcast is tied
/// to exactly one of them and a late stop from an old session can never end a newer one of either kind.
/// </summary>
public sealed class MediaSessionIds
{
    private int last;

    public int Next() => Interlocked.Increment(ref last);
}
