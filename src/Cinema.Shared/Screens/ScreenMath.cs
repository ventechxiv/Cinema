using System.Numerics;

namespace Cinema.Shared.Screens;

/// <summary>
/// Geometry for world screens. Conventions: Y up; a screen with yaw 0 faces +Z (its front is seen
/// from +Z); FFXIV character rotation 0 also faces +Z. System.Numerics row-vector matrices, as the
/// game's camera matrices are.
/// </summary>
public static class ScreenMath
{
    public const float DegToRad = MathF.PI / 180f;

    public static Quaternion Rotation(ScreenPlacement s) =>
        Quaternion.CreateFromYawPitchRoll(s.Yaw * DegToRad, s.Pitch * DegToRad, s.Roll * DegToRad);

    /// <summary>Outward normal of the front face.</summary>
    public static Vector3 Normal(ScreenPlacement s) => Vector3.Transform(Vector3.UnitZ, Rotation(s));

    /// <summary>World corners in order top-left, top-right, bottom-right, bottom-left (as seen from the front).</summary>
    public static Vector3[] Corners(ScreenPlacement s, float aspect)
    {
        aspect = float.IsFinite(aspect) && aspect > 0.05f && aspect < 20f ? aspect : ScreenLimits.DefaultAspect;
        var hw = s.Width / 2f;
        var hh = s.Width / aspect / 2f;
        var q = Rotation(s);
        return
        [
            s.Position + Vector3.Transform(new Vector3(-hw, hh, 0), q),
            s.Position + Vector3.Transform(new Vector3(hw, hh, 0), q),
            s.Position + Vector3.Transform(new Vector3(hw, -hh, 0), q),
            s.Position + Vector3.Transform(new Vector3(-hw, -hh, 0), q),
        ];
    }

    /// <summary>Yaw (degrees) that turns a screen at <paramref name="from"/> to face <paramref name="to"/> horizontally.</summary>
    public static float YawToward(Vector3 from, Vector3 to)
    {
        var d = to - from;
        if (d.X * d.X + d.Z * d.Z < 1e-6f) return 0;
        return NormalizeAngle(MathF.Atan2(d.X, d.Z) / DegToRad);
    }

    /// <summary>A spot <paramref name="distance"/> in front of a character, raised to roughly eye level, facing them.</summary>
    public static ScreenPlacement InFrontOf(Vector3 characterPosition, float characterRotationRadians, float distance, float width, string name)
    {
        var forward = new Vector3(MathF.Sin(characterRotationRadians), 0, MathF.Cos(characterRotationRadians));
        var center = characterPosition + forward * distance + new Vector3(0, 1.6f, 0);
        return ScreenPlacement.Create(name, center, YawToward(center, characterPosition), width);
    }

    /// <summary>Moves a screen along its facing direction (positive = out of the front, towards viewers).</summary>
    public static ScreenPlacement MoveForward(ScreenPlacement s, float distance) =>
        s with { Position = s.Position + Normal(s) * distance };

    public static float NormalizeAngle(float degrees)
    {
        if (!float.IsFinite(degrees)) return 0;
        degrees %= 360f;
        if (degrees > 180f) degrees -= 360f;
        if (degrees <= -180f) degrees += 360f;
        return degrees;
    }

    public static float Snap(float value, float step) =>
        step > 0 && float.IsFinite(value) ? MathF.Round(value / step) * step : value;

    /// <summary>Clamps everything into safe ranges so a hand-edited or corrupt config can't produce NaN geometry.</summary>
    public static ScreenPlacement Sanitize(ScreenPlacement s)
    {
        static float Coord(float v) => float.IsFinite(v) ? Math.Clamp(v, -ScreenLimits.MaxCoordinate, ScreenLimits.MaxCoordinate) : 0;
        var name = string.IsNullOrWhiteSpace(s.Name) ? "Screen" : s.Name.Trim();
        if (name.Length > ScreenLimits.MaxNameLength) name = name[..ScreenLimits.MaxNameLength];
        return s with
        {
            Id = s.Id == Guid.Empty ? Guid.NewGuid() : s.Id,
            Name = name,
            Position = new Vector3(Coord(s.Position.X), Coord(s.Position.Y), Coord(s.Position.Z)),
            Yaw = NormalizeAngle(s.Yaw),
            Pitch = Math.Clamp(NormalizeAngle(s.Pitch), -90f, 90f),
            Roll = NormalizeAngle(s.Roll),
            Width = float.IsFinite(s.Width) ? Math.Clamp(s.Width, ScreenLimits.MinWidth, ScreenLimits.MaxWidth) : 3f,
        };
    }

    /// <summary>
    /// A view matrix is rotation + translation, so its 4th column must be (0,0,0,1). The game's is
    /// sometimes (0,0,0,0) (seen in housing interiors): that breaks the camera-position inverse (A46)
    /// and, multiplied into a projection, drops the projection's depth term so every pixel lands on
    /// the far plane (A51). Forcing the column back fixes both and changes nothing when it was right.
    /// </summary>
    public static Matrix4x4 RigidView(Matrix4x4 view)
    {
        view.M14 = 0; view.M24 = 0; view.M34 = 0; view.M44 = 1;
        return view;
    }

    /// <summary>
    /// A172: points 5 units ahead of the camera for checking a camera matrix when the character is not on screen.
    /// Off centre on purpose: the exact centre lands in the same place with any projection. There is one for each
    /// direction a camera may look along (-Z or +Z); only the one in front can be seen. Empty for a broken matrix.
    /// </summary>
    public static Vector3[] PointsAhead(Matrix4x4 rigidView)
    {
        if (!Matrix4x4.Invert(rigidView, out var camera)) return [];
        Vector3[] points = [Vector3.Transform(new Vector3(1, 0.5f, -5), camera), Vector3.Transform(new Vector3(1, 0.5f, 5), camera)];
        return points.All(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)) ? points : [];
    }

    /// <summary>
    /// A170: a desktop position as pixels from the game window's top-left corner. They differ when the window
    /// does not start at (0, 0): windowed mode, or the game on a second monitor.
    /// </summary>
    public static Vector2 DesktopToWindow(Vector2 desktop, Vector2 windowPosition) => desktop - windowPosition;

    /// <summary>
    /// Projects a world point with a row-vector view-projection matrix to pixels.
    /// Returns false when the point is behind the camera.
    /// </summary>
    public static bool Project(Vector3 world, Matrix4x4 viewProjection, Vector2 viewport, out Vector2 screen, out float depth)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
        screen = default;
        depth = 0;
        if (clip.W <= 1e-5f || !float.IsFinite(clip.W)) return false;
        var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        screen = new Vector2((ndc.X + 1f) * 0.5f * viewport.X, (1f - ndc.Y) * 0.5f * viewport.Y);
        depth = ndc.Z;
        return true;
    }
}
