using Cinema.Shared.Broadcast;

namespace Cinema.Tests;

public class StableOutputSizeTests
{
    [Fact]
    public void A_toolbar_flicker_keeps_the_picture_size()
    {
        var s = new StableOutputSize();
        Assert.True(s.Next(1280, 720, 0).Full);
        for (var t = 100; t < 20_000; t += 100)
        {
            var l = s.Next(1280, t % 3000 < 1500 ? 688 : 720, t);
            Assert.Equal((1280, 720), (l.Width, l.Height));
        }
    }

    [Fact]
    public void A_slightly_smaller_source_is_centred_with_even_bars()
    {
        var s = new StableOutputSize();
        s.Next(1280, 720, 0);
        var l = s.Next(1280, 688, 10);
        Assert.Equal((1280, 720), (l.Width, l.Height));
        Assert.Equal((0, 16, 1280, 688), (l.X, l.Y, l.PictureWidth, l.PictureHeight));
        Assert.False(l.Full);
    }

    [Fact]
    public void A_wider_source_is_fitted_by_width()
    {
        var l = StableOutputSize.Inside(1280, 720, 1300, 720);
        Assert.Equal(1280, l.PictureWidth);
        Assert.True(l.PictureHeight <= 720 && l.PictureHeight % 2 == 0 && l.Y % 2 == 0);
    }

    [Fact]
    public void A_different_picture_takes_over_once_it_lasts()
    {
        var s = new StableOutputSize();
        s.Next(1280, 720, 0);
        var early = s.Next(960, 720, 100);              // a 4:3 window
        Assert.Equal((1280, 720), (early.Width, early.Height));
        var settled = s.Next(960, 720, 100 + StableOutputSize.SettleMs);
        Assert.Equal((960, 720), (settled.Width, settled.Height));
        Assert.True(settled.Full);
    }

    [Fact]
    public void A_brief_big_change_does_not_take_over()
    {
        var s = new StableOutputSize();
        s.Next(1280, 720, 0);
        s.Next(640, 360, 100);
        s.Next(1280, 720, 500);                         // back before it settled
        var l = s.Next(640, 360, 600 + StableOutputSize.SettleMs - 1);
        Assert.Equal((1280, 720), (l.Width, l.Height));
    }
}
