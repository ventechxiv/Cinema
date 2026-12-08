using System.Text;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;

namespace Cinema.Tests;

public class AudioMixerTests
{
    private const int Frame = AudioLimits.FrameSamples;

    private static float[] Constant(int samples, float value) => Enumerable.Repeat(value, samples).ToArray();

    private static float[] Mix(AudioMixer m)
    {
        var output = new float[Frame];
        m.MixNext(output);
        return output;
    }

    [Fact]
    public void Disabled_inputs_are_ignored_and_mix_is_silent()
    {
        var m = new AudioMixer();
        m.Write(MixerInput.Source, Constant(Frame * 5, 0.5f));
        Assert.Equal(0, m.Buffered(MixerInput.Source));
        Assert.All(Mix(m), s => Assert.Equal(0f, s));
    }

    [Fact]
    public void Input_waits_for_prime_level_before_playing()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.Write(MixerInput.Source, Constant(AudioMixer.PrimeSamples - 2, 0.5f));
        Assert.All(Mix(m), s => Assert.Equal(0f, s)); // not primed yet, nothing consumed
        m.Write(MixerInput.Source, Constant(2, 0.5f));
        Assert.All(Mix(m), s => Assert.Equal(0.5f, s));
        Assert.Equal(AudioMixer.PrimeSamples - Frame, m.Buffered(MixerInput.Source));
    }

    [Fact]
    public void Inputs_are_summed_with_gain_and_mute()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.SetEnabled(MixerInput.Mic, true);
        m.SetGain(MixerInput.Source, 0.5f, muted: false);
        m.SetGain(MixerInput.Mic, 1f, muted: false);
        m.Write(MixerInput.Source, Constant(AudioMixer.PrimeSamples, 0.4f));
        m.Write(MixerInput.Mic, Constant(AudioMixer.PrimeSamples, 0.1f));
        Assert.All(Mix(m), s => Assert.Equal(0.3f, s, 5));

        m.SetGain(MixerInput.Mic, 1f, muted: true);
        Assert.All(Mix(m), s => Assert.Equal(0.2f, s, 5));
    }

    [Fact]
    public void Mix_is_clamped_and_clipping_is_counted()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.SetEnabled(MixerInput.Mic, true);
        m.SetGain(MixerInput.Source, AudioLimits.MaxVolume, false);
        m.Write(MixerInput.Source, Constant(AudioMixer.PrimeSamples, 0.9f));
        m.Write(MixerInput.Mic, Constant(AudioMixer.PrimeSamples, 0.9f));
        Assert.All(Mix(m), s => Assert.Equal(1f, s));
        var (_, _, mix, counters) = m.TakeLevels();
        Assert.Equal(Frame, counters.ClippedSamples);
        Assert.Equal(0f, mix.PeakDb);
    }

    [Fact]
    public void Running_dry_pads_silence_counts_an_underrun_and_reprimes()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.Write(MixerInput.Source, Constant(AudioMixer.PrimeSamples, 0.25f));
        for (var i = 0; i < AudioMixer.PrimeSamples / Frame; i++) Mix(m);
        var dry = Mix(m);
        Assert.All(dry, s => Assert.Equal(0f, s));
        Assert.Equal(1, m.TakeLevels().Counters.Underruns);

        // Less than the prime level: still silent (re-priming), audio is kept.
        m.Write(MixerInput.Source, Constant(Frame, 0.25f));
        Assert.All(Mix(m), s => Assert.Equal(0f, s));
        Assert.Equal(Frame, m.Buffered(MixerInput.Source));
    }

    [Fact]
    public void Backlog_is_trimmed_to_bound_latency()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.Write(MixerInput.Source, Constant(AudioMixer.MaxBacklogSamples + Frame, 0.1f));
        Assert.Equal(AudioMixer.PrimeSamples, m.Buffered(MixerInput.Source));
        Assert.Equal(1, m.TakeLevels().Counters.Resyncs);
    }

    [Fact]
    public void Huge_writes_never_overflow_the_ring()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Mic, true);
        m.Write(MixerInput.Mic, Constant(AudioLimits.SampleRate * 2 * 3, 0.1f)); // 3 s in one packet
        Assert.True(m.Buffered(MixerInput.Mic) <= AudioMixer.MaxBacklogSamples);
    }

    [Fact]
    public void Stereo_channels_never_swap_after_trimming()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        var samples = new float[AudioMixer.MaxBacklogSamples + Frame + 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = i % 2 == 0 ? 0.5f : -0.5f; // L = +, R = −
        m.Write(MixerInput.Source, samples);
        var output = Mix(m);
        for (var i = 0; i < output.Length; i++) Assert.Equal(i % 2 == 0 ? 0.5f : -0.5f, output[i]);
    }

    [Fact]
    public void Silence_packets_keep_the_input_flowing()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.WriteSilence(MixerInput.Source, AudioMixer.PrimeSamples + 5000);
        Assert.Equal(AudioMixer.PrimeSamples + 5000, m.Buffered(MixerInput.Source));
        Mix(m);
        Assert.Equal(0, m.TakeLevels().Counters.Underruns);
    }

    [Fact]
    public void Meters_report_post_gain_levels_and_reset()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.SetGain(MixerInput.Source, 0.5f, false);
        m.Write(MixerInput.Source, Constant(AudioMixer.PrimeSamples, 1f));
        Mix(m);
        var (source, mic, mix, counters) = m.TakeLevels();
        Assert.Equal(-6.02f, source.PeakDb, 1);
        Assert.Equal(-6.02f, source.RmsDb, 1);
        Assert.True(source.Active);
        Assert.False(mic.Active);
        Assert.Equal(-6.02f, mix.PeakDb, 1);
        Assert.Equal(1, counters.FramesMixed);

        var (again, _, _, c2) = m.TakeLevels();
        Assert.False(again.Active);
        Assert.Equal(AudioLimits.FloorDb, again.PeakDb);
        Assert.Equal(0, c2.FramesMixed);
    }

    [Fact]
    public void Bad_gain_values_are_safe()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.SetGain(MixerInput.Source, float.NaN, false);
        m.Write(MixerInput.Source, Constant(AudioMixer.PrimeSamples, 0.5f));
        Assert.All(Mix(m), s => Assert.Equal(0f, s));
        m.SetGain(MixerInput.Source, 99f, false);
        Assert.All(Mix(m), s => Assert.Equal(1f, s)); // clamped to 2x, then to full scale
    }

    [Fact]
    public void Wrong_output_size_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => new AudioMixer().MixNext(new float[10]));
    }

    [Fact]
    public async Task Concurrent_writers_and_mixer_do_not_corrupt_state()
    {
        var m = new AudioMixer();
        m.SetEnabled(MixerInput.Source, true);
        m.SetEnabled(MixerInput.Mic, true);
        var packet = Constant(Frame, 0.1f);
        var writers = Enumerable.Range(0, 2).Select(i => Task.Run(() =>
        {
            for (var n = 0; n < 2000; n++) m.Write((MixerInput)i, packet);
        })).ToArray();
        var output = new float[Frame];
        for (var n = 0; n < 2000; n++) m.MixNext(output);
        await Task.WhenAll(writers);
        Assert.InRange(m.Buffered(MixerInput.Source), 0, AudioMixer.MaxBacklogSamples);
        Assert.All(output, s => Assert.InRange(s, -1f, 1f));
    }

    [Theory]
    [InlineData(1.0, 0f)]
    [InlineData(0.5, -6.02f)]
    [InlineData(0.0, AudioLimits.FloorDb)]
    [InlineData(4.0, 0f)] // above full scale reads 0
    [InlineData(double.NaN, AudioLimits.FloorDb)]
    public void Db_conversion(double linear, float expected)
    {
        Assert.Equal(expected, AudioLimits.ToDb(linear), 1);
    }
}

public class AudioResolverTests
{
    private static readonly CaptureSourceInfo Monitor = new("monitor:DISPLAY1", CaptureSourceKind.Monitor, "Monitor 1", null, 1920, 1080, true, false);
    private static readonly CaptureSourceInfo Browser = new("window:AB", CaptureSourceKind.Window, "Video", "msedge", 800, 600, false, false);
    private static readonly AudioAppInfo[] Apps =
    [
        new(10, "Spotify", false, false),
        new(11, "spotify", true, false),
        new(20, "ffxiv_dx11", true, true),
    ];

    private static AudioPreferences Prefs(AudioChoice choice, string? app = null, bool mic = false) =>
        new(choice, app, 1f, false, mic, null, 1f, false);

    [Fact]
    public void Automatic_follows_the_source_kind()
    {
        Assert.Equal(AudioCaptureMode.CapturedWindow, AudioResolver.Resolve(Prefs(AudioChoice.Automatic), Browser, Apps, out _).Mode);
        Assert.Equal(AudioCaptureMode.Desktop, AudioResolver.Resolve(Prefs(AudioChoice.Automatic), Monitor, Apps, out _).Mode);
    }

    [Fact]
    public void Application_resolves_by_name_preferring_the_playing_instance()
    {
        var o = AudioResolver.Resolve(Prefs(AudioChoice.Application, "SPOTIFY"), Monitor, Apps, out var problem);
        Assert.Null(problem);
        Assert.Equal(AudioCaptureMode.Application, o.Mode);
        Assert.Equal(11, o.ProcessId);
        Assert.Null(IpcValidator.ValidateAudio(o));
    }

    [Fact]
    public void Missing_application_turns_source_audio_off_and_explains()
    {
        var o = AudioResolver.Resolve(Prefs(AudioChoice.Application, "vlc"), Monitor, Apps, out var problem);
        Assert.Equal(AudioCaptureMode.Off, o.Mode); // never silently widened to desktop audio
        Assert.Equal(0, o.ProcessId);
        Assert.Contains("vlc", problem);
        Assert.Null(IpcValidator.ValidateAudio(o));

        AudioResolver.Resolve(Prefs(AudioChoice.Application, null), Monitor, Apps, out problem);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Volumes_are_clamped_and_mic_follows_the_request()
    {
        var p = new AudioPreferences(AudioChoice.Desktop, null, 9f, false, true, " ", float.NaN, true);
        var o = AudioResolver.Resolve(p, Monitor, Apps, out _);
        Assert.Equal(AudioLimits.MaxVolume, o.Volume);
        Assert.Equal(1f, o.MicVolume);
        Assert.True(o.MicEnabled);
        Assert.Null(o.MicDeviceId);
        Assert.Null(IpcValidator.ValidateAudio(o));
    }

    [Fact]
    public void Description_names_what_is_captured()
    {
        Assert.Contains("except FFXIV", AudioResolver.Describe(new AudioOptions(AudioCaptureMode.Desktop, 0, 1, false, false, null, 1, false), Monitor, Apps));
        Assert.Contains("msedge", AudioResolver.Describe(new AudioOptions(AudioCaptureMode.CapturedWindow, 0, 1, false, false, null, 1, false), Browser, Apps));
        Assert.Contains("spotify", AudioResolver.Describe(new AudioOptions(AudioCaptureMode.Application, 11, 1, false, false, null, 1, false), Monitor, Apps));
        Assert.Equal("no audio", AudioResolver.Describe(null, Monitor, Apps));
    }
}

public class AudioIpcTests
{
    private static readonly AudioOptions Valid = new(AudioCaptureMode.Application, 42, 1f, false, true, "{0.0.1.00000000}.{e7364f90-c713-4c24-9204-f63aed7d95f8}", 1.5f, false);

    [Fact]
    public void Audio_messages_round_trip()
    {
        var levels = new AudioLevels(3, new AudioMeterReading(-6f, -12f, true), AudioMeterReading.Silent, new AudioMeterReading(-3f, -9f, true), 21.5, 8.25, 1, 0, 7);
        var list = new AudioSourceList([new AudioAppInfo(5, "vlc", true, false)], [new AudioDeviceInfo("{0.0.1.00000000}.{abc}", "Mic", true)]);
        var start = new StartCapture(1, "monitor:DISPLAY1", CaptureOptions.Default with { Audio = Valid });
        foreach (IpcMessage message in new IpcMessage[] { levels, list, start, new ListAudioSources() })
        {
            var decoded = IpcFraming.Decode(IpcFraming.Encode(message)[4..]);
            Assert.Null(IpcValidator.Validate(decoded));
            Assert.Equal(Serialize(message), Serialize(decoded));
        }
    }

    private static string Serialize(IpcMessage m) => Encoding.UTF8.GetString(IpcFraming.Encode(m));

    [Fact]
    public void Options_without_audio_are_still_valid()
    {
        Assert.Null(IpcValidator.ValidateOptions(CaptureOptions.Default));
    }

    [Theory]
    [InlineData("pid-without-application")]
    [InlineData("application-without-pid")]
    [InlineData("volume-nan")]
    [InlineData("volume-too-loud")]
    [InlineData("mic-volume-negative")]
    [InlineData("mic-device-path")]
    [InlineData("mode-undefined")]
    public void Hostile_audio_options_are_rejected(string kind)
    {
        var bad = kind switch
        {
            "pid-without-application" => Valid with { Mode = AudioCaptureMode.Desktop },
            "application-without-pid" => Valid with { ProcessId = 0 },
            "volume-nan" => Valid with { Volume = float.NaN },
            "volume-too-loud" => Valid with { Volume = 50f },
            "mic-volume-negative" => Valid with { MicVolume = -1f },
            "mic-device-path" => Valid with { MicDeviceId = @"..\..\Windows\System32" },
            _ => Valid with { Mode = (AudioCaptureMode)99 },
        };
        Assert.NotNull(IpcValidator.ValidateOptions(CaptureOptions.Default with { Audio = bad }));
    }

    [Fact]
    public void Hostile_levels_and_lists_are_rejected()
    {
        var ok = new AudioMeterReading(-6f, -12f, true);
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(0, ok, ok, ok, 1, 1, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(1, ok with { PeakDb = float.NaN }, ok, ok, 1, 1, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(1, ok with { PeakDb = 12f }, ok, ok, 1, 1, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(1, ok, ok, ok, double.PositiveInfinity, 1, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(1, ok, ok, ok, 1, 1, -1, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioSourceList([new AudioAppInfo(0, "x", false, false)], [])));
        Assert.NotNull(IpcValidator.Validate(new AudioSourceList([new AudioAppInfo(1, "", false, false)], [])));
        Assert.NotNull(IpcValidator.Validate(new AudioSourceList([], [new AudioDeviceInfo("bad id/../", "Mic", false)])));
        var tooMany = Enumerable.Range(1, AudioLimits.MaxApps + 1).Select(i => new AudioAppInfo(i, "a", false, false)).ToList();
        Assert.NotNull(IpcValidator.Validate(new AudioSourceList(tooMany, [])));
    }
}

public class CaptureControllerAudioTests
{
    private readonly List<IpcMessage> sent = [];
    private readonly CaptureController c;
    private static readonly CaptureSourceInfo Monitor = new("monitor:DISPLAY1", CaptureSourceKind.Monitor, "Monitor 1", null, 1920, 1080, true, false);
    private static readonly AudioOptions Desktop = new(AudioCaptureMode.Desktop, 0, 1f, false, false, null, 1f, false);
    private static readonly AudioOptions DesktopAndMic = Desktop with { MicEnabled = true };

    public CaptureControllerAudioTests()
    {
        c = new CaptureController(sent.Add);
        c.OnConnecting();
        c.OnConnected();
        c.Handle(new SourceList([Monitor]));
        c.Select(Monitor.Id);
        sent.Clear();
    }

    private int StartedSession() => sent.OfType<StartCapture>().Last().SessionId;

    [Fact]
    public void Starting_with_the_mic_needs_its_own_consent()
    {
        Assert.True(c.SetOptions(CaptureOptions.Default with { Audio = DesktopAndMic }));
        Assert.Equal(StartResult.MicConsentRequired, c.RequestStart(userConsented: true, micConsented: false));
        Assert.Empty(sent);
        Assert.Equal(StartResult.Sent, c.RequestStart(userConsented: true, micConsented: true));
        Assert.True(sent.OfType<StartCapture>().Single().Options.Audio!.MicEnabled);
        Assert.True(c.MicLive);
    }

    [Fact]
    public void Turning_the_mic_on_mid_capture_needs_consent_but_turning_it_off_does_not()
    {
        c.SetOptions(CaptureOptions.Default with { Audio = Desktop });
        c.RequestStart(true);
        sent.Clear();

        Assert.False(c.SetOptions(CaptureOptions.Default with { Audio = DesktopAndMic }));
        Assert.Empty(sent);
        Assert.False(c.MicLive);

        Assert.True(c.SetOptions(CaptureOptions.Default with { Audio = DesktopAndMic }, micConsented: true));
        Assert.True(sent.OfType<UpdateCaptureOptions>().Single().Options.Audio!.MicEnabled);
        Assert.True(c.MicLive);

        // Volume changes while the mic is already on don't ask again.
        Assert.True(c.SetOptions(CaptureOptions.Default with { Audio = DesktopAndMic with { MicVolume = 0.5f } }));
        Assert.True(c.SetOptions(CaptureOptions.Default with { Audio = Desktop }));
        Assert.False(c.MicLive);
    }

    [Fact]
    public void The_mic_is_off_again_after_any_stop()
    {
        c.SetOptions(CaptureOptions.Default with { Audio = DesktopAndMic });
        c.RequestStart(true, micConsented: true);
        c.RequestStop();
        Assert.False(c.Options.Audio!.MicEnabled);
        Assert.Equal(AudioCaptureMode.Desktop, c.Options.Audio.Mode); // other audio settings kept

        c.SetOptions(CaptureOptions.Default with { Audio = DesktopAndMic });
        c.RequestStart(true, micConsented: true);
        c.Handle(new CaptureStopped(StartedSession(), StopReason.EmergencyStop, null));
        Assert.False(c.Options.Audio!.MicEnabled);
        Assert.False(c.MicLive);
    }

    [Fact]
    public void Levels_are_kept_only_for_the_active_session()
    {
        c.SetOptions(CaptureOptions.Default with { Audio = Desktop });
        c.RequestStart(true);
        var session = StartedSession();
        var m = new AudioMeterReading(-10f, -20f, true);
        c.Handle(new AudioLevels(session + 1, m, m, m, 1, 1, 0, 0, 0));
        Assert.Null(c.Levels);
        c.Handle(new AudioLevels(session, m, m, m, 1, 1, 0, 0, 0));
        Assert.NotNull(c.Levels);
        c.RequestStop();
        Assert.Null(c.Levels);
    }

    [Fact]
    public void Audio_source_list_is_stored_and_refresh_asks_again()
    {
        c.Handle(new AudioSourceList([new AudioAppInfo(5, "vlc", true, false)], [new AudioDeviceInfo("{a}", "Mic", true)]));
        Assert.Single(c.AudioApps);
        Assert.Single(c.Microphones);
        c.RefreshAudioSources();
        Assert.IsType<ListAudioSources>(sent.Last());
    }
}

public class AudioLevelsValidationTests
{
    private static readonly AudioMeterReading Ok = new(-6f, -12f, true);

    [Fact]
    public void Video_age_may_be_negative_within_reason()
    {
        // WGC stamps frames with their target present time, ~10-15 ms ahead of "now".
        Assert.Null(IpcValidator.Validate(new AudioLevels(1, Ok, Ok, Ok, 11, -13.5, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(1, Ok, Ok, Ok, 11, -5_000, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(1, Ok, Ok, Ok, 11, double.NaN, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new AudioLevels(1, Ok, Ok, Ok, -1, 0, 0, 0, 0)));
    }
}
