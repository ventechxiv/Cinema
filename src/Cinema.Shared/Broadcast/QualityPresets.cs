namespace Cinema.Shared.Broadcast;

/// <summary>Broadcast quality preset. Used by Phase 4 encoding; defined now so settings persist.</summary>
public sealed record QualityPreset(string Id, string Label, int Width, int Height, int Fps, int TargetKbps, bool Experimental = false);

public static class QualityPresets
{
    public static IReadOnlyList<QualityPreset> All { get; } =
    [
        new("360p30", "360p · 30 FPS", 640, 360, 30, 800),
        new("480p30", "480p · 30 FPS", 854, 480, 30, 1_200),
        new("720p30", "720p · 30 FPS", 1280, 720, 30, 2_500),
        new("720p60", "720p · 60 FPS", 1280, 720, 60, 4_000),
        new("1080p30", "1080p · 30 FPS", 1920, 1080, 30, 4_500),
        new("1080p60", "1080p · 60 FPS", 1920, 1080, 60, 6_500),
        new("1440p30", "1440p · 30 FPS (experimental)", 2560, 1440, 30, 8_000, Experimental: true),
    ];

    public const string DefaultId = "720p30";

    public static QualityPreset Default => Get(DefaultId);

    /// <summary>Returns the preset, or the default for unknown/untrusted ids.</summary>
    public static QualityPreset Get(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All.First(p => p.Id == DefaultId);

    /// <summary>Output size that fits within the preset while keeping the source aspect ratio (even dimensions for H.264).</summary>
    public static (int Width, int Height) FitWithin(QualityPreset preset, int sourceWidth, int sourceHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0) return (preset.Width, preset.Height);
        var scale = Math.Min(1.0, Math.Min((double)preset.Width / sourceWidth, (double)preset.Height / sourceHeight));
        var w = Math.Max(2, (int)Math.Round(sourceWidth * scale) & ~1);
        var h = Math.Max(2, (int)Math.Round(sourceHeight * scale) & ~1);
        return (w, h);
    }
}
