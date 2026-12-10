using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>A90: corner screen options (Watch tab while watching, and the Screens tab).</summary>
internal sealed partial class MainWindow
{
    private void DrawCornerScreenOptions(bool compact)
    {
        var on = config.CornerScreen;
        if (ImGui.Checkbox("Corner screen##cornerOn", ref on)) { config.CornerScreen = on; save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A small picture on your game screen that stays with you while you travel, so you don't miss anything.");
        if (!config.CornerScreen)
        {
            if (!compact) ImGui.TextColored(Theme.Muted, "Keeps the picture on your game screen while you move around (also /kittycast corner).");
            return;
        }

        ImGui.SameLine();
        var locked = config.CornerScreenLocked;
        if (ImGui.Checkbox("Locked##cornerLock", ref locked)) { config.CornerScreenLocked = locked; save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Locked: it stays put and clicks pass through it to the game.\nUnlocked: drag it to move it, drag an edge to resize it.");
        ImGui.SameLine();
        var opacity = config.CornerScreenOpacity;
        ImGui.SetNextItemWidth(120);
        if (ImGui.SliderFloat("Opacity##cornerOpacity", ref opacity, 0.2f, 1f, "%.2f")) config.CornerScreenOpacity = opacity;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();

        if (!compact)
            ImGui.TextColored(Theme.Muted, "It shows the broadcast you watch, or your own capture, and hides with the game's UI.");
        if (!live.IsWatching && !controller.IsActive)
            ImGui.TextColored(Theme.Muted, "It appears once you watch a broadcast or start a capture.");
    }
}
