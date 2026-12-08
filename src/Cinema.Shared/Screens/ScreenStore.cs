using System.Numerics;

namespace Cinema.Shared.Screens;

/// <summary>
/// Plain serializable form of a <see cref="ScreenPlacement"/> for the plugin configuration
/// (only simple properties, so the JSON stays readable and hand edits are sanitized on load).
/// </summary>
[Serializable]
public sealed class StoredScreen
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "Screen";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Yaw { get; set; }
    public float Pitch { get; set; }
    public float Roll { get; set; }
    public float Width { get; set; } = 3f;
    public bool Visible { get; set; } = true;

    public static StoredScreen From(ScreenPlacement s) => new()
    {
        Id = s.Id, Name = s.Name, X = s.Position.X, Y = s.Position.Y, Z = s.Position.Z,
        Yaw = s.Yaw, Pitch = s.Pitch, Roll = s.Roll, Width = s.Width, Visible = s.Visible,
    };

    public ScreenPlacement ToPlacement() =>
        ScreenMath.Sanitize(new ScreenPlacement(Id, Name ?? "", new Vector3(X, Y, Z), Yaw, Pitch, Roll, Width, Visible));
}

/// <summary>Reads and writes the per-location screen lists, keeping the number of locations bounded.</summary>
public static class ScreenStore
{
    public static IReadOnlyList<ScreenPlacement> Load(IReadOnlyDictionary<string, List<StoredScreen>> store, string key) =>
        store.TryGetValue(key, out var list) && list is not null
            ? list.Where(s => s is not null).Select(s => s.ToPlacement()).Take(ScreenLimits.MaxScreensPerLocation).ToList()
            : [];

    /// <summary>True when screens may be saved for <paramref name="key"/> (it is stored already, or there is room).</summary>
    public static bool CanStore(IReadOnlyDictionary<string, List<StoredScreen>> store, string key) =>
        store.ContainsKey(key) || store.Count < ScreenLimits.MaxLocations;

    /// <summary>
    /// Saves one location's screens. An empty list removes the location. Saved layouts are never
    /// dropped to make room: when <see cref="ScreenLimits.MaxLocations"/> is reached a new location is
    /// refused (returns false) and the user is asked to clear an old one.
    /// </summary>
    public static bool Save(Dictionary<string, List<StoredScreen>> store, string key, IReadOnlyList<ScreenPlacement> screens)
    {
        if (screens.Count == 0)
        {
            store.Remove(key);
            return true;
        }
        if (!CanStore(store, key)) return false;
        store[key] = screens.Take(ScreenLimits.MaxScreensPerLocation).Select(StoredScreen.From).ToList();
        return true;
    }
}
