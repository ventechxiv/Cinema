using System.Numerics;
using Cinema.Shared.Screens;
using Xunit;

namespace Cinema.Tests;

public class CornerLayoutTests
{
    [Fact]
    public void WidePictureInTallBoxGetsBarsAboveAndBelow()
    {
        var (offset, size) = CornerLayout.Fit(new Vector2(400, 400), 1280, 720);
        Assert.Equal(new Vector2(400, 225), size);
        Assert.Equal(new Vector2(0, 87.5f), offset);
    }

    [Fact]
    public void TallPictureInWideBoxGetsBarsAtTheSides()
    {
        var (offset, size) = CornerLayout.Fit(new Vector2(640, 360), 720, 1280);
        Assert.Equal(360, size.Y);
        Assert.Equal(202.5f, size.X, 3);
        Assert.Equal((640 - 202.5f) / 2, offset.X, 3);
    }

    [Fact]
    public void NoPictureFitsNothing()
    {
        Assert.Equal((Vector2.Zero, Vector2.Zero), CornerLayout.Fit(new Vector2(400, 300), 0, 720));
        Assert.Equal((Vector2.Zero, Vector2.Zero), CornerLayout.Fit(Vector2.Zero, 1280, 720));
    }

    [Fact]
    public void DefaultSitsInTheTopRightCornerOnScreen()
    {
        var (pos, size) = CornerLayout.Default(new Vector2(2560, 1440));
        Assert.Equal(717, size.X);
        Assert.Equal(MathF.Round(717 * 9f / 16f), size.Y);
        Assert.Equal(2560 - 717 - CornerLayout.Margin, pos.X);
        Assert.True(pos.Y + size.Y < 1440);
    }

    [Fact]
    public void DefaultFitsATinyWindow()
    {
        var (pos, size) = CornerLayout.Default(new Vector2(200, 300));
        Assert.Equal(CornerLayout.MinWidth, size.X);
        Assert.True(pos.X >= 0);
    }
}
