namespace Cinema.Shared.Live;

/// <summary>
/// The current delay of one WebRTC jitter buffer (A66). WebRTC reports running totals since joining
/// (total delay in seconds, number of samples or frames emitted); the change between two reads is the
/// recent delay, which is what lip sync needs. The first read falls back to the average so far.
/// </summary>
public sealed class JitterDelayMeter
{
    private double lastTotalSeconds;
    private double lastCount;
    private bool primed;

    /// <summary>Most recent delay in milliseconds; null until known.</summary>
    public double? CurrentMs { get; private set; }

    public double? Update(double totalDelaySeconds, double emittedCount)
    {
        if (!double.IsFinite(totalDelaySeconds) || !double.IsFinite(emittedCount) || totalDelaySeconds < 0 || emittedCount < 0)
            return CurrentMs;
        if (primed && emittedCount < lastCount)
        {
            // The totals restarted (new track or reconnection): start over from these.
            primed = false;
            CurrentMs = null;
        }
        if (!primed)
        {
            if (emittedCount > 0) CurrentMs = totalDelaySeconds * 1000 / emittedCount;
        }
        else if (emittedCount > lastCount && totalDelaySeconds >= lastTotalSeconds)
        {
            CurrentMs = (totalDelaySeconds - lastTotalSeconds) * 1000 / (emittedCount - lastCount);
        }
        lastTotalSeconds = totalDelaySeconds;
        lastCount = emittedCount;
        primed = true;
        return CurrentMs;
    }

    public void Reset()
    {
        primed = false;
        CurrentMs = null;
        lastTotalSeconds = lastCount = 0;
    }
}

/// <summary>
/// How long the viewer holds each picture back so it plays together with its sound (A66). Sound waits
/// longer than pictures on the way (a deeper jitter buffer, the playback buffer and the output device),
/// and pictures are otherwise shown the moment they are decoded, so voices land after the lips move.
/// Called about once a second with the current delays; moves halfway to the new target each time so
/// the picture never jumps, and never holds more than <see cref="MaxHoldMs"/>.
/// </summary>
public sealed class LipSync
{
    /// <summary>Upper bound on the hold, so a stalled sound path can't freeze the picture.</summary>
    public const double MaxHoldMs = 1500; // A68: long links needed more than 500 ms

    /// <summary>Smaller differences are not noticeable and not worth correcting.</summary>
    public const double DeadbandMs = 20;

    public double HoldMs { get; private set; }

    /// <param name="audioMs">Time from arrival to being heard: jitter buffer + playback buffer + device.</param>
    /// <param name="videoMs">Time from arrival to being shown: jitter buffer + hand-off to the game.</param>
    public double Update(double audioMs, double videoMs)
    {
        if (!double.IsFinite(audioMs) || !double.IsFinite(videoMs)) return HoldMs;
        var target = Math.Clamp(audioMs - videoMs, 0, MaxHoldMs);
        if (target < DeadbandMs) target = 0;
        HoldMs += (target - HoldMs) * 0.5;
        if (Math.Abs(HoldMs - target) < 1) HoldMs = target;
        return HoldMs;
    }

    public void Reset() => HoldMs = 0;
}
