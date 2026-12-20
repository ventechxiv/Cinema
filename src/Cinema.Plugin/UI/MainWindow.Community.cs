using Cinema.Shared.Community;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A101–A102: the Community tab. Part 1: "My rooms" (rooms joined with a room code, A102).
/// "My room" and "People" follow in Part 2.
/// </summary>
internal sealed partial class MainWindow
{
    private string? watchingRoomCode;        // the saved room being watched (for the host's name)
    private string? staleRoomCode;           // a saved room whose code was refused (403)
    private bool wasWatching;

    /// <summary>Once per frame: records the host's name for the watched saved room.</summary>
    private void UpdateCommunity()
    {
        var watching = live.IsWatching;
        if (watching && watchingRoomCode is { } code && live.WatchStatus?.Broadcaster is { } host
            && SavedRooms.SetHost(config.SavedRooms, code, host))
            save();
        if (wasWatching && !watching) watchingRoomCode = null; // left: a later invite join is another room
        wasWatching = watching;
    }

    private void DrawCommunity()
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "My rooms");
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Rooms you joined with a room code, kept on this PC.");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        if (config.SavedRooms.Count == 0)
        {
            ImGui.TextColored(Theme.Muted, "No rooms yet. Join a room code (Watch tab, or a code someone posts in chat) and it appears here.");
        }
        else
        {
            SavedRoom? forget = null;
            foreach (var room in config.SavedRooms.ToList())
            {
                ImGui.PushID(room.Code);
                DrawSavedRoom(room, ref forget);
                ImGui.PopID();
                ImGui.Separator();
            }
            if (forget is not null)
            {
                SavedRooms.Forget(config.SavedRooms, forget.Code);
                save();
            }
        }

        // Part 2: "My room" (access mode) and "People" (kick, ban).
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "My room");
        ImGui.TextColored(Theme.Muted, "Coming next: who can join your room, and letting people in.");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "People");
        ImGui.TextColored(Theme.Muted, "Coming next: managing who is in your room.");
    }

    private void DrawSavedRoom(SavedRoom room, ref SavedRoom? forget)
    {
        ImGui.TextUnformatted(SafeLabel(room.Room));
        if (room.Host.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.Muted, "· " + SafeLabel(room.Host));
        }
        ImGui.TextColored(Theme.Muted, $"Joined {room.LastJoinedUtc.ToLocalTime():g}");

        if (ImGui.SmallButton("Rejoin")) AcceptInvite(room.Code);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Joins with this room code, under your display name from Settings.");
        ImGui.SameLine();
        if (ImGui.SmallButton("Forget")) forget = room;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Removes the room from this list.");
    }
}
