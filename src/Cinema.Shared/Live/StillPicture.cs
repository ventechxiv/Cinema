using Cinema.Shared.Capture;

namespace Cinema.Shared.Live;

/// <summary>
/// A139: Windows delivers a picture only when the source changes, so a paused video or a still window delivers none.
/// Says when the last picture must be sent again: nothing sent yet, a new crop not sent yet (viewers would keep seeing
/// what was just cropped out), or nothing for a while (people who join later need a picture too).
/// Asked from a timer, told from the thread that sends.
/// </summary>
public sealed class StillPicture(long ticksPerSecond)
{
    /// <summary>How long viewers may go without a picture.</summary>
    public const double RepeatSeconds = 0.5;
    /// <summary>
    /// After the first picture and after a new crop it repeats faster for a while: a new video track needs several pictures
    /// before viewers see it.
    /// </summary>
    public const double EagerRepeatSeconds = 0.05, EagerSeconds = 5;

    private readonly object gate = new();
    private CaptureRegion? sentRegion;
    private long sentAt, changedAt;
    private bool sent;

    /// <summary>A picture with this crop (null = the whole source) went out.</summary>
    public void Sent(CaptureRegion? region, long now)
    {
        lock (gate)
        {
            if (!sent || sentRegion != region) changedAt = now;
            (sent, sentRegion, sentAt) = (true, region, now);
        }
    }

    public bool Needed(CaptureRegion? region, long now)
    {
        lock (gate)
        {
            if (!sent || sentRegion != region) return true;
            var every = now - changedAt < EagerSeconds * ticksPerSecond ? EagerRepeatSeconds : RepeatSeconds;
            return now - sentAt >= every * ticksPerSecond;
        }
    }
}
