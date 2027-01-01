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

    /// <summary>Same name, same colour (a stable hash, not string.GetHashCode, which changes per run).</summary>
    private static Vector4 NameColour(string name)
    {
        uint h = 2166136261;
        foreach (var c in name.ToLowerInvariant()) h = (h ^ c) * 16777619;
        return Theme.NameColours[h % (uint)Theme.NameColours.Length];
    }

    /// <summary>
    /// "Watching (3)" and the names, enlarged and coloured, wrapped to the window.
    /// <paramref name="total"/> may exceed the names listed (only the first 50 are sent).
    /// A91: <paramref name="host"/>, the one broadcasting, comes first with a star; the companion lists only
    /// the others, so the host is added here and counted.
    /// A167: with <paramref name="ids"/> (your own room), clicking a name offers to remove or ban them.
    /// </summary>
    private void DrawPeople(string heading, IReadOnlyList<string> names, int total, string? host = null, bool hostIsYou = false,
        IReadOnlyList<string>? ids = null)
    {
        if (names.Count == 0 && host is null) return;
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, $"{heading} ({Math.Max(total, names.Count) + (host is null ? 0 : 1)})");
        ImGui.SetWindowFontScale(PeopleScale);
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var gap = ImGui.GetStyle().ItemSpacing.X * 2;
        var first = true;
        void Name(string text, Vector4 colour)
        {
            if (!first)
            {
                ImGui.SameLine(0, gap);
                if (ImGui.GetCursorScreenPos().X + ImGui.CalcTextSize(text).X > right) ImGui.NewLine();
            }
            first = false;
            ImGui.TextColored(colour, text);
        }
        if (host is not null)
        {
            Name("★ " + SafeLabel(host) + (hostIsYou ? " (host, you)" : " (host)"), NameColour(host));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(hostIsYou ? "You are broadcasting to this room." : "Broadcasting to this room.");
        }
        var openMenu = false;
        for (var i = 0; i < names.Count; i++)
        {
            Name("● " + SafeLabel(names[i]), NameColour(names[i]));
            if (ids is null || i >= ids.Count || ids[i].Length == 0 || ids[i] == config.LiveIdentity + "-sub") continue; // not yourself
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip("Click to remove or ban");
            }
            if (ImGui.IsItemClicked()) (guestMenu, openMenu) = ((ids[i], names[i]), true);
        }
        var more = total - names.Count;
        if (more > 0)
        {
            ImGui.SameLine(0, gap);
            ImGui.TextColored(Theme.Muted, $"and {more} more");
        }
        ImGui.SetWindowFontScale(1f);
        if (ids is not null) DrawGuestMenu(openMenu);
        ImGui.Spacing();
    }
}
