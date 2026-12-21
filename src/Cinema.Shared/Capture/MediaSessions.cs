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

public enum MediaKind
{
    Screen,
    AudioOnly,
}

/// <summary>A111: only one media session runs at a time; starting one asks to stop the other.</summary>
public static class MediaSessions
{
    /// <summary>A112: under Wine/Proton nothing is broadcast (screen or audio only); watching and listening work.</summary>
    public const string WineBroadcastBlocked = "Broadcasting does not work under Wine/Proton (Linux): you can watch and listen to broadcasts, but not broadcast.";

    /// <summary>The question to ask before starting <paramref name="wanted"/>, or null when nothing else is running.</summary>
    public static string? SwitchQuestion(MediaKind wanted, bool screenActive, bool audioOnlyActive) => wanted switch
    {
        MediaKind.AudioOnly when screenActive => "Stop the screen capture and start audio only?",
        MediaKind.Screen when audioOnlyActive => "Stop audio only and start the screen capture?",
        _ => null,
    };
}
