using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using Xunit;

namespace Cinema.Tests;

/// <summary>The smaller findings of the 2026-12-31 audit (A141–A156).</summary>
public class SmallAuditFixTests
{
    [Fact]
    public void Watched_sound_follows_the_output_device()
    {
        var f = new OutputFollower();
        Assert.True(f.ShouldOpen(playing: false, "speakers", 0));
        f.Opened("speakers");
        Assert.False(f.ShouldOpen(true, "speakers", 1000));
        Assert.True(f.ShouldOpen(true, "headset", 2000)); // another default chosen
        f.Opened("headset");
        Assert.False(f.ShouldOpen(false, null, 3000));    // unplugged and nothing else there
        Assert.True(f.ShouldOpen(false, "speakers", 4000));
        f.Opened("speakers");
        Assert.True(f.ShouldOpen(false, "headset", 5000));
    }

    [Fact]
    public void An_output_that_refuses_is_tried_again_but_not_all_the_time()
    {
        var f = new OutputFollower();
        Assert.True(f.ShouldOpen(false, "speakers", 0));
        Assert.False(f.ShouldOpen(false, "speakers", 1000));
        Assert.True(f.ShouldOpen(false, "speakers", OutputFollower.RetryMs));
        Assert.True(f.ShouldOpen(false, "headset", OutputFollower.RetryMs + 1)); // a different one at once
    }

    private static HostStatus Status(HostState s, string? detail = null) =>
        new(s, detail, s == HostState.Running ? "wss://203.0.113.7" : null, -1, true, true);

    [Fact]
    public void Going_live_right_after_stopping_waits_for_the_new_start()
    {
        var sent = new List<IpcMessage>();
        var host = new HostController(sent.Add);
        var auto = new HostAutoRun(host);
        host.Handle(Status(HostState.Running));

        host.Stop();
        Assert.False(host.IsRunning); // the server is about to end: nothing may go live on it
        Assert.Null(host.PublicUrl);
        host.Handle(Status(HostState.Running)); // was still under way
        Assert.False(host.IsRunning);

        Assert.False(auto.Begin(LiveMode.Video, 1));
        host.Handle(Status(HostState.Stopping));
        host.Handle(Status(HostState.Ready, "Not hosting."));
        Assert.Equal(HostAutoRun.Step.None, auto.Update(false, 1, null, out _)); // used to fail with "Not hosting."
        host.Handle(Status(HostState.Starting));
        host.Handle(Status(HostState.Running));
        Assert.Equal(HostAutoRun.Step.GoLiveNow, auto.Update(false, 1, null, out _));
        Assert.Equal(new[] { typeof(HostStop), typeof(HostStart) }, sent.Select(m => m.GetType()));
    }

    [Fact]
    public void Stopping_and_failing_still_show()
    {
        var host = new HostController(_ => { });
        host.Start();
        host.Handle(Status(HostState.Failed, "The router did not answer."));
        Assert.Equal(HostState.Failed, host.State);
        host.Stop();
        Assert.Equal(HostState.Failed, host.State); // the reason stays until the companion answers
        host.Handle(Status(HostState.Ready));
        Assert.Equal(HostState.Ready, host.State);
        host.Start();
        host.Stop();
        host.Handle(Status(HostState.Ready));
        Assert.Equal(HostState.Ready, host.State);
        host.OnDisconnected();
        host.Handle(Status(HostState.Ready)); // a new companion
        Assert.Equal(HostState.Ready, host.State);
    }

    [Theory]
    [InlineData(1, "NordLynx Tunnel", "Intel(R) Ethernet Controller Ethernet")]
    [InlineData(0, "Hyper-V Virtual Ethernet Adapter vEthernet (External)")]
    [InlineData(1, "Hyper-V Virtual Ethernet Adapter vEthernet (External)", "Realtek PCIe GbE Ethernet")]
    [InlineData(-1, "NordLynx Tunnel", "VMware Virtual Ethernet Adapter VMnet8")]
    [InlineData(-1)]
    public void The_adapter_of_the_home_network_is_found(int expected, params string[] names)
    {
        Assert.Equal(expected, HostPlan.PickAdapter(names));
    }

    [Fact]
    public void A_missing_network_is_not_blamed_on_the_router()
    {
        Assert.DoesNotContain("UPnP", HostPlan.NoNetworkProblem);
        Assert.Null(IpcValidator.Validate(new HostStatus(HostState.Failed, HostPlan.NoNetworkProblem, null, -1, true)));
    }

    [Fact]
    public void A_short_server_secret_is_allowed_for_room_codes()
    {
        var password = RoomCode.NewPassword();
        Assert.Null(IpcValidator.Validate(new RoomCodeOpen("movies", password, "devkey", "secret")));
        Assert.Equal("apiSecret", IpcValidator.Validate(new RoomCodeOpen("movies", password, "devkey", "")));
        var reply = RoomCode.Answer(new RoomJoinRequest("movies", password, "Guest"), "movies", password, "devkey", "secret", DateTimeOffset.UtcNow);
        Assert.NotNull(reply.Token);
    }

    [Fact]
    public void The_indicator_names_the_sound_captured_now()
    {
        var audio = new AudioOnlyController(_ => { }, new MediaSessionIds());
        audio.OnConnected();
        var desktop = AudioOptions.Off with { Mode = AudioCaptureMode.Desktop };
        Assert.True(audio.SetOptions(desktop));
        Assert.Equal(StartResult.Sent, audio.RequestStart(true, false, "desktop audio"));
        Assert.True(audio.SetOptions(desktop with { Mode = AudioCaptureMode.Application, ProcessId = 42 }, label: "Spotify"));
        Assert.Equal("Spotify", audio.SourceLabel);
        // refused: what is captured did not change, so neither does the label
        Assert.False(audio.SetOptions(desktop with { MicEnabled = true }, label: "desktop audio + microphone"));
        Assert.Equal("Spotify", audio.SourceLabel);
    }

    [Fact]
    public void The_no_answer_message_fits_in_a_status()
    {
        const string text = "Could not connect: No answer within 15 seconds. The host's server is off, or their router or firewall blocks TCP 7881 and UDP 7882.";
        Assert.Equal(text, LiveText.ShortDetail(text));
    }
}
