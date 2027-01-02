using System.Numerics;

namespace Cinema.Shared.Capture;

/// <summary>A187: which monitor a window belongs to.</summary>
public static class Screens
{
    /// <summary>
    /// The monitor that holds the first of these points that is on one at all; if none is, the monitor nearest to the last point.
    /// Null without monitors.
    /// </summary>
    public static (Vector2 Position, Vector2 Size)? Choose(IReadOnlyList<(Vector2 Position, Vector2 Size)> monitors, params Vector2[] points)
    {
        (Vector2 Position, Vector2 Size)? nearest = null;
        foreach (var point in points)
        {
            nearest = null;
            var best = float.MaxValue;
            foreach (var m in monitors)
            {
                var end = m.Position + m.Size;
                if (point.X >= m.Position.X && point.Y >= m.Position.Y && point.X < end.X && point.Y < end.Y) return m;
                var distance = Vector2.DistanceSquared(point, Vector2.Clamp(point, m.Position, end));
                if (distance < best) (best, nearest) = (distance, m);
            }
        }
        return nearest;
    }
}
