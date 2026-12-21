using System.Numerics;
using Cinema.Plugin.Community;
using Cinema.Shared.Community;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A101–A105: the Community tab. Part 1: "My rooms" (rooms joined with a room code, A102) with a live-now
/// dot from the host's status endpoint (A104) and per-room notifications (A105). "My room" and "People"
/// follow in Part 2.
/// </summary>
internal sealed partial class MainWindow
{
    private bool savedRoomsChanged = true;   // tell the poller on the next frame
    private string? watchingRoomCode;        // the saved room being watched (for the host's name)
    private string? staleRoomCode;           // a saved room whose code was refused (403)
    private bool wasWatching;

    /// <summary>Set by the plugin: asks saved rooms whether they are live (A104).</summary>
    internal LiveNowPoller? Poller { get; set; }

    /// <summary>Once per frame: keeps the poller's list current and records the host's name for the watched room.</summary>
    private void UpdateCommunity()
    {
        if (savedRoomsChanged && Poller is { } poller)
        {
            poller.SetRooms(config.SavedRooms);
            savedRoomsChanged = false;
        }
        var watching = live.IsWatching;
        if (watching && watchingRoomCode is { } code && live.WatchStatus?.Broadcaster is { } host
            && SavedRooms.SetHost(config.SavedRooms, SavedRooms.KeyOf(code), host))
            save();
        if (wasWatching && !watching) watchingRoomCode = null; // left: a later invite join is another room
        wasWatching = watching;
    }

    /// <summary>A105: the saved room for a poller key, if it still wants notifications.</summary>
    internal SavedRoom? NotifyRoom(string key) =>
        config.SavedRooms.FirstOrDefault(r => r.Notify && SavedRooms.KeyOf(r.Code) == key);

    private void DrawCommunity()
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "My rooms");
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Rooms you joined with a room code. KittyCast asks each host about once a minute whether the room is live "
            + "(their server then sees your IP address). Forget a room to stop that.");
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
                SavedRooms.Forget(config.SavedRooms, SavedRooms.KeyOf(forget));
                save();
                savedRoomsChanged = true;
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
        var key = SavedRooms.KeyOf(room.Code) ?? "";
        var status = Poller?.StateOf(key) ?? default;
        var (color, label) = status.State switch
        {
            LiveNowState.Live => (Theme.Good, $"Live now · {status.Viewers} watching"),
            LiveNowState.Offline => (Theme.Muted, "Offline"),
            LiveNowState.Unreachable => (Theme.Warn, Poller?.SecondsUntilNext(key) is { } s ? $"Can't reach · trying again in {Math.Max(1, (s + 59) / 60)} min" : "Can't reach"),
            LiveNowState.TooOld => (Theme.Muted, "Host's KittyCast is too old for live status"),
            LiveNowState.OldCode => (Theme.Warn, "This code no longer works (the host made a new one)"),
            _ => (Theme.Muted, "Checking…"),
        };
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var h = ImGui.GetTextLineHeight();
        dl.AddCircleFilled(new Vector2(p.X + h * 0.4f, p.Y + h * 0.5f), h * 0.3f, ImGui.GetColorU32(color));
        ImGui.Dummy(new Vector2(h, h));
        ImGui.SameLine();
        ImGui.TextUnformatted(SafeLabel(room.Room));
        if (room.Host.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.Muted, "· " + SafeLabel(room.Host));
        }
        ImGui.TextColored(color, label);
        ImGui.SameLine();
        ImGui.TextColored(Theme.Muted, $"· joined {room.LastJoinedUtc.ToLocalTime():g}");

        if (ImGui.SmallButton("Rejoin")) AcceptInvite(room.Code);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Joins with this room code, under your display name from Settings.");
        ImGui.SameLine();
        if (ImGui.SmallButton(room.Notify ? "Notify: on" : "Notify: off"))
        {
            room.Notify = !room.Notify;
            save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Shows a notification when this room goes live (not during combat or duties; at most once every 30 minutes).");
        ImGui.SameLine();
        if (ImGui.SmallButton("Forget")) forget = room;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Removes the room from this list and stops asking its host whether it is live.");
    }
}
