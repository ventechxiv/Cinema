using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;

namespace Cinema.Tests;

/// <summary>A134: "stopped" is only said once the companion confirms it.</summary>
public class PendingStopTests
{
    private static readonly CaptureSourceInfo Notepad = new("window:AB", CaptureSourceKind.Window, "Notepad", "notepad", 800, 600, false, false);
    private readonly Clock clock = new();
    private readonly CaptureController screen;
    private readonly AudioOnlyController audio;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public PendingStopTests()
    {
        var ids = new MediaSessionIds();
        screen = new CaptureController(_ => { }, clock, ids);
        audio = new AudioOnlyController(_ => { }, ids, null, clock);
        screen.OnConnected();
        audio.OnConnected();
        screen.Handle(new SourceList([Notepad]));
        screen.Select(Notepad.Id);
        audio.SetOptions(new AudioOptions(AudioCaptureMode.Desktop, 0, 1f, false, false, null, 1f, false));
    }

    private int StartAndStopScreen()
    {
        screen.RequestStart(true);
        var id = screen.ActiveSessionId!.Value;
        screen.RequestStop();
        return id;
    }

    [Fact]
    public void Screen_stop_waits_for_its_own_confirmation()
    {
        var id = StartAndStopScreen();
        Assert.False(screen.IsActive);
        Assert.True(screen.IsStopping);
        Assert.Equal("Stopping…", screen.LastStopMessage);
        screen.Handle(new CaptureStopped(id + 50, StopReason.UserRequested, null));
        Assert.True(screen.IsStopping);
        screen.Handle(new CaptureStopped(id, StopReason.UserRequested, null));
        Assert.False(screen.IsStopping);
        Assert.Equal("Stopped.", screen.LastStopMessage);
    }

    [Fact]
    public void Nothing_running_confirms_a_stop_but_never_ends_a_newer_capture()
    {
        StartAndStopScreen();
        screen.RequestStart(true);
        screen.Handle(new CaptureStopped(null, StopReason.UserRequested, null));
        Assert.False(screen.IsStopping);
        Assert.True(screen.IsActive);
    }

    [Fact]
    public void The_emergency_hotkey_with_nothing_found_does_not_confirm_a_stuck_stop()
    {
        StartAndStopScreen();
        screen.Handle(new CaptureStopped(null, StopReason.EmergencyStop, null));
        Assert.True(screen.IsStopping);
    }

    [Fact]
    public void A_stuck_stop_reaches_the_limit_and_ends_with_the_companion()
    {
        StartAndStopScreen();
        clock.Now += StopLimits.GiveUp;
        Assert.True(screen.StoppingFor >= StopLimits.GiveUp);
        screen.OnDisconnected(null);
        Assert.False(screen.IsStopping);
        Assert.Equal(TimeSpan.Zero, screen.StoppingFor);
    }

    [Fact]
    public void Audio_only_stop_waits_for_its_own_confirmation()
    {
        Assert.Equal(StartResult.Sent, audio.RequestStart(true, false, "Desktop"));
        var id = audio.ActiveSessionId!.Value;
        audio.RequestStop();
        Assert.True(audio.IsStopping);
        audio.Handle(new AudioOnlyStopped(id, StopReason.UserRequested, null));
        Assert.False(audio.IsStopping);
        Assert.Equal("Stopped.", audio.LastStopMessage);
    }

    [Fact]
    public void Stopping_without_a_capture_waits_for_nothing()
    {
        screen.RequestStop();
        audio.RequestStop();
        Assert.False(screen.IsStopping);
        Assert.False(audio.IsStopping);
    }
}
