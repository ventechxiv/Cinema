using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>A90: corner screen options (its card on Decorate, and Now watching on Home).</summary>
internal sealed partial class MainWindow
{
    /// <summary>A127: the corner screen's own card on Decorate (it was in Settings).</summary>
    private void DrawCornerScreenCard()
    {
        ImGui.TextColored(Theme.Accent, "Corner screen");
        ImGui.TextWrapped("A small picture on your game screen that stays with you while you play or travel. It shows the room you're watching, or your own capture.");
        if (!config.CornerScreen)
        {
            if (Theme.BigButton("Turn on corner screen##cornerCard")) { config.CornerScreen = true; save(); }
            return;
        }
        if (Theme.BigButton("Turn off corner screen##cornerCard")) { config.CornerScreen = false; save(); return; }
        DrawCornerLockAndOpacity();
        if (!live.IsWatching && !controller.IsActive)
            ImGui.TextColored(Theme.Warn, "It appears once you watch a room or start a capture.");
        ImGui.TextColored(Theme.Muted, "Drag it to move it, or drag an edge to resize it. Locked, clicks go through it to the game. You can also type /kittycast corner.");
    }

    private void DrawCornerScreenOptions()
    {
        var on = config.CornerScreen;
        if (ImGui.Checkbox("Corner screen##cornerOn", ref on)) { config.CornerScreen = on; save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A small picture on your game screen that stays with you while you travel, so you don't miss anything.");
        if (!config.CornerScreen) return;
        ImGui.SameLine();
        DrawCornerLockAndOpacity();
    }

    private void DrawCornerLockAndOpacity()
    {
        var locked = config.CornerScreenLocked;
        if (ImGui.Checkbox("Locked##cornerLock", ref locked)) { config.CornerScreenLocked = locked; save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Locked: it stays put and clicks pass through it to the game.\nUnlocked: drag it to move it, drag an edge to resize it.");
        ImGui.SameLine();
        var opacity = config.CornerScreenOpacity;
        ImGui.SetNextItemWidth(120);
        if (ImGui.SliderFloat("Opacity##cornerOpacity", ref opacity, 0.2f, 1f, "%.2f")) config.CornerScreenOpacity = opacity;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
    }
}
