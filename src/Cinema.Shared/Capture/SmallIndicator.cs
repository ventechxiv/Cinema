using Cinema.Shared.Ipc;
using Cinema.Shared.Live;

namespace Cinema.Shared.Capture;

/// <summary>
/// A180: the capture indicator as a small dot and a word. It can't be hidden, only shrunk, and it opens in full when pointed at,
/// for a moment after anything changes, and for as long as something is wrong.
/// </summary>
public sealed class SmallIndicator
{
    /// <summary>In full this long after a start, going live, or the microphone turning on or off.</summary>
    public const long FullAfterChangeMs = 5_000;
    /// <summary>Stays open this long after the mouse left, so a slip doesn't close it.</summary>
    public const long LingerMs = 600;

    /// <summary>Stop ignores clicks this long after the bar opened: it can open right under a click that was meant for the word LIVE.</summary>
    public const long StopGuardMs = 300;

    private bool isSmall;
    private long openedAt = long.MinValue / 2;
    private string? shown;
    private long changedAt, pointedAt = long.MinValue / 2;

    /// <summary>Once per drawn frame. <paramref name="label"/> is what the small form would say.</summary>
    public bool IsSmall(bool wanted, string label, bool problem, bool pointed, long now)
    {
        if (label != shown) (shown, changedAt) = (label, now);
        if (pointed) pointedAt = now;
        var small = wanted && !problem && now - changedAt >= FullAfterChangeMs && now - pointedAt >= LingerMs;
        if (isSmall && !small) openedAt = now;
        return isSmall = small;
    }

    public bool StopReady(long now) => now - openedAt >= StopGuardMs;

    /// <summary>Nothing is captured any more: the next start is shown in full again.</summary>
    public void Reset() => (shown, isSmall) = (null, false);

    public static string Label(bool isLive, LiveState state, bool audioOnly, bool micOn) =>
        (!isLive ? audioOnly ? "Capturing sound" : "Capturing"
            : state != LiveState.Live ? "GOING LIVE…"
            : audioOnly ? "ON AIR" : "LIVE")
        + (micOn ? " · MIC ON" : "");

    private float lastX, lastWidth;
    private float? home;
    private bool placed, wasSmall, shrunk;

    /// <summary>
    /// Where the window's left edge belongs, once per drawn frame. The full bar always ends inside the screen, so Stop can be reached,
    /// and the small form goes back to where it was. The window's width follows its content a frame later.
    /// </summary>
    public float PlaceX(float x, float width, bool small, bool mouseDown, float screenLeft, float screenRight)
    {
        if (placed && (mouseDown ? x != lastX : Math.Abs(x - lastX) > 1.5f)) home = null; // the player moved it, however slowly
        if (placed && wasSmall && width < lastWidth)
        {
            var rightHalf = x + lastWidth / 2 > (screenLeft + screenRight) / 2;
            x = home ?? (rightHalf ? x + lastWidth - width : x);
            shrunk = true;
        }
        if (wasSmall && !small && shrunk) (home, shrunk) = (x, false);
        if (!mouseDown && x + width > screenRight) x = screenRight - width;
        if (!mouseDown && small && shrunk && x < screenLeft) x = screenLeft; // the full bar may stick out there: Stop is at its right end
        x = MathF.Truncate(x); // ImGui drops the fraction too
        (lastX, lastWidth, wasSmall, placed) = (x, width, small, true);
        return x;
    }
}
