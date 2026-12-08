namespace Cinema.Shared.Capture;

/// <summary>Which part of a region the pointer grabbed.</summary>
public enum RegionHandle
{
    None,
    Move,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>
/// Pure geometry for the drag-to-select region editor. Everything is in source pixels; the UI
/// converts the mouse position with <see cref="PreviewToSource"/>. Results are always inside the
/// source and at least <see cref="CaptureLimits.MinDimension"/> on each side.
/// </summary>
public static class RegionMath
{
    /// <summary>Maps a point on the preview image (which shows the whole source scaled) to source pixels, clamped to the source.</summary>
    public static (int X, int Y) PreviewToSource(float previewX, float previewY, float previewWidth, float previewHeight, int sourceWidth, int sourceHeight)
    {
        if (previewWidth <= 0 || previewHeight <= 0) return (0, 0);
        var x = (int)MathF.Round(previewX / previewWidth * sourceWidth);
        var y = (int)MathF.Round(previewY / previewHeight * sourceHeight);
        return (Math.Clamp(x, 0, sourceWidth), Math.Clamp(y, 0, sourceHeight));
    }

    /// <summary>Region spanned by two corners (any order), clamped to the source and grown to the minimum size.</summary>
    public static CaptureRegion FromCorners(int x0, int y0, int x1, int y1, int sourceWidth, int sourceHeight)
    {
        var left = Math.Clamp(Math.Min(x0, x1), 0, sourceWidth);
        var top = Math.Clamp(Math.Min(y0, y1), 0, sourceHeight);
        var right = Math.Clamp(Math.Max(x0, x1), 0, sourceWidth);
        var bottom = Math.Clamp(Math.Max(y0, y1), 0, sourceHeight);
        (left, right) = EnsureMin(left, right, sourceWidth);
        (top, bottom) = EnsureMin(top, bottom, sourceHeight);
        return new CaptureRegion(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Finds the handle under a point (source pixels). <paramref name="grab"/> is the grab distance in
    /// source pixels (the UI derives it from a fixed on-screen distance). Corners win over edges, edges over Move.
    /// </summary>
    public static RegionHandle HitTest(CaptureRegion r, int x, int y, int grab)
    {
        var right = r.X + r.Width;
        var bottom = r.Y + r.Height;
        bool inY = y >= r.Y - grab && y <= bottom + grab;
        bool inX = x >= r.X - grab && x <= right + grab;
        bool nearL = Math.Abs(x - r.X) <= grab && inY;
        bool nearR = Math.Abs(x - right) <= grab && inY;
        bool nearT = Math.Abs(y - r.Y) <= grab && inX;
        bool nearB = Math.Abs(y - bottom) <= grab && inX;
        if (nearT && nearL) return RegionHandle.TopLeft;
        if (nearT && nearR) return RegionHandle.TopRight;
        if (nearB && nearL) return RegionHandle.BottomLeft;
        if (nearB && nearR) return RegionHandle.BottomRight;
        if (nearL) return RegionHandle.Left;
        if (nearR) return RegionHandle.Right;
        if (nearT) return RegionHandle.Top;
        if (nearB) return RegionHandle.Bottom;
        if (x > r.X && x < right && y > r.Y && y < bottom) return RegionHandle.Move;
        return RegionHandle.None;
    }

    /// <summary>
    /// Applies a drag of (dx, dy) source pixels to the region as it was when the drag began.
    /// Moving keeps the size; resizing never flips the rectangle and stops at the minimum size.
    /// </summary>
    public static CaptureRegion Drag(CaptureRegion start, RegionHandle handle, int dx, int dy, int sourceWidth, int sourceHeight)
    {
        // The source may have shrunk since the drag began (window resized): start from a region that fits.
        start = Fit(start, sourceWidth, sourceHeight);
        int left = start.X, top = start.Y, right = start.X + start.Width, bottom = start.Y + start.Height;
        const int min = CaptureLimits.MinDimension;

        if (handle == RegionHandle.Move)
        {
            var w = Math.Min(start.Width, sourceWidth);
            var h = Math.Min(start.Height, sourceHeight);
            var x = SafeClamp(left + dx, 0, sourceWidth - w);
            var y = SafeClamp(top + dy, 0, sourceHeight - h);
            return new CaptureRegion(x, y, w, h);
        }

        if (handle is RegionHandle.Left or RegionHandle.TopLeft or RegionHandle.BottomLeft)
            left = SafeClamp(left + dx, 0, right - min);
        if (handle is RegionHandle.Right or RegionHandle.TopRight or RegionHandle.BottomRight)
            right = SafeClamp(right + dx, left + min, sourceWidth);
        if (handle is RegionHandle.Top or RegionHandle.TopLeft or RegionHandle.TopRight)
            top = SafeClamp(top + dy, 0, bottom - min);
        if (handle is RegionHandle.Bottom or RegionHandle.BottomLeft or RegionHandle.BottomRight)
            bottom = SafeClamp(bottom + dy, top + min, sourceHeight);

        return FromCorners(left, top, right, bottom, sourceWidth, sourceHeight);
    }

    /// <summary>Clamps a stored region to the current source size (the window may have been resized).</summary>
    public static CaptureRegion Fit(CaptureRegion r, int sourceWidth, int sourceHeight) =>
        FromCorners(r.X, r.Y, r.X + r.Width, r.Y + r.Height, sourceWidth, sourceHeight);

    /// <summary>
    /// Key under which a source's region is remembered. Monitors by device; windows by process name,
    /// because window handles change every time an application restarts.
    /// </summary>
    public static string KeyFor(CaptureSourceInfo source) => source.Kind switch
    {
        CaptureSourceKind.Monitor => source.Id,
        _ => source.ProcessName is { Length: > 0 } p ? "app:" + p.ToLowerInvariant() : source.Id,
    };

    /// <summary>Clamp that never throws: when the range is empty (source smaller than the minimum) it returns the lower bound.</summary>
    private static int SafeClamp(int value, int lo, int hi) => hi < lo ? Math.Max(0, lo) : Math.Clamp(value, lo, hi);

    private static (int Lo, int Hi) EnsureMin(int lo, int hi, int extent)
    {
        const int min = CaptureLimits.MinDimension;
        if (extent < min) return (0, Math.Max(extent, 0));
        if (hi - lo >= min) return (lo, hi);
        hi = Math.Min(lo + min, extent);
        lo = hi - min;
        return (lo, hi);
    }
}
