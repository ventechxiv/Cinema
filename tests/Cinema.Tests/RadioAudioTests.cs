using Cinema.Shared.Audio;

namespace Cinema.Tests;

/// <summary>A108: Radio presets, capacity hint and signal measurements.</summary>
public class RadioAudioTests
{
    [Theory]
    [InlineData(RadioQuality.Standard, 128)]
    [InlineData(RadioQuality.High, 192)]
    [InlineData(RadioQuality.Studio, 256)]
    public void Presets(RadioQuality q, int kbps) => Assert.Equal(kbps, RadioAudio.BitrateKbps(q));

    [Fact]
    public void Music_is_sent_without_dtx_or_red()
    {
        Assert.False(RadioAudio.Dtx);
        Assert.False(RadioAudio.Red);
    }

    [Theory]
    [InlineData(10, RadioQuality.Standard, 52)]   // 8000 / 152
    [InlineData(10, RadioQuality.Studio, 28)]     // 8000 / 280
    [InlineData(1, RadioQuality.Studio, 2)]
    [InlineData(0, RadioQuality.Standard, 0)]
    [InlineData(double.NaN, RadioQuality.Standard, 0)]
    public void Listeners_for_an_upload_speed(double mbps, RadioQuality q, int listeners) =>
        Assert.Equal(listeners, RadioAudio.ListenersFor(mbps, q));

    private static short[] Sine(double amp, int frames, bool left = true, bool right = true)
    {
        var d = new short[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            var v = (short)(amp * 32767 * Math.Sin(2 * Math.PI * 1000 * i / 48000.0));
            d[i * 2] = left ? v : (short)0;
            d[i * 2 + 1] = right ? v : (short)0;
        }
        return d;
    }

    [Fact]
    public void Rms_of_a_sine_is_3_db_below_its_peak()
    {
        var d = Sine(0.5, 48000);
        Assert.Equal(20 * Math.Log10(0.5 / Math.Sqrt(2)), SignalStats.RmsDb(d, 2, 0), 1);
        Assert.Equal(AudioLimits.FloorDb, SignalStats.RmsDb(Sine(0.5, 4800, right: false), 2, 1));
    }

    [Fact]
    public void Onset_is_the_first_loud_frame()
    {
        var d = new short[2000 * 2];
        d[700 * 2] = 10000;
        Assert.Equal(700, SignalStats.FindOnset(d, 2, 0, 0.1, 0, 2000));
        Assert.Equal(-1, SignalStats.FindOnset(d, 2, 1, 0.1, 0, 2000));
        Assert.Equal(-1, SignalStats.FindOnset(d, 2, 0, 0.1, 701, 2000));
    }

    [Fact]
    public void Listening_label_only_for_sound_without_picture()
    {
        var radio = new Cinema.Shared.Ipc.WatchStatus(1, Cinema.Shared.Live.LiveState.Live, null, "DJ", 0, true, null, HasVideo: false);
        Assert.Equal("Listening: lounge", Cinema.Shared.Live.LiveText.Listening(radio, "lounge"));
        Assert.Null(Cinema.Shared.Live.LiveText.Listening(radio with { HasVideo = true }, "lounge"));
        Assert.Null(Cinema.Shared.Live.LiveText.Listening(radio with { Broadcaster = null }, "lounge"));
        Assert.Equal("Audio 129 kbps · clean", Cinema.Shared.Live.LiveText.AudioHealth(129, 0));
    }
}
