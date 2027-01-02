using System.Numerics;
using Cinema.Shared.Capture;
using Xunit;

namespace Cinema.Tests;

/// <summary>A186, A187: the capture bar's Stop button stays on a screen, whatever the monitors look like.</summary>
public class ScreensTests
{
    private static readonly (Vector2, Vector2) Game = (new(0, 0), new(2560, 1440));
    private static readonly (Vector2, Vector2) LowerRight = (new(2560, 180), new(1920, 1080));
    private static readonly (Vector2, Vector2) Left = (new(-1920, 0), new(1920, 1080));

    private static float Settle(float x, float y, (Vector2, Vector2)[] monitors)
    {
        var s = new SmallIndicator();
        for (var i = 0; i < 5; i++)
        {
            var (pos, size) = Screens.Choose(monitors, new Vector2(x + 499, y + 18), new Vector2(x + 1, y + 18))!.Value;
            x = s.PlaceX(x, 500, false, false, pos.X, pos.X + size.X);
        }
        return x;
    }

    [Fact]
    public void Pulled_back_when_Stop_would_be_above_a_lower_neighbour() => Assert.Equal(2060, Settle(2450, 12, [Game, LowerRight]));

    [Fact]
    public void Stays_across_both_when_Stop_is_on_the_neighbour() => Assert.Equal(2450, Settle(2450, 300, [Game, LowerRight]));

    [Fact]
    public void Stays_when_slightly_over_the_left_edge() => Assert.Equal(-20, Settle(-20, 12, [Game, Left]));

    [Fact]
    public void Pulled_back_when_tucked_above_the_top_right_corner() => Assert.Equal(2060, Settle(2450, -10, [Game]));

    [Fact]
    public void Pulled_back_when_Stop_would_be_below_a_shorter_neighbour() =>
        Assert.Equal(2060, Settle(2450, 1070, [Game, (new(2560, 0), new(1920, 1080))]));

    [Fact]
    public void Stays_when_slightly_over_the_top_left_corner() => Assert.Equal(-15, Settle(-15, -5, [Game, Left]));

    [Fact]
    public void No_monitors() => Assert.Null(Screens.Choose([], Vector2.Zero));
}
