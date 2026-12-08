using Cinema.Shared.Capture;

namespace Cinema.Tests;

public class RegionMathTests
{
    private const int W = 1920, H = 1080;
    private static readonly CaptureRegion R = new(100, 100, 400, 300); // right 500, bottom 400

    [Fact]
    public void Preview_point_maps_to_source_pixels()
    {
        // Preview is 960x540 = half scale.
        Assert.Equal((200, 100), RegionMath.PreviewToSource(100, 50, 960, 540, W, H));
        Assert.Equal((W, H), RegionMath.PreviewToSource(2000, 2000, 960, 540, W, H)); // clamped
        Assert.Equal((0, 0), RegionMath.PreviewToSource(-5, -5, 960, 540, W, H));
    }

    [Fact]
    public void Corners_in_any_order_make_the_same_region()
    {
        Assert.Equal(new CaptureRegion(10, 20, 90, 80), RegionMath.FromCorners(100, 100, 10, 20, W, H));
        Assert.Equal(new CaptureRegion(10, 20, 90, 80), RegionMath.FromCorners(10, 20, 100, 100, W, H));
    }

    [Fact]
    public void Tiny_selection_grows_to_minimum_size_inside_the_source()
    {
        var r = RegionMath.FromCorners(W, H, W, H, W, H); // a click in the bottom-right corner
        Assert.Equal(new CaptureRegion(W - 16, H - 16, 16, 16), r);
    }

    [Theory]
    [InlineData(100, 100, RegionHandle.TopLeft)]
    [InlineData(500, 400, RegionHandle.BottomRight)]
    [InlineData(500, 100, RegionHandle.TopRight)]
    [InlineData(100, 400, RegionHandle.BottomLeft)]
    [InlineData(103, 250, RegionHandle.Left)]
    [InlineData(497, 250, RegionHandle.Right)]
    [InlineData(300, 98, RegionHandle.Top)]
    [InlineData(300, 404, RegionHandle.Bottom)]
    [InlineData(300, 250, RegionHandle.Move)]
    [InlineData(700, 700, RegionHandle.None)]
    [InlineData(300, 90, RegionHandle.None)] // above the top edge, beyond grab distance
    public void Hit_test_finds_handles(int x, int y, RegionHandle expected)
    {
        Assert.Equal(expected, RegionMath.HitTest(R, x, y, grab: 6));
    }

    [Fact]
    public void Move_keeps_size_and_stays_inside()
    {
        Assert.Equal(new CaptureRegion(150, 80, 400, 300), RegionMath.Drag(R, RegionHandle.Move, 50, -20, W, H));
        Assert.Equal(new CaptureRegion(W - 400, H - 300, 400, 300), RegionMath.Drag(R, RegionHandle.Move, 99999, 99999, W, H));
        Assert.Equal(new CaptureRegion(0, 0, 400, 300), RegionMath.Drag(R, RegionHandle.Move, -99999, -99999, W, H));
    }

    [Fact]
    public void Resize_edges_and_corners()
    {
        Assert.Equal(new CaptureRegion(50, 100, 450, 300), RegionMath.Drag(R, RegionHandle.Left, -50, 0, W, H));
        Assert.Equal(new CaptureRegion(100, 100, 500, 300), RegionMath.Drag(R, RegionHandle.Right, 100, 999, W, H)); // dy ignored
        Assert.Equal(new CaptureRegion(100, 60, 400, 340), RegionMath.Drag(R, RegionHandle.Top, 0, -40, W, H));
        Assert.Equal(new CaptureRegion(110, 120, 390, 280), RegionMath.Drag(R, RegionHandle.TopLeft, 10, 20, W, H));
        Assert.Equal(new CaptureRegion(100, 100, 440, 330), RegionMath.Drag(R, RegionHandle.BottomRight, 40, 30, W, H));
        Assert.Equal(new CaptureRegion(100, 80, 450, 320), RegionMath.Drag(R, RegionHandle.TopRight, 50, -20, W, H));
        Assert.Equal(new CaptureRegion(90, 100, 410, 310), RegionMath.Drag(R, RegionHandle.BottomLeft, -10, 10, W, H));
    }

    [Fact]
    public void Resize_never_flips_and_respects_minimum()
    {
        var r = RegionMath.Drag(R, RegionHandle.Left, 10000, 0, W, H);
        Assert.Equal(500 - 16, r.X);
        Assert.Equal(16, r.Width);
        var b = RegionMath.Drag(R, RegionHandle.Bottom, 0, -10000, W, H);
        Assert.Equal(100, b.Y);
        Assert.Equal(16, b.Height);
    }

    [Fact]
    public void Resize_stops_at_source_edges()
    {
        Assert.Equal(W, RegionMath.Drag(R, RegionHandle.BottomRight, 99999, 99999, W, H) is var r ? r.X + r.Width : 0);
        Assert.Equal(0, RegionMath.Drag(R, RegionHandle.TopLeft, -99999, -99999, W, H).X);
    }

    [Fact]
    public void Fit_shrinks_a_saved_region_to_a_smaller_window()
    {
        var saved = new CaptureRegion(600, 400, 800, 600);
        Assert.Equal(new CaptureRegion(600, 400, 200, 200), RegionMath.Fit(saved, 800, 600));
        // Entirely outside: pushed back in at minimum size.
        Assert.Equal(new CaptureRegion(784, 584, 16, 16), RegionMath.Fit(new CaptureRegion(5000, 5000, 100, 100), 800, 600));
    }

    [Fact]
    public void Region_keys_survive_app_restarts()
    {
        var a = new CaptureSourceInfo("window:1A", CaptureSourceKind.Window, "Doc - Notepad", "Notepad", 800, 600, false, false);
        var b = a with { Id = "window:2B", Name = "Other - Notepad" };
        Assert.Equal(RegionMath.KeyFor(a), RegionMath.KeyFor(b));
        Assert.Equal("app:notepad", RegionMath.KeyFor(a));
        var m = new CaptureSourceInfo("monitor:DISPLAY2", CaptureSourceKind.Monitor, "Monitor 2", null, W, H, true, false);
        Assert.Equal("monitor:DISPLAY2", RegionMath.KeyFor(m));
        Assert.Equal("window:9", RegionMath.KeyFor(a with { Id = "window:9", ProcessName = null }));
    }
}

public class RegionMathRobustnessTests
{
    [Fact]
    public void Drag_after_the_source_shrank_does_not_throw_and_stays_inside()
    {
        var start = new CaptureRegion(1500, 900, 400, 150); // fits 1920x1080
        foreach (var handle in Enum.GetValues<RegionHandle>())
        {
            var r = RegionMath.Drag(start, handle, 30, -20, 800, 600); // window shrank mid-drag
            Assert.InRange(r.X, 0, 800);
            Assert.InRange(r.Y, 0, 600);
            Assert.True(r.X + r.Width <= 800 && r.Y + r.Height <= 600, $"{handle}: {r}");
        }
    }

    [Fact]
    public void Sources_smaller_than_the_minimum_never_throw()
    {
        var start = new CaptureRegion(0, 0, 16, 16);
        foreach (var handle in Enum.GetValues<RegionHandle>())
        {
            var r = RegionMath.Drag(start, handle, 5, 5, 10, 8);
            Assert.True(r.X >= 0 && r.Y >= 0 && r.X + r.Width <= 10 && r.Y + r.Height <= 8, $"{handle}: {r}");
        }
        var c = RegionMath.FromCorners(0, 0, 50, 50, 10, 8);
        Assert.Equal(new CaptureRegion(0, 0, 10, 8), c);
    }

    [Fact]
    public void Random_drags_always_produce_valid_regions()
    {
        var rng = new Random(1234);
        for (var i = 0; i < 5000; i++)
        {
            int w = rng.Next(1, 4000), h = rng.Next(1, 3000);
            var start = new CaptureRegion(rng.Next(-100, 5000), rng.Next(-100, 5000), rng.Next(1, 5000), rng.Next(1, 5000));
            var handle = (RegionHandle)rng.Next(0, 10);
            var r = RegionMath.Drag(start, handle, rng.Next(-6000, 6000), rng.Next(-6000, 6000), w, h);
            Assert.True(r.X >= 0 && r.Y >= 0 && r.X + r.Width <= w && r.Y + r.Height <= h, $"#{i} {handle} {start} in {w}x{h} -> {r}");
            Assert.True(r.Width >= Math.Min(16, w) && r.Height >= Math.Min(16, h), $"#{i} too small: {r}");
        }
    }
}
