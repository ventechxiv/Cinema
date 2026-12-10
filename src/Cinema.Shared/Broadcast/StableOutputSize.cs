namespace Cinema.Shared.Broadcast;

/// <summary>Where the picture goes: the size of the broadcast picture, and the rectangle the source fills in it.</summary>
public readonly record struct OutputLayout(int Width, int Height, int X, int Y, int PictureWidth, int PictureHeight)
{
    /// <summary>True when the source fills the whole picture (no black bars).</summary>
    public bool Full => X == 0 && Y == 0 && PictureWidth == Width && PictureHeight == Height;
}

/// <summary>
/// A87: keeps the broadcast picture the same size while the captured window changes size a little.
/// A browser showing and hiding its toolbar flipped a window between 1280×688 and 1280×720 every few
/// seconds; each flip restarted the encoder and republished the video, so every viewer re-subscribed.
/// Now the first size is kept and a slightly different source is fitted inside it with thin black bars.
/// A large change (another window, a different shape) takes over once it has lasted <see cref="SettleMs"/>.
/// Not thread-safe: one per broadcast, used from the capture thread.
/// </summary>
public sealed class StableOutputSize
{
    /// <summary>A change of more than this share of the width or height counts as a different picture.</summary>
    public const double Tolerance = 0.10;
    public const long SettleMs = 2000;

    private (int W, int H)? kept;
    private (int W, int H)? candidate;
    private long candidateSince;

    /// <summary>The layout for a source whose fitted size (see <see cref="QualityPresets.FitWithin"/>) is <paramref name="fitW"/>×<paramref name="fitH"/>.</summary>
    public OutputLayout Next(int fitW, int fitH, long nowMs)
    {
        if (kept is not { } k)
        {
            kept = (fitW, fitH);
            return new OutputLayout(fitW, fitH, 0, 0, fitW, fitH);
        }
        if ((fitW, fitH) == k)
        {
            candidate = null;
            return new OutputLayout(k.W, k.H, 0, 0, k.W, k.H);
        }
        var small = Math.Abs(fitW - k.W) <= k.W * Tolerance && Math.Abs(fitH - k.H) <= k.H * Tolerance;
        if (!small)
        {
            if (candidate != (fitW, fitH))
            {
                candidate = (fitW, fitH);
                candidateSince = nowMs;
            }
            else if (nowMs - candidateSince >= SettleMs)
            {
                kept = (fitW, fitH);
                candidate = null;
                return new OutputLayout(fitW, fitH, 0, 0, fitW, fitH);
            }
        }
        else candidate = null;
        return Inside(k.W, k.H, fitW, fitH);
    }

    /// <summary>Fits a <paramref name="w"/>×<paramref name="h"/> picture inside the kept size, centred, even sizes and offsets (H.264).</summary>
    public static OutputLayout Inside(int boxW, int boxH, int w, int h)
    {
        var scale = Math.Min((double)boxW / w, (double)boxH / h);
        var pw = Math.Clamp((int)Math.Round(w * scale) & ~1, 2, boxW);
        var ph = Math.Clamp((int)Math.Round(h * scale) & ~1, 2, boxH);
        var x = ((boxW - pw) / 2) & ~1;
        var y = ((boxH - ph) / 2) & ~1;
        return new OutputLayout(boxW, boxH, x, y, pw, ph);
    }
}
