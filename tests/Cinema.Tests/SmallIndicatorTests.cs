using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using Xunit;

namespace Cinema.Tests;

/// <summary>A180: the capture indicator can be small, but never hides what matters.</summary>
public class SmallIndicatorTests
{
    private static SmallIndicator Settled(string label = "LIVE")
    {
        var s = new SmallIndicator();
        Assert.False(s.IsSmall(true, label, false, false, 0));
        Assert.True(s.IsSmall(true, label, false, false, SmallIndicator.FullAfterChangeMs));
        return s;
    }

    [Fact]
    public void Full_bar_unless_the_setting_is_on() =>
        Assert.False(new SmallIndicator().IsSmall(false, "LIVE", false, false, 1_000_000));

    [Fact]
    public void Opens_when_pointed_at_and_lingers()
    {
        var s = Settled();
        Assert.False(s.IsSmall(true, "LIVE", false, true, 10_000));
        Assert.False(s.IsSmall(true, "LIVE", false, false, 10_000 + SmallIndicator.LingerMs - 1));
        Assert.True(s.IsSmall(true, "LIVE", false, false, 10_000 + SmallIndicator.LingerMs));
    }

    [Fact]
    public void Opens_on_every_change_and_on_every_new_capture()
    {
        var s = Settled();
        Assert.False(s.IsSmall(true, "LIVE · MIC ON", false, false, 20_000));
        Assert.True(s.IsSmall(true, "LIVE · MIC ON", false, false, 20_000 + SmallIndicator.FullAfterChangeMs));
        s.Reset();
        Assert.False(s.IsSmall(true, "LIVE · MIC ON", false, false, 40_000));
    }

    [Fact]
    public void Stays_open_while_something_is_wrong()
    {
        var s = Settled();
        Assert.False(s.IsSmall(true, "LIVE", true, false, 500_000));
        Assert.True(s.IsSmall(true, "LIVE", false, false, 500_001));
    }

    [Fact]
    public void Label_says_what_is_shared()
    {
        Assert.Equal("Capturing", SmallIndicator.Label(false, LiveState.Off, false, false));
        Assert.Equal("Capturing sound · MIC ON", SmallIndicator.Label(false, LiveState.Off, true, true));
        Assert.Equal("LIVE", SmallIndicator.Label(true, LiveState.Live, false, false));
        Assert.Equal("ON AIR · MIC ON", SmallIndicator.Label(true, LiveState.Live, true, true));
        Assert.Equal("GOING LIVE…", SmallIndicator.Label(true, LiveState.Connecting, false, false));
    }

    /// <summary>Plays frames like ImGui does: the width follows the content one frame later.</summary>
    private sealed class Bar(float x, float width, float full = 500)
    {
        public readonly SmallIndicator Indicator = new();
        public float X = x, Width = width;
        public void Frames(bool small, int count = 5, bool mouseDown = false)
        {
            for (var i = 0; i < count; i++)
            {
                X = Indicator.PlaceX(X, Width, small, mouseDown, 0, 1920);
                Width = small ? 100 : full;
            }
        }
    }

    [Theory]
    [InlineData(1820, 1420)] // at the right edge: opens to the left
    [InlineData(1500, 1420)] // only as far as needed
    [InlineData(300, 300)]   // fits: stays put
    public void Full_bar_fits_and_small_form_returns(float home, float opened)
    {
        var bar = new Bar(home, 100);
        bar.Frames(false); // as after a restart: the saved place of the small form
        Assert.Equal(opened, bar.X);
        bar.Frames(true);
        bar.X = home; // put there by the player
        bar.Frames(true);
        for (var i = 0; i < 20; i++)
        {
            bar.Frames(false);
            Assert.Equal(opened, bar.X);
            bar.Frames(true);
            Assert.Equal(home, bar.X);
        }
    }

    [Fact]
    public void Long_bar_left_of_the_middle_fits_too()
    {
        var bar = new Bar(780, 100, full: 1200);
        bar.Frames(true);
        bar.Frames(false);
        Assert.Equal(720, bar.X);
    }

    [Fact]
    public void Moved_bar_shrinks_where_it_was_moved_to()
    {
        var bar = new Bar(1820, 100);
        bar.Frames(false);
        bar.Frames(true);
        bar.Frames(false);
        bar.X = 0;
        bar.Frames(true);
        Assert.Equal(0, bar.X);
        bar.Frames(false);
        bar.X = 1400;
        bar.Frames(true);
        Assert.Equal(1800, bar.X);
    }

    [Fact]
    public void Small_form_is_never_off_the_left_edge()
    {
        var bar = new Bar(-300, 500);
        bar.Frames(false);
        Assert.Equal(-300, bar.X); // Stop is still on the screen
        bar.Frames(true);
        Assert.Equal(0, bar.X);
        bar.Frames(false);
        bar.Frames(true);
        Assert.Equal(0, bar.X);
    }

    [Fact]
    public void Bar_across_two_screens_stays_and_returns()
    {
        // Screens 0-1920 and 1920-3840; the limits follow the bar's right end, as in the window.
        var s = new SmallIndicator();
        float x = 1820, width = 100;
        void Frames(bool small)
        {
            for (var i = 0; i < 5; i++)
            {
                var left = x + width - 1 >= 1920 ? 1920 : 0;
                x = s.PlaceX(x, width, small, false, left, left + 1920);
                if (small && width > 100) Assert.Equal(1820, x); // no jump before it shrinks
                width = small ? 100 : 500;
            }
        }
        Frames(false);
        Frames(true);
        for (var i = 0; i < 5; i++)
        {
            x = 1820;
            Frames(false);
            Assert.Equal(1820, x);
            Frames(true);
        }
        Assert.Equal(1820, x);
    }

    [Fact]
    public void A_slow_drag_counts_as_a_move()
    {
        var bar = new Bar(1820, 100);
        bar.Frames(false);
        bar.Frames(true);
        bar.Frames(false);
        for (var i = 0; i < 320; i++) { bar.X -= 1; bar.Frames(false, 1, mouseDown: true); }
        Assert.Equal(1100, bar.X);
        bar.Frames(true);
        Assert.Equal(1500, bar.X); // right half: keeps its right end, not the old place
    }

    [Fact]
    public void Does_not_fight_a_drag()
    {
        var bar = new Bar(1700, 500);
        bar.Frames(false, mouseDown: true);
        Assert.Equal(1700, bar.X);
        bar.Frames(false);
        Assert.Equal(1420, bar.X);
    }

    [Fact]
    public void Stop_ignores_the_click_that_opened_the_bar()
    {
        var s = Settled();
        Assert.True(s.StopReady(10_000));
        s.IsSmall(true, "LIVE", false, true, 10_000);
        Assert.False(s.StopReady(10_000 + SmallIndicator.StopGuardMs - 1));
        Assert.True(s.StopReady(10_000 + SmallIndicator.StopGuardMs));
    }
}
