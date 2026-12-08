using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;

namespace Cinema.Tests;

public class CaptureControllerTests
{
    private readonly List<IpcMessage> sent = [];
    private readonly CaptureController c;
    private static readonly CaptureSourceInfo Monitor = new("monitor:DISPLAY1", CaptureSourceKind.Monitor, "Monitor 1", null, 1920, 1080, true, false);
    private static readonly CaptureSourceInfo Notepad = new("window:AB", CaptureSourceKind.Window, "Notepad", "notepad", 800, 600, false, false);

    public CaptureControllerTests()
    {
        c = new CaptureController(sent.Add);
    }

    private void Connect()
    {
        c.OnConnecting();
        c.OnConnected();
        c.Handle(new SourceList([Monitor, Notepad]));
    }

    [Fact]
    public void Connecting_requests_sources()
    {
        Connect();
        Assert.Collection(sent, m => Assert.IsType<ListSources>(m), m => Assert.IsType<ListAudioSources>(m));
        Assert.Equal(CaptureState.Idle, c.State);
        Assert.Equal(2, c.Sources.Count);
    }

    [Fact]
    public void Cannot_start_while_offline()
    {
        Assert.Equal(StartResult.NotConnected, c.RequestStart(true));
        Assert.Empty(sent);
    }

    [Fact]
    public void Cannot_start_without_explicit_source()
    {
        Connect();
        Assert.Equal(StartResult.NoSourceSelected, c.RequestStart(true));
        Assert.DoesNotContain(sent, m => m is StartCapture);
    }

    [Fact]
    public void Cannot_start_without_consent()
    {
        Connect();
        c.Select(Notepad.Id);
        Assert.Equal(StartResult.ConsentRequired, c.RequestStart(false));
        Assert.DoesNotContain(sent, m => m is StartCapture);
        Assert.Equal(CaptureState.Idle, c.State);
    }

    [Fact]
    public void Cannot_start_a_source_that_vanished()
    {
        Connect();
        c.Select("window:DEAD");
        Assert.Equal(StartResult.SourceUnavailable, c.RequestStart(true));
    }

    [Fact]
    public void Active_session_id_tracks_the_running_capture()
    {
        Connect();
        Assert.Null(c.ActiveSessionId);
        c.Select(Notepad.Id);
        c.RequestStart(true);
        var first = Assert.IsType<StartCapture>(sent.Last()).SessionId;
        Assert.Equal(first, c.ActiveSessionId);
        c.RequestStop();
        Assert.Null(c.ActiveSessionId);
        c.RequestStart(true);
        Assert.NotEqual(first, c.ActiveSessionId); // a broadcast of the old session can't carry over
    }

    [Fact]
    public void Full_lifecycle()
    {
        Connect();
        c.Select(Notepad.Id);
        Assert.Equal(StartResult.Sent, c.RequestStart(true));
        var start = Assert.IsType<StartCapture>(sent.Last());
        Assert.Equal(Notepad.Id, start.SourceId);
        Assert.Equal(CaptureState.Starting, c.State);
        Assert.Equal(StartResult.AlreadyCapturing, c.RequestStart(true));

        c.Handle(new CaptureSurface(1, Notepad.Id, "CinemaCapture_AABB", 800, 600, 1));
        Assert.Equal(CaptureState.Capturing, c.State);
        Assert.Equal(1, c.Surface!.Generation);

        // Older generations never replace newer ones.
        c.Handle(new CaptureSurface(1, Notepad.Id, "CinemaCapture_CCDD", 640, 480, 2));
        c.Handle(new CaptureSurface(1, Notepad.Id, "CinemaCapture_EEFF", 320, 240, 1));
        Assert.Equal("CinemaCapture_CCDD", c.Surface!.SharedTextureName);

        c.RequestStop();
        Assert.IsType<StopCapture>(sent.Last());
        Assert.Equal(CaptureState.Idle, c.State);
        Assert.Null(c.Surface);
    }

    [Fact]
    public void Surface_for_another_source_is_ignored()
    {
        Connect();
        c.Select(Notepad.Id);
        c.RequestStart(true);
        c.Handle(new CaptureSurface(1, Monitor.Id, "CinemaCapture_AABB", 800, 600, 1));
        Assert.Null(c.Surface);
        Assert.Equal(CaptureState.Starting, c.State);
    }

    [Fact]
    public void Surface_while_idle_is_ignored()
    {
        Connect();
        c.Handle(new CaptureSurface(1, Notepad.Id, "CinemaCapture_AABB", 800, 600, 1));
        Assert.Null(c.Surface);
        Assert.Equal(CaptureState.Idle, c.State);
    }

    [Theory]
    [InlineData(StopReason.SourceClosed)]
    [InlineData(StopReason.EmergencyStop)]
    [InlineData(StopReason.DeviceLost)]
    public void Companion_stop_resets_and_notifies(StopReason reason)
    {
        Connect();
        c.Select(Notepad.Id);
        c.RequestStart(true);
        c.Handle(new CaptureSurface(1, Notepad.Id, "CinemaCapture_AABB", 800, 600, 1));
        StopReason? notified = null;
        c.Stopped += (r, _) => notified = r;
        c.Handle(new CaptureStopped(1, reason, null));
        Assert.Equal(reason, notified);
        Assert.Equal(CaptureState.Idle, c.State);
        Assert.False(c.IsActive);
        Assert.NotNull(c.LastStopMessage);
    }

    [Fact]
    public void Disconnect_while_capturing_ends_capture()
    {
        Connect();
        c.Select(Notepad.Id);
        c.RequestStart(true);
        var notified = false;
        c.Stopped += (_, _) => notified = true;
        c.OnDisconnected("crashed");
        Assert.True(notified);
        Assert.Equal(CaptureState.Offline, c.State);
        Assert.False(c.IsActive);
    }

    [Fact]
    public void Options_apply_live_only_while_capturing()
    {
        Connect();
        var opts = new CaptureOptions(true, null, 60);
        Assert.True(c.SetOptions(opts));
        Assert.DoesNotContain(sent, m => m is UpdateCaptureOptions);

        c.Select(Notepad.Id);
        c.RequestStart(true);
        Assert.Equal(60, Assert.IsType<StartCapture>(sent.Last()).Options.MaxFps);
        Assert.True(c.SetOptions(opts with { ShowCursor = false }));
        Assert.IsType<UpdateCaptureOptions>(sent.Last());
    }

    [Fact]
    public void Invalid_options_are_refused()
    {
        Assert.False(c.SetOptions(new CaptureOptions(false, null, 0)));
        Assert.False(c.SetOptions(new CaptureOptions(false, new CaptureRegion(-1, 0, 100, 100), 30)));
        Assert.Equal(CaptureOptions.Default, c.Options);
    }

    [Fact]
    public void Selection_cleared_when_source_disappears()
    {
        Connect();
        c.Select(Notepad.Id);
        c.Handle(new SourceList([Monitor]));
        Assert.Null(c.SelectedSourceId);
    }

    [Fact]
    public void Duration_uses_time_provider()
    {
        var clock = new FakeClock();
        var controller = new CaptureController(_ => { }, clock);
        controller.OnConnected();
        controller.Handle(new SourceList([Notepad]));
        controller.Select(Notepad.Id);
        controller.RequestStart(true);
        clock.Advance(TimeSpan.FromSeconds(90));
        Assert.Equal(TimeSpan.FromSeconds(90), controller.Duration);
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan t) => now += t;
        public override DateTimeOffset GetUtcNow() => now;
    }
}

public class CaptureControllerSessionTests
{
    private static readonly CaptureSourceInfo Notepad = new("window:AB", CaptureSourceKind.Window, "Notepad", "notepad", 800, 600, false, false);

    private static (CaptureController C, List<IpcMessage> Sent) Connected()
    {
        var sent = new List<IpcMessage>();
        var c = new CaptureController(sent.Add);
        c.OnConnected();
        c.Handle(new SourceList([Notepad]));
        c.Select(Notepad.Id);
        return (c, sent);
    }

    [Fact]
    public void Each_start_gets_a_new_session_id()
    {
        var (c, sent) = Connected();
        c.RequestStart(true);
        c.RequestStop();
        c.RequestStart(true);
        var ids = sent.OfType<StartCapture>().Select(s => s.SessionId).ToList();
        Assert.Equal([1, 2], ids);
    }

    [Fact]
    public void Late_messages_from_an_old_session_are_ignored()
    {
        var (c, _) = Connected();
        c.RequestStart(true);   // session 1
        c.RequestStop();
        c.RequestStart(true);   // session 2
        c.Handle(new CaptureSurface(2, Notepad.Id, "CinemaCapture_NEW1", 800, 600, 1));

        // Delayed traffic from session 1 must neither replace the surface nor stop session 2.
        c.Handle(new CaptureSurface(1, Notepad.Id, "CinemaCapture_OLD9", 800, 600, 9));
        c.Handle(new CaptureStats(1, 1, 1, 0, 0, 0));
        c.Handle(new CaptureStopped(1, StopReason.SourceClosed, null));

        Assert.Equal("CinemaCapture_NEW1", c.Surface!.SharedTextureName);
        Assert.Null(c.Stats);
        Assert.Equal(CaptureState.Capturing, c.State);
    }

    [Fact]
    public void Emergency_stop_without_session_stops_any_capture()
    {
        var (c, _) = Connected();
        c.RequestStart(true);
        c.Handle(new CaptureStopped(null, StopReason.EmergencyStop, null));
        Assert.False(c.IsActive);
    }

    [Fact]
    public void Companion_warning_is_kept_until_options_change_or_restart()
    {
        var (c, _) = Connected();
        c.RequestStart(true);
        c.Handle(new IpcError("regionOutsideSource", "outside"));
        Assert.Equal("outside", c.Warning);
        c.SetOptions(new CaptureOptions(false, new CaptureRegion(0, 0, 100, 100), 30));
        Assert.Null(c.Warning);
    }
}
