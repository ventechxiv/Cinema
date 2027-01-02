using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;

namespace Cinema.Tests;

public class DevTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    [Fact]
    public void Token_is_a_valid_hs256_jwt_with_livekit_grants()
    {
        var token = DevToken.Mint("devkey", "secret", "movie night", "id-1", "Alex", canPublish: true, canSubscribe: false, Now, TimeSpan.FromHours(1));
        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.True(DevToken.LooksLikeToken(token));

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes("secret"), Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
        Assert.Equal(expected, FromBase64Url(parts[2]));

        using var header = JsonDocument.Parse(FromBase64Url(parts[0]));
        Assert.Equal("HS256", header.RootElement.GetProperty("alg").GetString());

        using var body = JsonDocument.Parse(FromBase64Url(parts[1]));
        var root = body.RootElement;
        Assert.Equal("devkey", root.GetProperty("iss").GetString());
        Assert.Equal("id-1", root.GetProperty("sub").GetString());
        Assert.Equal("Alex", root.GetProperty("name").GetString());
        Assert.Equal(Now.AddHours(1).ToUnixTimeSeconds(), root.GetProperty("exp").GetInt64());
        Assert.True(root.GetProperty("nbf").GetInt64() <= Now.ToUnixTimeSeconds());
        var video = root.GetProperty("video");
        Assert.Equal("movie night", video.GetProperty("room").GetString());
        Assert.True(video.GetProperty("roomJoin").GetBoolean());
        Assert.True(video.GetProperty("canPublish").GetBoolean());
        Assert.False(video.GetProperty("canSubscribe").GetBoolean());
        Assert.False(video.GetProperty("canPublishData").GetBoolean());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc.def")]
    [InlineData("a.b.c.d")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ4In0.sig with space")]
    public void Malformed_tokens_are_rejected(string? token) => Assert.False(DevToken.LooksLikeToken(token));

    [Fact]
    public void Oversized_token_is_rejected() =>
        Assert.False(DevToken.LooksLikeToken(new string('a', LiveLimits.MaxTokenLength) + ".b.c"));
}

public class LiveTextTests
{
    [Theory]
    [InlineData("ws://127.0.0.1:7880", true)]
    [InlineData("wss://live.example.org", true)]
    [InlineData("wss://live.example.org/rtc", true)]
    [InlineData("http://example.org", false)]
    [InlineData("https://example.org", false)]
    [InlineData("ws://user:pass@example.org", false)]
    [InlineData("wss://example.org/?token=x", false)]
    [InlineData("wss://example.org/#x", false)]
    [InlineData("file:///c:/x", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void Server_urls(string url, bool ok) => Assert.Equal(ok, LiveText.IsServerUrl(url, out _));

    [Fact]
    public void Local_addresses_are_recognised()
    {
        Assert.True(LiveText.IsLocal("ws://127.0.0.1:7880"));
        Assert.True(LiveText.IsLocal("ws://localhost:7880"));
        Assert.False(LiveText.IsLocal("ws://192.168.1.10:7880"));
    }

    [Theory]
    [InlineData("movie night", true)]
    [InlineData("room_1-a", true)]
    [InlineData("", false)]
    [InlineData(" padded", false)]
    [InlineData("bad/room", false)]
    [InlineData("emoji😀", false)]
    public void Room_names(string room, bool ok) => Assert.Equal(ok, LiveText.IsRoomName(room));

    [Fact]
    public void Display_names_reject_control_characters_and_length()
    {
        Assert.True(LiveText.IsDisplayName("Alex Example"));
        Assert.False(LiveText.IsDisplayName("a\nb"));
        Assert.False(LiveText.IsDisplayName(new string('x', LiveLimits.MaxNameLength + 1)));
        Assert.False(LiveText.IsDisplayName(""));
    }
}

public class LiveControllerTests
{
    private const string Url = "ws://127.0.0.1:7880";
    private static readonly string Token = DevToken.Mint("devkey", "secret", "room", "me", "Me", true, true, DateTimeOffset.UtcNow);
    private static readonly LiveVideoSettings Video = new(1280, 720, 30, 2500);

    private readonly List<IpcMessage> sent = [];
    private readonly List<string> notices = [];
    private readonly LiveController live;

    public LiveControllerTests()
    {
        live = new LiveController(sent.Add);
        live.Notice += notices.Add;
        live.OnConnected();
    }

    private GoLiveResult GoLive(bool consent = true, int? session = 7, string room = "room") =>
        live.RequestGoLive(consent, session, Url, Token, room, Video, null, audio: true);

    [Fact]
    public void Going_live_needs_consent_and_a_running_capture()
    {
        Assert.Equal(GoLiveResult.ConsentRequired, GoLive(consent: false));
        Assert.Equal(GoLiveResult.NotCapturing, GoLive(session: null));
        Assert.Empty(sent);
        Assert.False(live.IsLive);

        Assert.Equal(GoLiveResult.Sent, GoLive());
        var start = Assert.IsType<StartLive>(Assert.Single(sent));
        Assert.Equal(7, start.MediaSessionId);
        Assert.Equal(LiveState.Connecting, live.BroadcastState);
        Assert.Equal(GoLiveResult.AlreadyLive, GoLive());
    }

    [Fact]
    public void Live_capture_session_is_known_only_while_live()
    {
        Assert.Null(live.LiveMediaSession);
        GoLive(session: 9);
        Assert.Equal(9, live.LiveMediaSession);
        // The plugin ends the broadcast when the active capture is no longer this session.
        live.OnMediaEnded(9);
        Assert.Null(live.LiveMediaSession);
        Assert.IsType<StopLive>(sent[^1]);
        // A final "Off" from the companion after that is stale and changes nothing.
        Assert.True(live.Handle(new LiveStatus(((StartLive)sent[0]).LiveId, LiveState.Off, null, 0, 0, 0, 0)));
        Assert.Equal(LiveState.Off, live.BroadcastState);
    }

    [Fact]
    public void Companion_off_status_ends_watching()
    {
        Assert.Equal(WatchResult.Sent, live.RequestWatch(Url, Token, "room", 1f, false));
        var id = ((StartWatch)sent[^1]).WatchId;
        live.Handle(new WatchStatus(id, LiveState.Off, null, null, 0, false));
        Assert.False(live.IsWatching);
        Assert.Null(live.WatchSurface);
    }

    [Fact]
    public void Not_connected_and_bad_settings_are_refused()
    {
        var offline = new LiveController(sent.Add);
        Assert.Equal(GoLiveResult.NotConnected, offline.RequestGoLive(true, 1, Url, Token, "room", Video, null, true));
        Assert.Equal(GoLiveResult.InvalidSettings, GoLive(room: "bad/room"));
        Assert.Equal(GoLiveResult.InvalidSettings, live.RequestGoLive(true, 7, "http://x", Token, "room", Video, null, true));
        Assert.Equal(GoLiveResult.InvalidSettings, live.RequestGoLive(true, 7, Url, "not-a-token", "room", Video, null, true));
        Assert.Equal(GoLiveResult.InvalidSettings, live.RequestGoLive(true, 7, Url, Token, "room", Video with { BitrateKbps = 1 }, null, true));
        Assert.Empty(sent);
    }

    [Fact]
    public void Status_updates_apply_and_stale_ones_are_ignored()
    {
        GoLive();
        var id = ((StartLive)sent[0]).LiveId;
        live.Handle(new LiveStatus(id + 100, LiveState.Failed, "stale", 0, 0, 0, 0));
        Assert.True(live.IsLive);
        live.Handle(new LiveStatus(id, LiveState.Live, null, 3, 29.5, 1280, 720));
        Assert.Equal(LiveState.Live, live.BroadcastState);
        Assert.Equal(3, live.BroadcastStatus!.Viewers);
    }

    [Fact]
    public void Failure_from_the_companion_ends_the_broadcast_with_a_notice()
    {
        GoLive();
        var id = ((StartLive)sent[0]).LiveId;
        live.Handle(new LiveStatus(id, LiveState.Failed, "could not connect", 0, 0, 0, 0));
        Assert.False(live.IsLive);
        Assert.Contains("could not connect", Assert.Single(notices));
    }

    [Fact]
    public void Capture_ending_stops_the_broadcast()
    {
        GoLive();
        live.OnMediaEnded(mediaSessionId: 99); // a different capture: no effect
        Assert.True(live.IsLive);
        live.OnMediaEnded(mediaSessionId: 7);
        Assert.False(live.IsLive);
        Assert.IsType<StopLive>(sent[^1]);
        Assert.Single(notices);
    }

    [Fact]
    public void Disconnect_ends_both_sessions()
    {
        GoLive();
        live.RequestWatch(Url, Token, "room", 1f, false);
        live.OnDisconnected();
        Assert.False(live.IsLive);
        Assert.False(live.IsWatching);
        Assert.Equal(GoLiveResult.NotConnected, GoLive());
    }

    [Fact]
    public void Region_updates_only_when_live_and_changed()
    {
        live.UpdateRegion(new CaptureRegion(0, 0, 100, 100));
        Assert.Empty(sent);
        GoLive();
        live.UpdateRegion(null); // same as at start
        Assert.Single(sent);
        live.UpdateRegion(new CaptureRegion(0, 0, 100, 100));
        Assert.IsType<UpdateLive>(sent[^1]);
        live.UpdateRegion(new CaptureRegion(0, 0, 100, 100));
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public void Stop_live_sends_once()
    {
        GoLive();
        live.StopLive();
        live.StopLive();
        Assert.Single(sent.OfType<StopLive>());
        Assert.Empty(notices); // the user asked
    }

    [Fact]
    public void Frame_memory_is_requested_once_per_watch_and_only_while_watching()
    {
        Assert.False(live.RequestFrameMemory()); // not watching
        live.RequestWatch(Url, Token, "room", 1f, false);
        var id = ((StartWatch)sent[0]).WatchId;
        Assert.True(live.RequestFrameMemory());
        Assert.Equal(id, ((UseFrameMemory)sent[^1]).WatchId);
        Assert.False(live.RequestFrameMemory());
        Assert.Single(sent.OfType<UseFrameMemory>());

        live.StopWatch();
        live.RequestWatch(Url, Token, "room", 1f, false); // a new watch may ask again
        Assert.True(live.RequestFrameMemory());
        Assert.Equal(2, sent.OfType<UseFrameMemory>().Count());
    }

    [Fact]
    public void Watching_lifecycle_and_surfaces()
    {
        Assert.Equal(WatchResult.Sent, live.RequestWatch(Url, Token, "room", 1f, false));
        Assert.Equal(WatchResult.AlreadyWatching, live.RequestWatch(Url, Token, "room", 1f, false));
        var id = ((StartWatch)sent[0]).WatchId;

        live.Handle(new WatchSurface(id + 5, "CinemaCapture_AA", 1280, 720, 1)); // stale id
        Assert.Null(live.WatchSurface);
        live.Handle(new WatchSurface(id, "CinemaCapture_AA", 1280, 720, 2));
        live.Handle(new WatchSurface(id, "CinemaCapture_BB", 1280, 720, 1)); // older generation
        Assert.Equal("CinemaCapture_AA", live.WatchSurface!.SharedTextureName);

        live.SetWatchVolume(0.5f, false);
        Assert.IsType<SetWatchVolume>(sent[^1]);
        live.SetWatchVolume(float.NaN, false); // invalid: not sent
        Assert.IsType<SetWatchVolume>(sent[^1]);
        Assert.Equal(2, sent.Count);

        live.StopWatch();
        Assert.False(live.IsWatching);
        Assert.Null(live.WatchSurface);
        Assert.IsType<StopWatch>(sent[^1]);
    }

    [Fact]
    public void Non_live_messages_are_not_handled() => Assert.False(live.Handle(new ListSources()));
}

public class LiveIpcTests
{
    private static readonly string Token = DevToken.Mint("k", "s", "room", "me", "Me", true, true, DateTimeOffset.UtcNow);

    [Fact]
    public void Live_messages_round_trip()
    {
        IpcMessage[] messages =
        [
            new StartLive(1, 2, "wss://x.org", Token, new LiveVideoSettings(1280, 720, 30, 2500), new CaptureRegion(0, 0, 640, 360), true),
            new UpdateLive(1, null),
            new StopLive(1),
            new LiveStatus(1, LiveState.Live, null, 4, 30, 1280, 720),
            new LiveStatus(1, LiveState.Live, null, 4, 30, 1280, 720, "NVIDIA H.264 Encoder MFT (graphics card)"),
            new LiveStatus(1, LiveState.Live, null, 2, 30, 1280, 720, null, ["Alex", "Sam"]),
            new StartLive(1, 2, "wss://x.org", Token, new LiveVideoSettings(1280, 720, 30, 2500, HardwareEncoder: false), null, false),
            new StartWatch(3, "ws://127.0.0.1:7880", Token, 0.8f, false),
            new SetWatchVolume(3, 1.5f, true),
            new StopWatch(3),
            new WatchStatus(3, LiveState.Reconnecting, "network", "Alex", 29.9, true),
            new WatchSurface(3, "CinemaCapture_0011", 1280, 720, 1),
        ];
        foreach (var m in messages)
        {
            Assert.Null(IpcValidator.Validate(m));
            var json = JsonSerializer.Serialize(m);
            var back = JsonSerializer.Deserialize<IpcMessage>(json);
            Assert.Equal(m.GetType(), back!.GetType());
            Assert.Null(IpcValidator.Validate(back));
        }
    }

    [Fact]
    public void Viewer_names_are_validated()
    {
        LiveStatus With(IReadOnlyList<string> names) => new(1, LiveState.Live, null, names.Count, 30, 1280, 720, null, names);
        Assert.Null(IpcValidator.Validate(With([])));
        Assert.Equal("viewerNames", IpcValidator.Validate(With(["ok", ""])));
        Assert.Equal("viewerNames", IpcValidator.Validate(With(["bad\u0007name"])));
        Assert.Equal("viewerNames", IpcValidator.Validate(With([new string('a', LiveLimits.MaxNameLength + 1)])));
        Assert.Equal("viewerNames", IpcValidator.Validate(With(Enumerable.Repeat("x", LiveLimits.MaxListedViewers + 1).ToList())));
    }

    [Fact]
    public void Watchers_get_the_room_names_and_they_are_validated()
    {
        WatchStatus With(IReadOnlyList<string>? names) => new(1, LiveState.Live, null, "Host", 30, true, names);
        Assert.Null(IpcValidator.Validate(With(null)));
        Assert.Null(IpcValidator.Validate(With(["Robin", "Marin"])));
        Assert.Equal("viewerNames", IpcValidator.Validate(With(["bad\u0007name"])));
        Assert.Equal("viewerNames", IpcValidator.Validate(With(Enumerable.Repeat("x", LiveLimits.MaxListedViewers + 1).ToList())));
        var back = (WatchStatus)System.Text.Json.JsonSerializer.Deserialize<IpcMessage>(System.Text.Json.JsonSerializer.Serialize<IpcMessage>(With(["Robin", "Marin"])))!;
        Assert.Equal(["Robin", "Marin"], back.ViewerNames);
    }

    [Fact]
    public void Hostile_live_messages_are_rejected()
    {
        var video = new LiveVideoSettings(1280, 720, 30, 2500);
        Assert.NotNull(IpcValidator.Validate(new StartLive(0, 1, "wss://x.org", Token, video, null, true)));
        Assert.NotNull(IpcValidator.Validate(new StartLive(1, 1, "https://x.org", Token, video, null, true)));
        Assert.NotNull(IpcValidator.Validate(new StartLive(1, 1, "wss://x.org", "x", video, null, true)));
        Assert.NotNull(IpcValidator.Validate(new StartLive(1, 1, "wss://x.org", Token, video with { MaxWidth = 1 }, null, true)));
        Assert.NotNull(IpcValidator.Validate(new StartLive(1, 1, "wss://x.org", Token, video with { BitrateKbps = 999_999 }, null, true)));
        Assert.NotNull(IpcValidator.Validate(new StartLive(1, 1, "wss://x.org", Token, null!, null, true)));
        Assert.NotNull(IpcValidator.Validate(new UpdateLive(1, new CaptureRegion(-5, 0, 100, 100))));
        Assert.NotNull(IpcValidator.Validate(new LiveStatus(1, (LiveState)99, null, 0, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new LiveStatus(1, LiveState.Live, null, -1, 0, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new LiveStatus(1, LiveState.Live, null, 0, double.NaN, 0, 0)));
        Assert.NotNull(IpcValidator.Validate(new StartWatch(1, "wss://x.org", Token, float.PositiveInfinity, false)));
        Assert.NotNull(IpcValidator.Validate(new WatchSurface(1, "..\\evil", 1280, 720, 1)));
        Assert.NotNull(IpcValidator.Validate(new WatchSurface(1, "CinemaCapture_AA", 0, 720, 1)));
        Assert.NotNull(IpcValidator.Validate(new WatchStatus(1, LiveState.Live, null, new string('x', 500), 0, false)));
        Assert.NotNull(IpcValidator.Validate(new LiveStatus(1, LiveState.Live, null, 0, 0, 0, 0, new string('x', 100_000))));
    }

    [Fact]
    public void Hardware_encoder_is_on_unless_switched_off()
    {
        Assert.True(new LiveVideoSettings(1280, 720, 30, 2500).HardwareEncoder);
        // A message from a plugin built before the switch existed still asks for hardware.
        var old = JsonSerializer.Deserialize<LiveVideoSettings>("""{"MaxWidth":1280,"MaxHeight":720,"Fps":30,"BitrateKbps":2500}""");
        Assert.True(old!.HardwareEncoder);
        var off = JsonSerializer.Deserialize<LiveVideoSettings>(JsonSerializer.Serialize(new LiveVideoSettings(1280, 720, 30, 2500, false)));
        Assert.False(off!.HardwareEncoder);
    }
}

public class H264Tests
{
    private static readonly byte[] Sps = [0, 0, 0, 1, 0x67, 0x42, 0xC0, 0x1F];
    private static readonly byte[] Pps = [0, 0, 0, 1, 0x68, 0xCE, 0x3C, 0x80];
    private static readonly byte[] Idr = [0, 0, 0, 1, 0x65, 0x88, 0x84, 0x00];
    private static readonly byte[] Delta = [0, 0, 1, 0x41, 0x9A, 0x00, 0x10];

    [Fact]
    public void Finds_nal_types_after_both_start_code_lengths()
    {
        var types = H264.NalTypes([.. Sps, .. Pps, .. Idr]);
        Assert.True(H264.Has(types, H264.NalSps));
        Assert.True(H264.Has(types, H264.NalPps));
        Assert.True(H264.Has(types, H264.NalIdr));
        var delta = H264.NalTypes(Delta);
        Assert.True(H264.Has(delta, 1));
        Assert.False(H264.Has(delta, H264.NalIdr));
        Assert.Equal(0u, H264.NalTypes([]));
        Assert.Equal(0u, H264.NalTypes([0, 0, 1])); // start code without a header byte
    }

    [Fact]
    public void Parameter_sets_are_prepended_only_to_idr_frames_without_them()
    {
        byte[] header = [.. Sps, .. Pps];
        Assert.Equal([.. header, .. Idr], H264.WithParameterSets(Idr, header));

        byte[] complete = [.. Sps, .. Pps, .. Idr];
        Assert.Same(complete, H264.WithParameterSets(complete, header));
        Assert.Same(Delta, H264.WithParameterSets(Delta, header));
        Assert.Same(Idr, H264.WithParameterSets(Idr, []));
        Assert.Same(Idr, H264.WithParameterSets(Idr, Sps));               // no PPS: leave it alone
        Assert.Same(Idr, H264.WithParameterSets(Idr, [0x01, 0x42, 0xC0])); // avcC, not Annex B
    }
}

public class LiveFailureHintTests
{
    private const string Refused = "Could not connect: Failed to connect: engine: signal failure: client error: 401 Unauthorized - invalid API key";

    [Fact]
    public void RefusedKeysPointBroadcastersToTheServerSetting()
    {
        var text = LiveText.Explain(Refused, watching: false);
        Assert.StartsWith(Refused, text);
        Assert.Contains("address, key and secret belong together", text);
        Assert.DoesNotContain("Use this PC's", text); // A178: most players don't have that button
    }

    [Fact]
    public void RefusedPassTellsViewersToAskForANewInvite()
    {
        Assert.Contains("ask for a new one", LiveText.Explain(Refused, watching: true));
    }

    [Theory]
    [InlineData("Could not connect: connection refused")]
    [InlineData("The broadcaster left.")]
    public void OtherFailuresAreLeftAlone(string detail)
    {
        Assert.Equal(detail, LiveText.Explain(detail, watching: false));
        Assert.Equal(detail, LiveText.Explain(detail, watching: true));
    }
}

public class LipSyncTests
{
    [Fact]
    public void Meter_uses_the_change_between_reads_not_the_average()
    {
        var m = new JitterDelayMeter();
        Assert.Equal(500, m.Update(5.0, 10)!.Value, 3);        // first read: average so far
        Assert.Equal(100, m.Update(5.0 + 1.0, 20)!.Value, 3);  // 10 more emitted, 1.0 s more delay → 100 ms each
    }

    [Fact]
    public void Meter_starts_over_when_the_totals_restart()
    {
        var m = new JitterDelayMeter();
        m.Update(5.0, 10);
        Assert.Equal(200, m.Update(0.4, 2)!.Value, 3);
    }

    [Fact]
    public void Meter_keeps_the_last_value_when_nothing_new_arrived()
    {
        var m = new JitterDelayMeter();
        m.Update(1.0, 10);
        m.Update(2.0, 20);
        Assert.Equal(100, m.Update(2.0, 20)!.Value, 3);
        Assert.Null(new JitterDelayMeter().Update(0, 0));
    }

    [Fact]
    public void Hold_moves_halfway_to_the_difference_each_update()
    {
        var s = new LipSync();
        Assert.Equal(100, s.Update(300, 100), 3);
        Assert.Equal(150, s.Update(300, 100), 3);
        for (var i = 0; i < 20; i++) s.Update(300, 100);
        Assert.Equal(200, s.HoldMs, 3);
    }

    [Fact]
    public void Hold_is_zero_when_sound_is_not_behind_and_capped_when_far_behind()
    {
        var s = new LipSync();
        for (var i = 0; i < 20; i++) s.Update(100, 150);
        Assert.Equal(0, s.HoldMs);
        for (var i = 0; i < 30; i++) s.Update(5000, 100);
        Assert.Equal(LipSync.MaxHoldMs, s.HoldMs, 3);
    }

    [Fact]
    public void Small_differences_are_ignored_and_bad_input_changes_nothing()
    {
        var s = new LipSync();
        for (var i = 0; i < 20; i++) s.Update(110, 100);
        Assert.Equal(0, s.HoldMs);
        s.Update(300, 100);
        var before = s.HoldMs;
        s.Update(double.NaN, 100);
        Assert.Equal(before, s.HoldMs);
    }
}
