using Cinema.Shared.Broadcast;
using Cinema.Shared.Capture;

namespace Cinema.Tests;

public class CaptureModelTests
{
    [Fact]
    public void Region_inside_source_is_unchanged()
    {
        var r = new CaptureRegion(10, 20, 300, 200).ClampTo(1920, 1080);
        Assert.Equal(new CaptureRegion(10, 20, 300, 200), r);
    }

    [Fact]
    public void Region_is_clamped_to_source()
    {
        Assert.Equal(new CaptureRegion(1800, 1000, 120, 80), new CaptureRegion(1800, 1000, 500, 500).ClampTo(1920, 1080));
    }

    [Fact]
    public void Region_outside_source_is_null()
    {
        Assert.Null(new CaptureRegion(5000, 5000, 100, 100).ClampTo(1920, 1080));
        Assert.Null(new CaptureRegion(1910, 0, 100, 100).ClampTo(1920, 1080)); // 10 px wide < minimum
    }

    [Fact]
    public void Region_with_overflowing_size_does_not_wrap()
    {
        Assert.Equal(new CaptureRegion(100, 100, 1820, 980), new CaptureRegion(100, 100, int.MaxValue, int.MaxValue).ClampTo(1920, 1080));
    }

    [Fact]
    public void Default_quality_is_720p30()
    {
        Assert.Equal((1280, 720, 30), (QualityPresets.Default.Width, QualityPresets.Default.Height, QualityPresets.Default.Fps));
        Assert.Equal("720p30", QualityPresets.Get("garbage").Id);
        Assert.Contains(QualityPresets.All, p => p.Id == "1080p60");
    }

    [Theory]
    [InlineData(3840, 2160, 1280, 720)]
    [InlineData(1280, 720, 1280, 720)]
    [InlineData(800, 600, 800, 600)] // never upscales
    [InlineData(3440, 1440, 1280, 536)] // ultrawide keeps aspect, even dims
    [InlineData(1080, 1920, 404, 720)] // vertical
    public void FitWithin_keeps_aspect_and_even_sizes(int sw, int sh, int ew, int eh)
    {
        var (w, h) = QualityPresets.FitWithin(QualityPresets.Default, sw, sh);
        Assert.Equal((ew, eh), (w, h));
        Assert.Equal(0, w % 2);
        Assert.Equal(0, h % 2);
    }
}
