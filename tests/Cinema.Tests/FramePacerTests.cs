using Cinema.Shared.Live;

namespace Cinema.Tests;

public class FramePacerTests
{
    private const long Ms = 1_000; // ticks per millisecond at 1 MHz

    private static int Count(FramePacer pacer, IEnumerable<long> times, int fps) => times.Count(t => pacer.TryTake(t, fps));

    private static IEnumerable<long> Times(params double[] intervalsMs)
    {
        double t = 0;
        yield return 0;
        foreach (var d in intervalsMs) yield return (long)((t += d) * Ms);
    }

    [Fact]
    public void Frames_at_the_target_rate_all_pass()
    {
        var pacer = new FramePacer(1_000_000);
        var times = Times(Enumerable.Repeat(1000.0 / 30, 299).ToArray());
        Assert.Equal(300, Count(pacer, times, 30));
    }

    [Fact]
    public void Uneven_frames_below_the_cap_all_pass()
    {
        // ~29 FPS arriving 25 / 44 ms apart: the old "90 % of an interval" rule dropped every 25 ms one (A52).
        var pacer = new FramePacer(1_000_000);
        var gaps = Enumerable.Range(0, 289).Select(i => i % 2 == 0 ? 25.0 : 44.0).ToArray();
        Assert.Equal(290, Count(pacer, Times(gaps), 30));
    }

    [Fact]
    public void A_faster_source_is_limited_to_the_target_on_average()
    {
        var pacer = new FramePacer(1_000_000);
        var times = Times(Enumerable.Repeat(1000.0 / 60, 599).ToArray()); // 10 s at 60 Hz
        var passed = Count(pacer, times, 30);
        Assert.InRange(passed, 299, 302);
    }

    [Fact]
    public void A_burst_after_a_pause_is_capped()
    {
        var pacer = new FramePacer(1_000_000);
        Assert.True(pacer.TryTake(0, 30));
        // One second of nothing, then five frames at once: only the saved-up burst passes.
        var passed = Enumerable.Range(0, 5).Count(_ => pacer.TryTake(1_000 * Ms, 30));
        Assert.Equal((int)FramePacer.Burst, passed);
    }

    [Fact]
    public void Time_going_backwards_does_not_add_frames()
    {
        var pacer = new FramePacer(1_000_000);
        Assert.True(pacer.TryTake(100 * Ms, 30));
        Assert.True(pacer.TryTake(50 * Ms, 30));   // the one saved-up token
        Assert.False(pacer.TryTake(40 * Ms, 30));
    }
}
