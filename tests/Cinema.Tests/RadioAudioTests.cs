using Cinema.Shared.Audio;

namespace Cinema.Tests;

/// <summary>A108/A109: Radio presets, capacity hint, signal measurements and Talk-over ducking.</summary>
public class RadioAudioTests
{
    [Theory]
    [InlineData(RadioQuality.Standard, 96)]
    [InlineData(RadioQuality.High, 128)]
    [InlineData(RadioQuality.Studio, 160)]
    public void Presets(RadioQuality q, int kbps) => Assert.Equal(kbps, RadioAudio.BitrateKbps(q));

    [Fact]
    public void Music_is_sent_without_dtx() => Assert.False(RadioAudio.Dtx);

    [Theory]
    [InlineData(RadioQuality.Standard, 216, 120)]
    [InlineData(RadioQuality.High, 280, 152)]
    [InlineData(RadioQuality.Studio, 344, 184)]
    public void Cost_per_listener_counts_the_redundant_copy(RadioQuality q, int withRed, int without)
    {
        Assert.Equal(withRed, RadioAudio.PerListenerKbps(q, red: true));
        Assert.Equal(without, RadioAudio.PerListenerKbps(q, red: false));
    }

    [Theory]
    [InlineData(10, RadioQuality.Standard, true, 37)]   // 8000 / (2 × 96 + 24)
    [InlineData(10, RadioQuality.Standard, false, 66)]  // 8000 / (96 + 24)
    [InlineData(10, RadioQuality.Studio, true, 23)]     // 8000 / 344
    [InlineData(1, RadioQuality.Studio, true, 2)]
    [InlineData(0, RadioQuality.Standard, true, 0)]
    [InlineData(double.NaN, RadioQuality.Standard, false, 0)]
    public void Listeners_for_an_upload_speed(double mbps, RadioQuality q, bool red, int listeners) =>
        Assert.Equal(listeners, RadioAudio.ListenersFor(mbps, q, red));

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
    public void Ducking_goes_down_by_the_depth_while_talking_and_back_after()
    {
        var d = new Ducker { Enabled = true, DepthDb = 12 };
        for (var i = 0; i < 50; i++) d.Next(-20);           // 500 ms of talking
        Assert.Equal(-12, 20 * Math.Log10(d.Gain), 0.2);
        for (var i = 0; i < 20; i++) d.Next(-90);           // 200 ms pause: inside the hold
        Assert.Equal(-12, 20 * Math.Log10(d.Gain), 0.2);
        for (var i = 0; i < 500; i++) d.Next(-90);          // 5 s quiet
        Assert.Equal(1, d.Gain, 3);
    }

    [Fact]
    public void Ducking_is_smooth_no_jumps()
    {
        var d = new Ducker { Enabled = true, DepthDb = 18 };
        var last = d.Gain;
        for (var i = 0; i < 400; i++)
        {
            var g = d.Next(i < 100 ? -10 : -90);
            Assert.True(Math.Abs(20 * Math.Log10(g) - 20 * Math.Log10(last)) < 3.5, $"step {i}: {last} → {g}");
            last = g;
        }
    }

    [Fact]
    public void Attack_takes_about_60_ms_and_release_about_half_a_second()
    {
        var d = new Ducker { Enabled = true, DepthDb = 12 };
        var target = (float)Math.Pow(10, -12 / 20.0);
        var frames = 0;
        while (d.Gain > 1 - (1 - target) * 0.63f) { d.Next(-20); frames++; }
        Assert.InRange(frames * 10, 40, 80);  // one time constant
        for (var i = 0; i < 100; i++) d.Next(-20);
        var up = 0;
        while (d.Gain < target + (1 - target) * 0.63f) { d.Next(-90); up++; }
        Assert.InRange(up * 10, 300 + 400, 300 + 600); // hold, then one time constant
    }

    [Fact]
    public void Depth_is_clamped_and_off_means_no_ducking()
    {
        Assert.Equal(6, new Ducker { DepthDb = 1 }.DepthDb);
        Assert.Equal(18, new Ducker { DepthDb = 40 }.DepthDb);
        var off = new Ducker { Enabled = false };
        for (var i = 0; i < 50; i++) off.Next(-10);
        Assert.Equal(1, off.Gain);
    }

    [Fact]
    public void Ramp_moves_the_gain_across_the_frame()
    {
        var f = Enumerable.Repeat(1f, AudioLimits.FrameSamples).ToArray();
        Ducker.Ramp(f, 1f, 0.5f);
        Assert.Equal(0.5f, f[^1], 3);
        Assert.True(f[0] > 0.99f);
    }

    [Fact]
    public void Mixer_ducks_the_source_while_the_mic_is_heard_and_never_otherwise()
    {
        static float RunDb(bool talkOver, bool micTalking)
        {
            var mixer = new AudioMixer();
            mixer.SetEnabled(MixerInput.Source, true);
            mixer.SetEnabled(MixerInput.Mic, true);
            mixer.SetTalkOver(talkOver, 12f);
            var frame = new float[AudioLimits.FrameSamples];
            var source = Enumerable.Repeat(0.25f, AudioLimits.FrameSamples).ToArray();
            var mic = Enumerable.Repeat(micTalking ? 0.1f : 0f, AudioLimits.FrameSamples).ToArray();
            for (var i = 0; i < 4; i++) { mixer.Write(MixerInput.Source, source); mixer.Write(MixerInput.Mic, mic); }
            for (var i = 0; i < 100; i++)
            {
                mixer.Write(MixerInput.Source, source);
                mixer.Write(MixerInput.Mic, mic);
                mixer.MixNext(frame);
            }
            // The mix is source*gain + mic: take the mic out to read the source's gain.
            var sourcePart = frame[^1] - mic[^1];
            return 20f * MathF.Log10(sourcePart / 0.25f);
        }
        Assert.Equal(-12f, RunDb(talkOver: true, micTalking: true), 0.5f);
        Assert.Equal(0f, RunDb(talkOver: true, micTalking: false), 0.05f);
        Assert.Equal(0f, RunDb(talkOver: false, micTalking: true), 0.05f);
    }

    [Fact]
    public void Radio_sources_resolve_without_falling_back_to_something_broader()
    {
        var apps = new List<AudioAppInfo> { new(42, "musicplayer", true, false) };
        RadioPreferences P(AudioChoice c, string? app = null, bool mic = false) => new(c, app, 1f, false, mic, null, 1f, false, true, 30f, true);

        var desktop = RadioAudio.Resolve(P(AudioChoice.Desktop), apps, out var problem);
        Assert.Equal(AudioCaptureMode.Desktop, desktop.Mode);
        Assert.Null(problem);
        Assert.False(desktop.TalkOver);             // no mic, no talk-over
        Assert.False(desktop.MicNoiseSuppression);
        Assert.Equal(AudioCaptureMode.Desktop, RadioAudio.Resolve(P(AudioChoice.Automatic), apps, out _).Mode); // no window to match

        var app = RadioAudio.Resolve(P(AudioChoice.Application, "musicplayer", mic: true), apps, out problem);
        Assert.Equal((AudioCaptureMode.Application, 42), (app.Mode, app.ProcessId));
        Assert.True(app.TalkOver && app.MicNoiseSuppression);
        Assert.Equal(Ducker.MaxDepthDb, app.TalkOverDepthDb); // clamped
        Assert.Null(Cinema.Shared.Ipc.IpcValidator.ValidateAudioOnly(app));
        Assert.Equal("musicplayer + microphone", RadioAudio.Describe(app, apps));

        var missing = RadioAudio.Resolve(P(AudioChoice.Application, "gone"), apps, out problem);
        Assert.True(missing.IsSilent);
        Assert.NotNull(problem);

        var micOnly = RadioAudio.Resolve(P(AudioChoice.Off, mic: true), apps, out problem);
        Assert.Equal((AudioCaptureMode.Off, true), (micOnly.Mode, micOnly.MicEnabled));
        Assert.Equal("microphone", RadioAudio.Describe(micOnly, apps));
        Assert.NotNull(RadioAudio.Resolve(P(AudioChoice.Off), apps, out problem) is { IsSilent: true } ? problem : null);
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

    [Fact]
    public void Video_broadcasts_send_sound_at_up_to_96_kbps_with_dtx_off_and_red_on()
    {
        Assert.Equal(96, BroadcastAudio.VideoBitrateKbps);
        Assert.False(BroadcastAudio.VideoDtx);
        Assert.True(BroadcastAudio.VideoRed);
    }
}
