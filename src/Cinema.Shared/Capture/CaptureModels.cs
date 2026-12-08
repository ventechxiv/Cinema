namespace Cinema.Shared.Capture;

public enum CaptureSourceKind
{
    Monitor,
    Window,
}

/// <summary>A capturable monitor or top-level window, as enumerated by the companion.</summary>
/// <param name="Id">"monitor:&lt;n&gt;" or "window:&lt;hwnd hex&gt;". Opaque to the plugin.</param>
/// <param name="IsGameClient">True for the FFXIV window itself (capturing it into itself recurses).</param>
public sealed record CaptureSourceInfo(
    string Id,
    CaptureSourceKind Kind,
    string Name,
    string? ProcessName,
    int Width,
    int Height,
    bool IsPrimary,
    bool IsGameClient);

/// <summary>A crop rectangle in source pixels.</summary>
public sealed record CaptureRegion(int X, int Y, int Width, int Height)
{
    /// <summary>Clamps the region to a source of the given size. Returns null if nothing is left.</summary>
    public CaptureRegion? ClampTo(int sourceWidth, int sourceHeight)
    {
        var x = Math.Clamp(X, 0, sourceWidth);
        var y = Math.Clamp(Y, 0, sourceHeight);
        var right = Math.Clamp((long)X + Width, 0, sourceWidth);
        var bottom = Math.Clamp((long)Y + Height, 0, sourceHeight);
        var w = (int)(right - x);
        var h = (int)(bottom - y);
        return w < CaptureLimits.MinDimension || h < CaptureLimits.MinDimension ? null : new CaptureRegion(x, y, w, h);
    }
}

/// <param name="Audio">Audio to capture with the picture; null = none.</param>
public sealed record CaptureOptions(bool ShowCursor, CaptureRegion? Region, int MaxFps, Cinema.Shared.Audio.AudioOptions? Audio = null)
{
    public static CaptureOptions Default { get; } = new(ShowCursor: false, Region: null, MaxFps: 30);
}

public static class CaptureLimits
{
    public const int MinFps = 1;
    public const int MaxFps = 240;
    public const int MinDimension = 16;
    /// <summary>D3D11 feature level 11 maximum texture dimension.</summary>
    public const int MaxDimension = 16384;
}
