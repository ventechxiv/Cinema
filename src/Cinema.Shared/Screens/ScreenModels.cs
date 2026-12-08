using System.Numerics;

namespace Cinema.Shared.Screens;

/// <summary>
/// A virtual screen placed in the world. Local only: nothing is written to housing data or the server.
/// Coordinates are game world units (≈ metres), Y up. Angles are degrees. Height follows the
/// picture's aspect ratio, so only the width is stored.
/// </summary>
public sealed record ScreenPlacement(
    Guid Id,
    string Name,
    Vector3 Position,
    float Yaw,
    float Pitch,
    float Roll,
    float Width,
    bool Visible)
{
    public static ScreenPlacement Create(string name, Vector3 position, float yaw, float width) =>
        new(Guid.NewGuid(), name, position, yaw, 0, 0, width, true);
}

/// <summary>Size presets offered in the editor (width in world units).</summary>
public sealed record ScreenPreset(string Id, string Label, float Width);

public static class ScreenLimits
{
    public const int MaxScreensPerLocation = 8;
    public const int MaxLocations = 64;
    public const int MaxNameLength = 40;
    public const float MinWidth = 0.25f;
    public const float MaxWidth = 40f;
    /// <summary>Positions further than this from the world origin are rejected (game maps are far smaller).</summary>
    public const float MaxCoordinate = 10_000f;
    public const int UndoDepth = 50;
    public const float DefaultAspect = 16f / 9f;

    public static readonly IReadOnlyList<ScreenPreset> Presets =
    [
        new("tv", "TV (1.5 m)", 1.5f),
        new("wall", "Wall screen (3 m)", 3f),
        new("big", "Big screen (5 m)", 5f),
        new("cinema", "Cinema (9 m)", 9f),
    ];
}
