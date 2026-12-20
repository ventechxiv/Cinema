using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A101: the Community tab. Part 1 adds "My rooms" (A102); "My room" and "People" follow in Part 2.
/// </summary>
internal sealed partial class MainWindow
{
    private void DrawCommunity()
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "My rooms");
        ImGui.TextColored(Theme.Muted, "Coming next: rooms you joined with a room code.");

        // Part 2: "My room" (access mode) and "People" (kick, ban).
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "My room");
        ImGui.TextColored(Theme.Muted, "Coming next: who can join your room, and letting people in.");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "People");
        ImGui.TextColored(Theme.Muted, "Coming next: managing who is in your room.");
    }
}
