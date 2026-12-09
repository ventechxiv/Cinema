using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A80: who is in the room, large and colourful: the point of a watch party is seeing who came.
/// Each name keeps the same colour every time (from its letters), so people are easy to spot.
/// </summary>
internal sealed partial class MainWindow
{
    private const float PeopleScale = 1.35f;

    // Bright, distinct colours that read well on Cinema's dark background.
    private static readonly Vector4[] NameColours =
    [
        new(1.00f, 0.55f, 0.55f, 1f), // coral
        new(1.00f, 0.75f, 0.35f, 1f), // amber
        new(0.95f, 0.92f, 0.45f, 1f), // lemon
        new(0.55f, 0.92f, 0.50f, 1f), // green
        new(0.40f, 0.90f, 0.85f, 1f), // teal
        new(0.50f, 0.75f, 1.00f, 1f), // sky
        new(0.72f, 0.62f, 1.00f, 1f), // lavender
        new(1.00f, 0.60f, 0.90f, 1f), // pink
    ];

    /// <summary>Same name, same colour (a stable hash, not string.GetHashCode, which changes per run).</summary>
    private static Vector4 NameColour(string name)
    {
        uint h = 2166136261;
        foreach (var c in name.ToLowerInvariant()) h = (h ^ c) * 16777619;
        return NameColours[h % (uint)NameColours.Length];
    }

    /// <summary>
    /// "Watching (3)" and the names, enlarged and coloured, wrapped to the window.
    /// <paramref name="total"/> may exceed the names listed (only the first 50 are sent).
    /// </summary>
    private static void DrawPeople(string heading, IReadOnlyList<string> names, int total)
    {
        if (names.Count == 0) return;
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, $"{heading} ({Math.Max(total, names.Count)})");
        ImGui.SetWindowFontScale(PeopleScale);
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var gap = ImGui.GetStyle().ItemSpacing.X * 2;
        for (var i = 0; i < names.Count; i++)
        {
            var text = "● " + SafeLabel(names[i]);
            if (i > 0)
            {
                ImGui.SameLine(0, gap);
                if (ImGui.GetCursorScreenPos().X + ImGui.CalcTextSize(text).X > right) ImGui.NewLine();
            }
            ImGui.TextColored(NameColour(names[i]), text);
        }
        var more = total - names.Count;
        if (more > 0)
        {
            ImGui.SameLine(0, gap);
            ImGui.TextColored(Theme.Muted, $"and {more} more");
        }
        ImGui.SetWindowFontScale(1f);
        ImGui.Spacing();
    }
}
