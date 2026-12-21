using System.Text;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;

namespace Cinema.Tests;

/// <summary>A110/A111: audio-only sessions follow screen capture's rules, one media session at a time, one live rule.</summary>
public class AudioOnlyTests
{
    private readonly List<IpcMessage> sent = [];
    private readonly MediaSessionIds ids = new();
    private readonly CaptureController screen;
    private readonly AudioOnlyController audio;

    private static readonly AudioOptions Desktop = new(AudioCaptureMode.Desktop, 0, 1f, false, false, null, 1f, false);
    private static readonly AudioOptions DesktopAndMic = Desktop with { MicEnabled = true };

    public AudioOnlyTests()
    {
        AudioOnlyController? a = null;
        screen = new CaptureController(sent.Add, null, ids, () => a!.IsActive);
        audio = new AudioOnlyController(sent.Add, ids, () => screen.IsActive);
        a = audio;
        screen.OnConnected();
        audio.OnConnected();
        screen.Handle(new SourceList([new CaptureSourceInfo("monitor:DISPLAY1", CaptureSourceKind.Monitor, "Monitor 1", null, 1920, 1080, true, false)]));
        screen.Select("monitor:DISPLAY1");
        sent.Clear();
    }

    [Fact]
    public void Starts_only_with_a_source_and_consent()
    {
        Assert.Equal(StartResult.NoSourceSelected, audio.RequestStart(true, false, "Desktop audio"));
        Assert.True(audio.SetOptions(Desktop));
        Assert.Equal(StartResult.ConsentRequired, audio.RequestStart(false, false, "Desktop audio"));
        Assert.Empty(sent);
        Assert.Equal(StartResult.Sent, audio.RequestStart(true, false, "Desktop audio"));
        var start = Assert.IsType<StartAudioOnly>(Assert.Single(sent));
        Assert.Equal(AudioCaptureMode.Desktop, start.Audio.Mode);
        Assert.Equal(AudioOnlyState.Starting, audio.State);
        audio.Handle(new AudioOnlyStarted(start.SessionId));
        Assert.Equal(AudioOnlyState.Running, audio.State);
        Assert.Equal("Desktop audio", audio.SourceLabel);
    }

    [Fact]
    public void The_captured_window_mode_is_refused_without_a_window() =>
        Assert.False(audio.SetOptions(Desktop with { Mode = AudioCaptureMode.CapturedWindow }));

    [Fact]
    public void Microphone_needs_its_own_consent_every_time()
    {
        audio.SetOptions(DesktopAndMic);
        Assert.Equal(StartResult.MicConsentRequired, audio.RequestStart(true, false, "Desktop audio"));
        Assert.Equal(StartResult.Sent, audio.RequestStart(true, true, "Desktop audio"));
        Assert.True(audio.MicLive);
        audio.RequestStop();
        Assert.False(audio.Options.MicEnabled); // never carries over
        Assert.Equal(StartResult.Sent, audio.RequestStart(true, false, "Desktop audio"));
        Assert.False(Assert.IsType<StartAudioOnly>(sent[^1]).Audio.MicEnabled);
        // Turning it on during a session needs consent too.
        Assert.False(audio.SetOptions(DesktopAndMic));
        Assert.True(audio.SetOptions(DesktopAndMic, micConsented: true));
        Assert.IsType<UpdateAudioOnly>(sent[^1]);
    }

    [Fact]
    public void A_late_stop_from_an_old_session_never_ends_a_newer_one()
    {
        audio.SetOptions(Desktop);
        audio.RequestStart(true, false, "a");
        var first = ((StartAudioOnly)sent[^1]).SessionId;
        audio.RequestStop();
        audio.RequestStart(true, false, "b");
        var second = ((StartAudioOnly)sent[^1]).SessionId;
        Assert.NotEqual(first, second);
        var stops = 0;
        audio.Stopped += (_, _) => stops++;
        audio.Handle(new AudioOnlyStopped(first, StopReason.Error, "old"));
        Assert.True(audio.IsActive);
        audio.Handle(new AudioOnlyStopped(second, StopReason.EmergencyStop, null));
        Assert.False(audio.IsActive);
        Assert.Equal(1, stops);
        Assert.Equal("Stopped by the emergency hotkey.", audio.LastStopMessage);
    }

    [Fact]
    public void Screen_and_audio_sessions_share_one_id_sequence()
    {
        audio.SetOptions(Desktop);
        audio.RequestStart(true, false, "a");
        var audioId = ((StartAudioOnly)sent[^1]).SessionId;
        audio.RequestStop();
        Assert.Equal(StartResult.Sent, screen.RequestStart(true));
        var screenId = ((StartCapture)sent[^1]).SessionId;
        Assert.NotEqual(audioId, screenId);
        // Levels of the screen capture are not taken by the audio-only controller.
        Assert.False(audio.Handle(new AudioLevels(screenId, AudioMeterReading.Silent, AudioMeterReading.Silent, AudioMeterReading.Silent, 0, 0, 0, 0, 0)));
    }

    [Fact]
    public void Only_one_media_session_at_a_time()
    {
        audio.SetOptions(Desktop);
        Assert.Equal(StartResult.Sent, screen.RequestStart(true));
        Assert.Equal(StartResult.OtherMediaRunning, audio.RequestStart(true, false, "a"));
        Assert.Equal("Stop the screen capture and start audio only?", MediaSessions.SwitchQuestion(MediaKind.AudioOnly, screen.IsActive, audio.IsActive));
        screen.RequestStop();
        Assert.Null(MediaSessions.SwitchQuestion(MediaKind.AudioOnly, screen.IsActive, audio.IsActive));
        Assert.Equal(StartResult.Sent, audio.RequestStart(true, false, "a"));
        Assert.Equal(StartResult.OtherMediaRunning, screen.RequestStart(true));
        Assert.Equal("Stop audio only and start the screen capture?", MediaSessions.SwitchQuestion(MediaKind.Screen, screen.IsActive, audio.IsActive));
    }

    [Fact]
    public void Disconnect_ends_the_session()
    {
        audio.SetOptions(Desktop);
        audio.RequestStart(true, false, "a");
        StopReason? why = null;
        audio.Stopped += (r, _) => why = r;
        audio.OnDisconnected("gone");
        Assert.False(audio.IsActive);
        Assert.Equal(StopReason.Error, why);
        Assert.Equal(StartResult.NotConnected, audio.RequestStart(true, false, "a"));
    }

    // ---- the one live rule for both kinds ----

    private static readonly string Token = DevToken.Mint("k", "secretsecretsecret", "room", "me", "Me", true, false, DateTimeOffset.UtcNow);
    private static readonly LiveVideoSettings Video = new(1280, 720, 30, 2500);

    [Fact]
    public void An_audio_only_broadcast_ends_with_its_session_by_the_same_rule()
    {
        var liveSent = new List<IpcMessage>();
        var live = new LiveController(liveSent.Add);
        live.OnConnected();
        var notices = new List<string>();
        live.Notice += notices.Add;
        Assert.Equal(GoLiveResult.Sent, live.RequestGoLive(true, 12, "wss://x.org", Token, "room", Video, new CaptureRegion(0, 0, 64, 64), true, LiveMode.AudioOnly, 128, audioRed: false));
        var start = Assert.IsType<StartLive>(liveSent[^1]);
        Assert.Equal((LiveMode.AudioOnly, 128, false, 12), (start.Mode, start.AudioBitrateKbps, start.AudioRed, start.MediaSessionId));
        Assert.Null(start.Region); // no picture, no crop
        live.EndIfMediaGone(null, 12);   // the audio-only session still runs
        Assert.True(live.IsLive);
        live.UpdateRegion(new CaptureRegion(0, 0, 32, 32));
        Assert.IsType<StartLive>(liveSent[^1]); // no crop updates for audio
        live.EndIfMediaGone(13, null);   // a screen capture runs now, not ours
        Assert.False(live.IsLive);
        Assert.IsType<StopLive>(liveSent[^1]);
        Assert.Equal("Broadcast ended because the audio capture stopped.", Assert.Single(notices));
    }

    [Fact]
    public void Audio_only_broadcasts_are_validated()
    {
        var ok = new StartLive(1, 2, "wss://x.org", Token, Video, null, true, LiveMode.AudioOnly, 160);
        Assert.Null(IpcValidator.Validate(ok));
        Assert.NotNull(IpcValidator.Validate(ok with { Audio = false }));
        Assert.NotNull(IpcValidator.Validate(ok with { AudioBitrateKbps = 0 }));
        Assert.NotNull(IpcValidator.Validate(ok with { AudioBitrateKbps = 600 }));
        // Video broadcasts keep LiveKit's default audio: no bitrate in them.
        Assert.NotNull(IpcValidator.Validate(ok with { Mode = LiveMode.Video }));
        Assert.Null(IpcValidator.Validate(ok with { Mode = LiveMode.Video, AudioBitrateKbps = 0 }));
    }

    [Fact]
    public void Audio_only_messages_are_validated()
    {
        Assert.Null(IpcValidator.Validate(new StartAudioOnly(1, Desktop)));
        Assert.NotNull(IpcValidator.Validate(new StartAudioOnly(0, Desktop)));
        Assert.NotNull(IpcValidator.Validate(new StartAudioOnly(1, AudioOptions.Off)));
        Assert.NotNull(IpcValidator.Validate(new StartAudioOnly(1, Desktop with { Mode = AudioCaptureMode.CapturedWindow })));
        Assert.NotNull(IpcValidator.Validate(new StartAudioOnly(1, Desktop with { TalkOverDepthDb = 30 })));
        Assert.Null(IpcValidator.Validate(new StartAudioOnly(1, AudioOptions.Off with { MicEnabled = true, MicNoiseSuppression = true })));
        Assert.NotNull(IpcValidator.Validate(new AudioOnlyStopped(0, StopReason.Error, null)));
        Assert.Null(IpcValidator.Validate(new AudioOnlyStopped(null, StopReason.EmergencyStop, null)));
        Assert.NotNull(IpcValidator.Validate(new WatchStatus(1, LiveState.Live, null, "b", 0, true, null, false, 128, 101)));
    }

    public static TheoryData<IpcMessage> NewMessages() =>
    [
        new StartAudioOnly(3, Desktop with { TalkOver = true, TalkOverDepthDb = 9, MicNoiseSuppression = true }),
        new UpdateAudioOnly(3, Desktop),
        new StopAudioOnly(3),
        new AudioOnlyStarted(3),
        new AudioOnlyStopped(3, StopReason.UserRequested, null),
        new StartLive(1, 3, "wss://x.org", Token, Video, null, true, LiveMode.AudioOnly, 128),
        new StartLive(1, 3, "wss://x.org", Token, Video, null, true, LiveMode.AudioOnly, 96, AudioRed: false),
        new LiveStatus(1, LiveState.Live, null, 2, 0, 0, 0, null, ["a"], 131),
        new WatchStatus(1, LiveState.Live, null, "DJ", 0, true, ["b"], false, 129, 0.4),
    ];

    [Theory]
    [MemberData(nameof(NewMessages))]
    public async Task New_messages_round_trip_and_validate(IpcMessage message)
    {
        Assert.Null(IpcValidator.Validate(message));
        using var ms = new MemoryStream();
        await IpcFraming.WriteAsync(ms, message, CancellationToken.None);
        ms.Position = 0;
        var back = await IpcFraming.ReadAsync(ms, CancellationToken.None);
        Assert.NotNull(back);
        Assert.Equal(Encoding.UTF8.GetString(IpcFraming.Encode(message)), Encoding.UTF8.GetString(IpcFraming.Encode(back)));
    }
}
