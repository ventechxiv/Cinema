using System.Collections.Concurrent;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>A167: the host takes someone out of the room, or bans them; the ban list in Settings.</summary>
internal sealed partial class MainWindow
{
    private const string GuestPopup = "###CinemaGuest";
    private readonly ConcurrentQueue<GuestRemoved> guestResults = new(); // filled by the companion's reader thread
    private (string Id, string Name) guestMenu;
    private string? guestMessage;
    private bool guestMessageIsError;
    private long guestMessageAt;
    private bool bansSent;
    /// <summary>After a ban: why a new room code is worth making. Stays until answered or the broadcast ends.</summary>
    private string? newCodeAdvice;

    private string newCodeAdviceFor = ""; // the room code it is about

    /// <summary>A168: kept from the first join on, or a ban by this id would only last until the next start.</summary>
    private string GuestSecret()
    {
        if (GuestBans.IsHex(config.GuestSecret)) return config.GuestSecret;
        config.GuestSecret = GuestBans.NewSalt();
        save();
        return config.GuestSecret;
    }

    /// <summary>Once per frame: saves new bans and keeps the companion's list in step.</summary>
    private void UpdateGuests()
    {
        while (guestResults.TryDequeue(out var r))
        {
            var name = SafeLabel(r.Name);
            guestMessageIsError = r.Problem is not null;
            guestMessageAt = Environment.TickCount64;
            if (r is { Ban: true, Problem: { } still }) guestMessage = $"{name} is banned, but may still be in the room: {SafeLabel(still)}"; // saved by the first answer
            else if (r.Ban)
            {
                GuestBans.Save(config.BannedGuests, r.Name, r.BanKeys, DateTime.UtcNow);
                save();
                bansSent = false;
                guestMessage = $"{name} is banned. Undo it in Settings, under Banned people.";
                newCodeAdviceFor = config.LiveRoomPassword;
                newCodeAdvice = UsesCloud || !RoomCode.IsPassword(config.LiveRoomPassword) ? null
                    : (r.PassOnly ? $"KittyCast doesn't know {name}'s internet address (they used an invite, or joined before KittyCast restarted), so your room code can still let them in."
                        : $"{name} might still get back in with your room code, for example with a new internet address.")
                      + " A new code stops that. People already watching stay, but friends need the new code to join again.";
            }
            else guestMessage = r.Problem is { } problem ? $"Could not remove {name}: {SafeLabel(problem)}" : $"{name} was removed. They can join again.";
        }

        if (controller.State is CaptureState.Offline or CaptureState.Connecting) { bansSent = false; return; }
        if (!live.IsLive || newCodeAdviceFor != config.LiveRoomPassword) newCodeAdvice = null; // over, or a new code was made on Share
        if (!live.IsLive || Environment.TickCount64 - guestMessageAt > 30_000) guestMessage = null;
        if (bansSent) return;
        if (!GuestBans.IsHex(config.BanSalt))
        {
            if (config.BannedGuests.Count > 0) config.BannedGuests.Clear(); // their fingerprints can't match without the old salt
            config.BanSalt = GuestBans.NewSalt();
            save();
        }
        companion.Send(new RoomBans(config.BanSalt, GuestBans.KeysOf(config.BannedGuests)));
        bansSent = true;
    }

    /// <summary>The menu of the name that was clicked, and what came of the last choice.</summary>
    private void DrawGuestMenu(bool open)
    {
        if (open) ImGui.OpenPopup(GuestPopup);
        if (ImGui.BeginPopup(GuestPopup))
        {
            ImGui.TextColored(Theme.Accent, SafeLabel(guestMenu.Name));
            if (ImGui.Selectable("Remove from the room##guestRemove")) TakeOut(ban: false);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("They leave now, but can join again.");
            if (ImGui.Selectable("Ban##guestBan")) TakeOut(ban: true);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("They leave now and can't come back to your rooms.\nYou can undo it in Settings.");
            ImGui.EndPopup();
        }
        ImGui.PushTextWrapPos(0);
        if (guestMessage is not null) ImGui.TextColored(guestMessageIsError ? Theme.Warn : Theme.Muted, guestMessage);
        if (newCodeAdvice is not null) ImGui.TextColored(Theme.Warn, newCodeAdvice);
        ImGui.PopTextWrapPos();
        if (newCodeAdvice is null) return;
        if (Theme.SmallButton("New room code##banNewCode"))
        {
            NewRoomCode();
            (newCodeAdvice, guestMessageIsError, guestMessageAt) = (null, false, Environment.TickCount64);
            guestMessage = "New room code made: the old one no longer works. Copy it on Share and send it to your friends.";
        }
        ImGui.SameLine();
        if (Theme.SmallButton("Keep this code##banKeepCode")) newCodeAdvice = null;
    }

    private void TakeOut(bool ban)
    {
        guestMessageIsError = !live.RemoveGuest(guestMenu.Id, guestMenu.Name, ban);
        guestMessageAt = Environment.TickCount64;
        guestMessage = guestMessageIsError ? "You are not live any more." : null;
    }

    private void DrawBans()
    {
        ImGui.TextColored(Theme.Accent, "Banned people");
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "They can't join your rooms. Others with the same internet address (a housemate, or someone on the same VPN server) are kept out too: "
            + "press Unban if that stops a friend. Someone who gets a new address might still get in with your room code, so make a new one on Share to be sure.");
        ImGui.PopTextWrapPos();
        for (var i = 0; i < config.BannedGuests.Count; i++)
        {
            var b = config.BannedGuests[i];
            ImGui.PushID(i);
            var undo = Theme.SmallButton("Unban");
            ImGui.PopID();
            ImGui.SameLine();
            ImGui.TextUnformatted($"{SafeLabel(b.Name)} ({b.BannedUtc.ToLocalTime():d})");
            if (!undo) continue;
            config.BannedGuests.RemoveAt(i);
            save();
            bansSent = false;
            break;
        }
    }
}
