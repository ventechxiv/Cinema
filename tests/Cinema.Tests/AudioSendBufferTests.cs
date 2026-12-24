using Cinema.Shared.Audio;

namespace Cinema.Tests;

/// <summary>A131: sound waiting to be sent, and what a busy PC does to it.</summary>
public class AudioSendBufferTests
{
    private static float[] Frame(float v) => [v, v];

    [Fact]
    public void Everything_waiting_comes_out_together_in_order()
    {
        using var b = new AudioSendBuffer(6);
        for (var i = 1; i <= 3; i++) Assert.True(b.Add(Frame(i)));
        Assert.Equal(new float[] { 1, 1, 2, 2, 3, 3 }, b.Take(10, default));
    }

    [Fact]
    public void A_batch_is_limited_and_the_rest_stays()
    {
        using var b = new AudioSendBuffer(6);
        for (var i = 1; i <= 5; i++) b.Add(Frame(i));
        Assert.Equal(new float[] { 1, 1, 2, 2, 3, 3 }, b.Take(3, default));
        Assert.Equal(new float[] { 4, 4, 5, 5 }, b.Take(3, default));
    }

    [Fact]
    public void Full_drops_the_oldest_and_counts_it()
    {
        using var b = new AudioSendBuffer(2);
        Assert.True(b.Add(Frame(1)));
        Assert.True(b.Add(Frame(2)));
        Assert.False(b.Add(Frame(3)));
        Assert.Equal(new float[] { 2, 2, 3, 3 }, b.Take(10, default));
        var (average, max, dropped) = b.TakeStats();
        Assert.Equal(1, average); // 0, 1 and 2 were waiting
        Assert.Equal(2, max);
        Assert.Equal(1, dropped);
        Assert.Equal((0, 0, 0), b.TakeStats());
    }

    [Fact]
    public void The_mixers_buffer_is_copied()
    {
        using var b = new AudioSendBuffer(2);
        var reused = Frame(1);
        b.Add(reused);
        reused[0] = 9;
        Assert.Equal(1, b.Take(1, default)[0]);
    }

    [Fact]
    public async Task Take_waits_for_sound_and_stops_when_asked()
    {
        using var b = new AudioSendBuffer(2);
        using var stop = new CancellationTokenSource();
        var take = Task.Run(() => b.Take(1, stop.Token));
        await Task.Delay(30);
        Assert.False(take.IsCompleted);
        b.Add(Frame(7));
        Assert.Equal(7, (await take.WaitAsync(TimeSpan.FromSeconds(5)))[0]);

        var second = Task.Run(() => b.Take(1, stop.Token));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Limits_are_small_with_a_picture_and_roomy_without()
    {
        Assert.Equal(new AudioSendLimits(6, 100, 0), AudioSendLimits.For(audioOnly: false)); // unchanged since A63
        var radio = AudioSendLimits.For(audioOnly: true);
        Assert.True(radio.QueueFrames * 10 + radio.SourceQueueMs <= 600);
        Assert.InRange(radio.LeadMs, 100, radio.SourceQueueMs);
        Assert.All(new[] { radio.SourceQueueMs, radio.LeadMs }, ms => Assert.Equal(0, ms % 10)); // LiveKit wants whole 10 ms
    }

    /// <summary>
    /// Simulated in 1 ms steps: the mixer adds a frame every 10 ms, LiveKit plays one every 10 ms, and the
    /// sender gets no time at all during each stall. The same stalls with the old and the new limits.
    /// </summary>
    [Fact]
    public void Stalls_that_were_heard_before_are_not_heard_now()
    {
        var old = Simulate(AudioSendLimits.WithVideo, batch: 1, callMs: 2, stallMs: 180);
        var now = Simulate(AudioSendLimits.AudioOnly, AudioSendLimits.MaxBatchFrames, callMs: 2, stallMs: 180);
        Assert.True(old.Dropped > 0 && old.Gaps > 0);
        Assert.Equal((0, 0), now);
    }

    /// <summary>Every call takes 14 ms: one frame per call falls behind for good, batches keep up.</summary>
    [Fact]
    public void Slow_calls_are_caught_up_with_batches()
    {
        Assert.True(Simulate(AudioSendLimits.AudioOnly, batch: 1, callMs: 14, stallMs: 0).Dropped > 0);
        Assert.Equal((0, 0), Simulate(AudioSendLimits.AudioOnly, AudioSendLimits.MaxBatchFrames, callMs: 14, stallMs: 0));
    }

    private static (long Dropped, int Gaps) Simulate(AudioSendLimits limits, int batch, int callMs, int stallMs)
    {
        using var b = new AudioSendBuffer(limits.QueueFrames);
        int source = limits.LeadMs / 10, waiting = 0, freeAt = 0, gaps = 0;
        var started = false;
        for (var ms = 0; ms < 20_000; ms++)
        {
            if (ms % 10 == 0 && b.Add(Frame(1))) waiting++;
            var stalled = stallMs > 0 && ms % 1000 < stallMs && ms >= 1000;
            if (!stalled && ms >= freeAt && waiting > 0 && source * 10 < limits.SourceQueueMs)
            {
                var n = b.Take(batch, default).Length / 2;
                waiting -= n;
                source += n;
                freeAt = ms + callMs;
                started = true;
            }
            if (ms % 10 != 5 || !started) continue;
            if (source > 0) source--;
            else gaps++;
        }
        return (b.TakeStats().Dropped, gaps);
    }
}
