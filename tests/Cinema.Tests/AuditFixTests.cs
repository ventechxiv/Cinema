using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;

namespace Cinema.Tests;

/// <summary>A136, A138 to A140: the serious findings of the 2026-12-31 audit.</summary>
public class AuditFixTests
{
    private static readonly CaptureSourceInfo Player = new("window:1", CaptureSourceKind.Window, "Player", "player", 1280, 720, false, false);
    private static readonly CaptureSourceInfo Other = new("window:2", CaptureSourceKind.Window, "Other", "other", 800, 600, false, false);

    private static (CaptureController Screen, List<IpcMessage> Sent) Capturing()
    {
        var sent = new List<IpcMessage>();
        var screen = new CaptureController(sent.Add);
        screen.OnConnected();
        screen.Handle(new SourceList([Player, Other]));
        screen.Select(Player.Id);
        Assert.Equal(StartResult.Sent, screen.RequestStart(true));
        return (screen, sent);
    }

    [Fact]
    public void The_captured_source_stays_known_when_a_refresh_no_longer_lists_it()
    {
        var (screen, _) = Capturing();
        screen.Handle(new SourceList([Other])); // minimised windows are not listed
        Assert.Equal(Player, screen.ActiveSource);
        screen.Handle(new SourceList([]));
        Assert.Equal(Player, screen.ActiveSource);
        screen.Handle(new SourceList([Player with { Name = "Player 2" }]));
        Assert.Equal("Player 2", screen.ActiveSource?.Name);
        screen.RequestStop();
        Assert.Null(screen.ActiveSource);
    }

    [Fact]
    public void An_emergency_stop_that_found_nothing_also_stops_a_start_still_on_its_way()
    {
        var (screen, sent) = Capturing();
        var id = screen.ActiveSessionId;
        screen.Handle(new CaptureStopped(null, StopReason.EmergencyStop, null));
        Assert.False(screen.IsActive);
        Assert.IsType<StopCapture>(sent[^1]);
        Assert.True(sent.FindIndex(m => m is StartCapture) < sent.Count - 1);
        Assert.True(screen.IsStopping); // honest until the companion answers
        screen.Handle(new CaptureStopped(id, StopReason.UserRequested, null));
        Assert.False(screen.IsStopping);
    }

    [Fact]
    public void An_emergency_stop_that_ended_our_capture_sends_nothing_more()
    {
        var (screen, sent) = Capturing();
        screen.Handle(new CaptureStopped(screen.ActiveSessionId, StopReason.EmergencyStop, null));
        screen.Handle(new CaptureStopped(null, StopReason.EmergencyStop, null)); // idle now
        Assert.DoesNotContain(sent, m => m is StopCapture);
        Assert.False(screen.IsStopping);
    }

    [Fact]
    public void The_same_for_sound_only()
    {
        var sent = new List<IpcMessage>();
        var audio = new AudioOnlyController(sent.Add, new MediaSessionIds());
        audio.OnConnected();
        audio.SetOptions(new AudioOptions(AudioCaptureMode.Desktop, 0, 1f, false, false, null, 1f, false));
        Assert.Equal(StartResult.Sent, audio.RequestStart(true, false, "Desktop"));
        var id = audio.ActiveSessionId!.Value;
        audio.Handle(new AudioOnlyStopped(null, StopReason.EmergencyStop, null));
        Assert.False(audio.IsActive);
        Assert.Equal(id, Assert.IsType<StopAudioOnly>(sent[^1]).SessionId);
        Assert.True(audio.IsStopping);
        audio.Handle(new AudioOnlyStopped(id, StopReason.UserRequested, null));
        Assert.False(audio.IsStopping);
    }

    [Fact]
    public void A_still_source_is_sent_again_for_a_new_crop_and_twice_a_second()
    {
        var still = new StillPicture(1000);
        var crop = new CaptureRegion(10, 10, 100, 100);
        Assert.True(still.Needed(null, 0)); // nothing sent yet
        still.Sent(null, 0);
        Assert.False(still.Needed(null, 20));
        Assert.True(still.Needed(crop, 100)); // viewers still see what was cropped out
        still.Sent(crop, 100);
        Assert.False(still.Needed(new CaptureRegion(10, 10, 100, 100), 120));
        Assert.True(still.Needed(null, 120)); // the crop was removed
        Assert.True(still.Needed(crop, 200)); // faster just after a change
        still.Sent(crop, 6000);
        Assert.False(still.Needed(crop, 6400));
        Assert.True(still.Needed(crop, 6500));
    }

    [Theory]
    [InlineData("wss://203.0.113.7", "their own PC")]
    [InlineData("wss://203.0.113.7:8443/x", "their own PC")]
    [InlineData("wss://[2001:db8::1]", "their own PC")]
    [InlineData("wss://watch.example.org", "watch.example.org")]
    [InlineData("ws://127.0.0.1:7880", "this PC")]
    [InlineData("nonsense", "?")]
    [InlineData(null, "?")]
    public void A_home_address_is_never_the_name_of_a_server(string? url, string shown) =>
        Assert.Equal(shown, LiveText.ServerLabel(url, "their own PC"));

    [Theory]
    [InlineData("No connection could be made. (203.0.113.7:443)", "No connection could be made. ((address hidden):443)")]
    [InlineData("wss://203.0.113.7/rtc failed.", "wss://(address hidden)/rtc failed.")]
    [InlineData("host 203.0.113.7.", "host (address hidden).")]
    [InlineData("[2001:db8::1]:443 refused", "(address hidden):443 refused")]
    [InlineData("to 2001:db8::1 refused", "to (address hidden) refused")]
    [InlineData("ws://127.0.0.1:7880 refused", "ws://127.0.0.1:7880 refused")]
    [InlineData("at 12:34:56, code 0x80070005: failed", "at 12:34:56, code 0x80070005: failed")]
    public void Addresses_are_taken_out_of_messages(string text, string shown)
    {
        Assert.Equal(shown, LiveText.HideAddresses(text));
        Assert.Equal(shown, LiveText.ShortDetail(text));
        Assert.EndsWith(shown, IpCertificate.Describe(new InvalidOperationException(text)));
    }
}
