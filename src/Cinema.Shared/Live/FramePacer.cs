namespace Cinema.Shared.Live;

/// <summary>
/// Limits a stream of frames to an average rate without dropping frames that merely arrive unevenly.
/// A token bucket: one token per frame interval, at most <see cref="Burst"/> saved up. The earlier rule
/// ("at least 90 % of an interval since the last frame") threw away every early frame, so a ~29 FPS
/// source arriving at 25/40 ms intervals lost about a fifth of its frames against a 30 FPS cap (AUDIT A52).
/// </summary>
public sealed class FramePacer
{
    /// <summary>Frames that may pass back to back after a pause.</summary>
    public const double Burst = 2;

    private readonly long ticksPerSecond;
    private double tokens;
    private long last;
    private bool started;

    public FramePacer(long ticksPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerSecond);
        this.ticksPerSecond = ticksPerSecond;
    }

    /// <summary>True when a frame arriving at <paramref name="now"/> may pass at <paramref name="fps"/> on average.</summary>
    public bool TryTake(long now, int fps)
    {
        fps = Math.Max(1, fps);
        if (!started)
        {
            started = true;
            last = now;
            tokens = Burst - 1;
            return true;
        }
        var elapsed = now - last;
        last = now;
        if (elapsed > 0) tokens = Math.Min(Burst, tokens + elapsed * (double)fps / ticksPerSecond);
        if (tokens < 1) return false;
        tokens -= 1;
        return true;
    }
}
