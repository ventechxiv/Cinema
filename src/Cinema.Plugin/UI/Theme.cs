using System.Numerics;

namespace Cinema.Plugin.UI;

/// <summary>Neutral Cinema palette (no community branding).</summary>
internal static class Theme
{
    public static readonly Vector4 Accent = new(0.55f, 0.47f, 0.95f, 1f);
    public static readonly Vector4 Live = new(0.90f, 0.22f, 0.24f, 1f);
    public static readonly Vector4 Good = new(0.30f, 0.80f, 0.45f, 1f);
    public static readonly Vector4 Warn = new(0.95f, 0.75f, 0.30f, 1f);
    public static readonly Vector4 Muted = new(0.62f, 0.62f, 0.66f, 1f);
    public static readonly Vector4 PreviewBg = new(0.06f, 0.06f, 0.08f, 1f);
    public static readonly Vector4 StopButton = new(0.62f, 0.13f, 0.14f, 1f);
    public static readonly Vector4 StopButtonHover = new(0.75f, 0.18f, 0.19f, 1f);
    public static readonly Vector4 StartButton = new(0.20f, 0.45f, 0.30f, 1f);
    public static readonly Vector4 StartButtonHover = new(0.25f, 0.55f, 0.36f, 1f);

    public static string FormatDuration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
}
