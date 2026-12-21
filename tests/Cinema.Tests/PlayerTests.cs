using System.Numerics;
using Cinema.Shared.Audio;
using Cinema.Shared.Ipc;
using Cinema.Shared.Player;

namespace Cinema.Tests;

/// <summary>A129: the media player.</summary>
public class PlayerTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly PlayerStatus Spotify = new(true, "Spotify.exe", "Spotify", true, PlayerPlayState.Playing, true, true, true, true, "Song", "Artist", [new("Spotify.exe", "Spotify")]);

    [Theory]
    [InlineData("Spotify.exe", "Spotify", null, true)]
    [InlineData(@"C:\Apps\foobar2000.exe", "foobar2000", null, true)]
    [InlineData("MSEdge", "msedge", null, true)]
    [InlineData("MSEdge.UserData.Profile1", "msedge", null, true)]
    [InlineData("Chrome", "chrome", null, true)]
    [InlineData("Chromium", "chrome", null, false)]
    [InlineData("308046B0AF4A39CB", "firefox", null, true)]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", true)]
    [InlineData("Spotify.exe", "Spotify", "Other_1!App", false)]
    [InlineData("MSEdge", "Discord", null, false)]
    [InlineData("MSEdge", null, null, false)]
    public void Sessions_are_matched_to_programs(string id, string? process, string? packaged, bool expected) =>
        Assert.Equal(expected, PlayerApps.BelongsTo(id, process, packaged));

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("MSEdge", "Microsoft Edge")]
    [InlineData("308046B0AF4A39CB", "Firefox")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!App", "ZuneMusic")]
    [InlineData(@"C:\x\", "Unknown app")]
    public void Apps_get_readable_names(string id, string expected) => Assert.Equal(expected, PlayerApps.Label(id));

    [Fact]
    public void The_captured_app_is_controlled_unless_another_was_chosen()
    {
        PlayerApps.Candidate edge = new("MSEdge", false, true, true), spotify = new("Spotify.exe", true, false, false), other = new("vlc.exe", false, false, false);
        Assert.Equal(1, PlayerApps.Pick([edge, spotify, other], null));
        Assert.Equal(2, PlayerApps.Pick([edge, spotify, other], "vlc.exe"));
        Assert.Equal(1, PlayerApps.Pick([edge, spotify, other], "gone.exe")); // the choice went away
        Assert.Equal(1, PlayerApps.Pick([other, edge], null));                // else Windows' current one
        Assert.Equal(1, PlayerApps.Pick([spotify with { Current = true }, spotify with { Playing = true }], null));
        Assert.Equal(0, PlayerApps.Pick([other], null));
        Assert.Equal(-1, PlayerApps.Pick([], null));
    }

    [Fact]
    public void Titles_are_cleaned()
    {
        Assert.Equal("a b", PlayerText.Clean(" a\r\n\tb\u202e ", 100));
        Assert.Equal(100, PlayerText.Clean(new string('x', 500), 100)!.Length);
        Assert.Equal("ab", PlayerText.Clean("ab\U0001F600", 3)); // never half a character
        Assert.Null(PlayerText.Clean("\u200b \n", 100));
        foreach (var t in new[] { "x  y", "a\ud800b", "日本 語", new string('a', 99) + " bc" })
            Assert.True(PlayerText.IsClean(PlayerText.Clean(t, 100), 100));
    }

    [Fact]
    public void At_most_five_presses_a_second()
    {
        var (sent, clock) = (new List<IpcMessage>(), new Clock());
        var c = new PlayerController(sent.Add, clock);
        c.OnConnected();
        for (var i = 0; i < 20; i++) c.Press(PlayerButton.Next, i % 2 == 0);
        Assert.Equal(5, sent.Count);
        clock.Now += TimeSpan.FromSeconds(1);
        c.Press(PlayerButton.Next, false);
        Assert.Equal(6, sent.Count);
    }

    [Fact]
    public void Only_presses_send_commands()
    {
        // Whatever comes in, only Press makes a command.
        var sent = new List<IpcMessage>();
        var c = new PlayerController(sent.Add);
        c.OnConnected();
        c.SetWatching(true);
        c.Handle(Spotify);
        c.Handle(new PlayerCommandResult(1, false, null));
        Assert.False(c.Handle(new PlayerCommand(1, PlayerButton.Next, null)));
        c.Choose("Spotify.exe");
        c.OnDisconnected();
        c.OnConnected();
        c.Tick();
        Assert.DoesNotContain(sent, m => m is PlayerCommand);
        c.Press(PlayerButton.Pause, false);
        Assert.Equal(new PlayerCommand(1, PlayerButton.Pause, "Spotify.exe"), sent[^1]);
    }

    [Fact]
    public void Only_failed_commands_are_said_in_chat()
    {
        var (sent, said) = (new List<IpcMessage>(), new List<string>());
        var c = new PlayerController(sent.Add);
        c.CommandFailed += said.Add;
        c.OnConnected();
        c.Press(PlayerButton.Next, true);  // 1
        c.Press(PlayerButton.Next, true);  // 2
        c.Press(PlayerButton.Next, false); // 3: a click
        c.Handle(new PlayerCommandResult(1, true, null));
        c.Handle(new PlayerCommandResult(3, false, null));
        Assert.Empty(said);
        c.Handle(new PlayerCommandResult(2, false, null));
        c.Handle(new PlayerCommandResult(2, false, null)); // once
        Assert.Equal([PlayerController.NoControls], said);
    }

    [Fact]
    public void A_command_waits_for_the_companion_but_not_forever()
    {
        var (sent, said, clock) = (new List<IpcMessage>(), new List<string>(), new Clock());
        var c = new PlayerController(sent.Add, clock);
        c.CommandFailed += said.Add;
        c.Press(PlayerButton.Play, true);
        c.Press(PlayerButton.Next, false); // a click before it is ready is dropped
        Assert.Empty(sent);
        c.OnConnected();
        Assert.Equal([new PlayerCommand(1, PlayerButton.Play, null)], sent);
        c.OnDisconnected();
        clock.Now += TimeSpan.FromSeconds(5);
        c.Press(PlayerButton.Pause, true);
        clock.Now += TimeSpan.FromSeconds(11);
        c.Tick();
        c.Tick();
        Assert.Equal([PlayerController.NoControls], said);
        c.OnConnected();
        Assert.Single(sent);
    }

    [Fact]
    public void Nothing_is_read_or_kept_while_not_watching()
    {
        var sent = new List<IpcMessage>();
        var c = new PlayerController(sent.Add);
        c.SetWatching(true);
        Assert.Empty(sent);
        c.OnConnected();
        Assert.Equal([new WatchPlayer(true, null)], sent);
        c.Handle(Spotify);
        Assert.Equal("Song", c.Status?.Title);
        c.SetWatching(false);
        Assert.Null(c.Status);
        c.Handle(Spotify); // a late one
        Assert.Null(c.Status);
        Assert.Equal(new WatchPlayer(false, null), sent[^1]);
    }

    [Fact]
    public void Listeners_have_no_buttons()
    {
        Assert.Equal(PlayerRole.Listener, PlayerWindowRules.RoleOf(false, true));
        Assert.Equal(PlayerRole.Host, PlayerWindowRules.RoleOf(true, true));
        Assert.Equal(PlayerRole.Host, PlayerWindowRules.RoleOf(false, false));
    }

    [Fact]
    public void Opens_with_a_capture_and_closes_after_it()
    {
        var r = new PlayerWindowRules();
        const AudioCaptureMode app = AudioCaptureMode.Application;
        Assert.Null(r.Update(true, null, app, false, null));
        Assert.True(r.WantsStatus(true, 1));
        Assert.False(r.WantsStatus(false, 1));
        Assert.Null(r.Update(true, 1, app, false, null));
        Assert.Null(r.Update(true, 1, app, false, PlayerStatus.None));
        Assert.Null(r.Update(true, 1, app, false, Spotify with { Captured = false })); // some other app's controls
        Assert.True(r.Update(true, 1, app, false, Spotify));
        Assert.Null(r.Update(true, 1, app, true, Spotify));
        Assert.Null(r.Update(true, 2, app, true, Spotify)); // straight into the next capture
        Assert.False(r.Update(true, null, app, true, Spotify));
    }

    [Fact]
    public void Sharing_everything_opens_it_for_any_app()
    {
        Assert.True(new PlayerWindowRules().Update(true, 1, AudioCaptureMode.Desktop, false, Spotify with { Captured = false }));
        Assert.Null(new PlayerWindowRules().Update(false, 1, AudioCaptureMode.Desktop, false, Spotify));
    }

    [Fact]
    public void Closed_or_opened_by_hand_stays_that_way()
    {
        const AudioCaptureMode app = AudioCaptureMode.Application;
        var r = new PlayerWindowRules();
        Assert.True(r.Update(true, 1, app, false, Spotify));
        r.ByHand(); // closed
        Assert.Null(r.Update(true, 1, app, false, Spotify));
        Assert.False(r.WantsStatus(true, 1));
        Assert.Null(r.Update(true, null, app, false, null));
        Assert.True(r.Update(true, 2, app, false, Spotify)); // the next capture opens it again

        var already = new PlayerWindowRules();
        already.ByHand(); // opened before the capture
        Assert.Null(already.Update(true, 1, app, true, Spotify));
        Assert.Null(already.Update(true, null, app, true, Spotify)); // and stays open after it
    }

    [Fact]
    public void Kept_on_the_screen()
    {
        Vector2 screen = new(1920, 1080), size = new(300, 130);
        Assert.Equal(new Vector2(1620, 950), PlayerWindowRules.KeepOnScreen(new(1800, 1060), size, Vector2.Zero, screen));
        Assert.Equal(new Vector2(100, 100), PlayerWindowRules.KeepOnScreen(new(100, 100), size, Vector2.Zero, screen));
        Assert.Equal(Vector2.Zero, PlayerWindowRules.KeepOnScreen(new(-50, -9), size, Vector2.Zero, screen));
    }
}
