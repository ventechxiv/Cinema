using System.Numerics;

namespace Cinema.Shared.Screens;

/// <summary>
/// A90: sizes for the corner screen, a small picture that stays on the game's screen while the
/// character moves (picture-in-picture), so a viewer can travel without missing anything.
/// </summary>
public static class CornerLayout
{
    public const float MinWidth = 160f;
    public const float Margin = 24f;
    public const float DefaultShare = 0.28f; // of the game window's width

    /// <summary>The picture fitted inside a box of the given size, centred; zero when there is no picture.</summary>
    public static (Vector2 Offset, Vector2 Size) Fit(Vector2 box, int pictureWidth, int pictureHeight)
    {
        if (box.X <= 0 || box.Y <= 0 || pictureWidth <= 0 || pictureHeight <= 0) return (Vector2.Zero, Vector2.Zero);
        var aspect = (float)pictureWidth / pictureHeight;
        var size = box.X / box.Y > aspect ? new Vector2(box.Y * aspect, box.Y) : new Vector2(box.X, box.X / aspect);
        return ((box - size) / 2, size);
    }

    /// <summary>Where the corner screen first appears: the top-right corner, 16:9, below the game's top bar.</summary>
    public static (Vector2 Position, Vector2 Size) Default(Vector2 viewport)
    {
        var width = MathF.Max(MinWidth, MathF.Round(viewport.X * DefaultShare));
        width = MathF.Min(width, MathF.Max(MinWidth, viewport.X - 2 * Margin));
        var size = new Vector2(width, MathF.Round(width * 9f / 16f));
        var position = new Vector2(MathF.Max(0, viewport.X - size.X - Margin), Margin * 4);
        return (position, size);
    }
}
