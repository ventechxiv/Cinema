using Dalamud.Interface;
using System.Numerics;
using Cinema.Plugin.Community;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Community;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A116: Home. What you are watching, joining with a pasted code, and "My rooms": saved rooms (A102) with a
/// live-now dot from the host's status endpoint (A104), per-room notifications (A105), and your own room pinned
/// on top while you host.
/// </summary>
internal sealed partial class MainWindow
{
    private bool savedRoomsChanged = true;   // tell the poller on the next frame
    private string? watchingKey;             // the saved room being watched (for the host's name)
    private string? staleRoomKey;            // a saved room whose code was refused (403)
    private bool wasWatching;
    private long expiryCheckedAt = long.MinValue / 2;

    private string joinText = "";
    private PastedCode? joinParsed;
    private string? joinProblem;
    private bool focusJoin;
    private string? savedMessage;            // what "Save for later" did

    private PastedCode? pendingJoin;         // accepted; joined once the companion is ready
    private long pendingJoinSince;

    /// <summary>Set by the plugin: asks saved rooms whether they are live (A104).</summary>
    internal LiveNowPoller? Poller { get; set; }

    /// <summary>
    /// A116: the single remembered invite of older versions moves to "My rooms". A room code that was pasted but
    /// never joined only goes back into the paste box: saving it would start asking its host whether it is live.
    /// </summary>
    private void MigrateWatchInvite()
    {
        if (config.WatchInvite.Length == 0) return;
        if (PastedCode.TryParse(config.WatchInvite, DateTimeOffset.UtcNow, out var old, out _))
        {
            if (old!.Invite is not null) SavedRooms.SaveForLater(config.SavedRooms, old.Code, DateTime.UtcNow);
            else if (SavedRooms.Find(config.SavedRooms, old.Key) is null) SetJoinText(old.Code);
        }
        config.WatchInvite = "";
        save();
    }

    /// <summary>Once per frame: removes expired invites, keeps the poller's list current, records the watched room's host.</summary>
    private void UpdateCommunity()
    {
        if (Environment.TickCount64 - expiryCheckedAt > 5000)
        {
            expiryCheckedAt = Environment.TickCount64;
            if (SavedRooms.RemoveExpired(config.SavedRooms, DateTime.UtcNow)) save();
        }
        if (savedRoomsChanged && Poller is { } poller)
        {
            poller.SetRooms(config.SavedRooms);
            savedRoomsChanged = false;
        }
        var watching = live.IsWatching;
        endedRoom.Update(watching ? watchingKey ?? live.WatchRoom : null, live.WatchStatus?.Broadcaster is not null, DateTime.UtcNow); // A160
        if (watching && live.WatchStatus?.Broadcaster is { } host && SavedRooms.SetHost(config.SavedRooms, watchingKey, host)) save();
        // A167: taken out by the host counts as leaving, so Auto-join doesn't walk straight back in.
        if (live.TakeRemovedByHost() && watchingKey is { } removedFrom) autoJoinGate.Left(removedFrom, DateTime.UtcNow);
        if (wasWatching && !watching) watchingKey = null; // left: the next join may be another room
        wasWatching = watching;
    }

    /// <summary>A105: the saved room for a poller key, if notifications are on for it.</summary>
    internal SavedRoom? NotifyRoom(string key) =>
        config.NotifyRoomsLive ? config.SavedRooms.FirstOrDefault(r => r.Notify && SavedRooms.KeyOf(r) == key) : null;

    /// <summary>A saved room's code stopped working, so an invite to the same room may take its place.</summary>
    private bool RoomCodeDead(string key) => staleRoomKey == key || Poller?.StateOf(key).State == LiveNowState.OldCode;

    private bool CanJoinNow => !live.IsWatching && roomJoinTask is null && pendingJoin is null;

    // ---------------- Joining ----------------

    /// <summary>
    /// Joins a room code or an invite: from the box on Home, a saved room, a chat prompt (A74, A81) or a
    /// notification (A105). A room code asks the host for a pass first; an invite already holds one.
    /// </summary>
    public void AcceptInvite(string code) => AcceptInvite(code, trust: false);

    private readonly AutoJoinGate autoJoinGate = new();
    private readonly EndedRoom endedRoom = new(); // A160
    private bool switchingRooms; // A159: the pass being asked for replaces the room being watched
    private string? trustOnJoin; // A158: "Join this room by itself next time" was ticked for this code; kept once the host lets us in

    /// <summary>A158: whether the Join prompt offers "Join this room by itself next time".</summary>
    public bool OffersTrust => config.AutoJoinTrustedRooms;

    /// <summary>A158: joins a trusted room (its code was posted in chat, or it went live). False = don't; chat then asks as usual.</summary>
    /// <param name="switchRooms">A159: leave the room being watched for this one, once its host has let us in.</param>
    public bool TryAutoJoin(string code, RoomCodeInfo info, bool switchRooms = false)
    {
        if (!config.AutoJoinTrustedRooms || !SavedRooms.IsTrusted(config.SavedRooms, code)) return false;
        if (live.IsLive || (live.IsWatching && !switchRooms) || controller.IsActive || audioOnly.IsActive || AutoRun.IsWaiting
            || roomJoinTask is not null || pendingJoin is not null) return false;
        var key = SavedRooms.KeyOf(info);
        if (!autoJoinGate.TryTake(key, DateTime.UtcNow)) return false;
        AcceptInvite(code, trust: false, byItself: true);
        switchingRooms = switchRooms && roomJoinTask is not null;
        return true;
    }

    /// <summary>A158: a saved room went live (the status check noticed). Remembered only if the player trusts it.</summary>
    internal void RoomWentLive(string key)
    {
        if (config.AutoJoinTrustedRooms && SavedRooms.Find(config.SavedRooms, key) is { AutoJoin: true }) autoJoinGate.WentLive(key);
    }

    /// <summary>A158: joins a trusted room that went live, once the player is out of combat or the duty and if it is still live. Null = nothing joined.</summary>
    internal SavedRoom? JoinRoomThatWentLive(bool busy)
    {
        if (roomJoinTask is not null || pendingJoin is not null) return null; // finish that join first; these rooms wait
        var ready = autoJoinGate.TakeReady(busy);
        if (ready.Count == 0) return null;
        var now = DateTime.UtcNow;
        var stillLive = ready.Where(k => k != watchingKey && !autoJoinGate.IsQuiet(k, now) && Poller?.StateOf(k).State == LiveNowState.Live)
            .Select(k => SavedRooms.Find(config.SavedRooms, k)).OfType<SavedRoom>();
        var room = SavedRooms.PickWentLive(stillLive, live.IsWatching && !endedRoom.IsOver(now), SavedRooms.Find(config.SavedRooms, watchingKey));
        return room is not null && RoomCode.TryParse(room.Code, out var info, out _) && TryAutoJoin(room.Code, info!, live.IsWatching) ? room : null;
    }

    /// <summary>The player leaves the room they are watching.</summary>
    private void LeaveRoom()
    {
        if (watchingKey is { } key) autoJoinGate.Left(key, DateTime.UtcNow);
        live.StopWatch();
    }

    /// <param name="trust">A158: also join this room by itself from now on, once this join worked.</param>
    /// <param name="byItself">Nobody pressed Join (A158): an open window stays on the page it shows.</param>
    public void AcceptInvite(string code, bool trust, bool byItself = false)
    {
        trustOnJoin = trust ? code : null;
        switchingRooms = false;
        savedMessage = null;
        staleRoomKey = null;
        if (PastedCode.TryParse(code, DateTimeOffset.UtcNow, out var pasted, out var problem))
        {
            // Not saved yet: keep it in the box, so Join can be pressed again if this fails.
            if (SavedRooms.Find(config.SavedRooms, pasted!.Key) is null) SetJoinText(pasted.Code);
            // A78: KittyCast may have been closed, so its companion may not be running yet: join once it is.
            pendingJoin = pasted;
            pendingJoinSince = Environment.TickCount64;
            watchMessage = "Joining…";
        }
        else watchMessage = problem;
        if (!byItself || !IsOpen) Show(MainView.Home);
        IsOpen = true; // starts the companion when the window opens
        if (controller.State == CaptureState.Offline) startCompanion(); // window already open, companion not running
        TryPendingJoin();
    }

    /// <summary>A78: joins an accepted code as soon as the companion is ready (gives up after 30 s).</summary>
    private void TryPendingJoin()
    {
        if (pendingJoin is not { } join) return;
        if (controller.State is CaptureState.Offline or CaptureState.Connecting)
        {
            if (Environment.TickCount64 - pendingJoinSince < 30000) return;
            pendingJoin = null;
            watchMessage = $"KittyCast's capture companion did not start, so the {(join.Invite is null ? "room" : "invite")} was not joined. Press Join below to try again.";
            return;
        }
        pendingJoin = null;
        if (join.RoomCode is { } info)
        {
            StartRoomJoin(info);
            return;
        }
        var invite = join.Invite!;
        var result = live.RequestWatch(invite.ServerUrl, invite.Token, invite.Room, AudioResolver.ClampVolume(config.WatchVolume), config.WatchMuted);
        watchMessage = Describe(result);
        if (result == WatchResult.Sent) RememberJoined(join.Code, join.Key);
    }

    /// <summary>A102, A116: a join went ahead: keep the room under "My rooms" (an invite until it expires).</summary>
    private void RememberJoined(string code, string key)
    {
        try { SavedRooms.Remember(config.SavedRooms, code, DateTime.UtcNow, roomCodeDead: RoomCodeDead(key)); }
        catch (ArgumentException) { return; } // the invite expired this very moment
        if (trustOnJoin is { } trusted) SavedRooms.Trust(config.SavedRooms, trusted); // only if it is this very code
        trustOnJoin = null;
        save();
        savedRoomsChanged = true;
        staleRoomKey = null;
        watchingKey = key;
        if (joinParsed?.Key == key) SetJoinText("");
    }

    private void SetJoinText(string text)
    {
        joinText = text;
        joinParsed = null;
        joinProblem = null;
        if (text.Trim().Length > 0) PastedCode.TryParse(text, DateTimeOffset.UtcNow, out joinParsed, out joinProblem);
    }

    private void SaveForLater(PastedCode pasted)
    {
        watchMessage = null;
        if (IsOwnRoomCode(pasted.Code))
        {
            savedMessage = "That is your own room: it is shown under My rooms while you are live.";
            return;
        }
        try
        {
            var result = SavedRooms.SaveForLater(config.SavedRooms, pasted.Code, DateTime.UtcNow, RoomCodeDead(pasted.Key));
            savedMessage = result.AlreadySaved ? $"\"{SafeLabel(pasted.Room)}\" is already under My rooms."
                : $"Saved \"{SafeLabel(pasted.Room)}\" under My rooms."
                  + (result.Dropped is { } gone ? $" The list holds {SavedRooms.Max} rooms, so the oldest (\"{SafeLabel(gone.Room)}\") was removed." : "");
            save();
            savedRoomsChanged = true;
            SetJoinText("");
        }
        catch (ArgumentException e) { savedMessage = e.Message; }
    }

    // ---------------- Home ----------------

    private void DrawHome()
    {
        if (live.IsWatching) Card("watching", DrawNowWatching);
        if (controller.IsActive || audioOnly.IsActive || live.IsLive || controller.IsStopping || audioOnly.IsStopping) Card("sharing", DrawSharingNow);
        PictureCard("welcome", Cat.CalicoUsher, "Welcome back!", "Watch together with friends, or share what's on your screen.");
        if (controller.State is CaptureState.Offline or CaptureState.Connecting) Card("companion", DrawCompanionOffline);

        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2;
        if (Theme.MainButton("Watch with friends", half)) focusJoin = true;
        ImGui.SameLine();
        if (Theme.BigButton("Share my screen", half)) { shareSoundOnly = false; Show(MainView.Share); }

        if (focusJoin) ImGui.SetScrollHereY(0.2f);
        Card("join", DrawJoin);
        Card("rooms", DrawMyRooms);
    }

    /// <summary>What this player is sharing right now, with Stop and who is here (A80, A91).</summary>
    private void DrawSharingNow()
    {
        if (controller.IsActive || audioOnly.IsActive)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.Live, controller.IsActive
                ? "You are capturing: " + SafeLabel(controller.ActiveSource?.Name ?? "?")
                : "You are capturing audio: " + SafeLabel(audioOnly.SourceLabel ?? "?"));
            ImGui.PopTextWrapPos();
            if (Theme.StopButton("Stop capture")) stopCapture();
        }
        else if (controller.IsStopping || audioOnly.IsStopping) ImGui.TextColored(Theme.Warn, "Stopping the capture…"); // A134
        if (live.IsLive && live.BroadcastStatus is { State: LiveState.Live } status)
            DrawPeople($"In your room \"{SafeLabel(live.BroadcastRoom ?? "")}\"", status.ViewerNames ?? [], status.Viewers, liveName, hostIsYou: true, status.ViewerIds);
    }

    private void DrawNowWatching()
    {
        ImGui.TextColored(Theme.Accent, "Now watching");
        DrawWatchPicture();

        var status = live.WatchStatus;
        var room = SafeLabel(live.WatchRoom ?? "");
        var text = live.WatchState switch
        {
            LiveState.Live when LiveText.Listening(status, room) is { } listening => "♪ " + listening + (status?.Broadcaster is { } dj ? $" (from {SafeLabel(dj)})" : ""),
            LiveState.Live when status?.Broadcaster is { } b => $"Watching {SafeLabel(b)} in room \"{room}\"",
            LiveState.Live => $"In room \"{room}\": waiting for a broadcast…",
            LiveState.Reconnecting => "Connection lost; reconnecting…",
            _ => "Connecting to the server…",
        };
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(live.WatchState == LiveState.Live ? Theme.Good : Theme.Warn, text);
        if (status?.Detail is { } detail && status.Broadcaster is not null) ImGui.TextColored(Theme.Warn, SafeLabel(detail));
        // A65: watching an empty room while broadcasting in another one looks like a broken broadcast.
        if (live.IsLive && live.BroadcastRoom is { } mine && status?.Broadcaster is null && !string.Equals(mine, live.WatchRoom, StringComparison.Ordinal))
            ImGui.TextColored(Theme.Warn, $"You are broadcasting in room \"{SafeLabel(mine)}\", but this is room \"{room}\". Leave it and join your own room's code to watch yourself.");
        ImGui.PopTextWrapPos();
        if (status is not null && (status.ViewerNames is { Count: > 0 } || status.Broadcaster is not null)) // A80, A91: the host first
            DrawPeople("In the room", status.ViewerNames ?? [], status.ViewerNames?.Count ?? 0, status.Broadcaster);

        var volume = config.WatchVolume;
        var muted = config.WatchMuted;
        DrawVolumeRow("watch", volume, muted, v => config.WatchVolume = v, m => config.WatchMuted = m, null);
        if (volume != config.WatchVolume || muted != config.WatchMuted)
        {
            live.SetWatchVolume(config.WatchVolume, config.WatchMuted); // saved when the slider is let go (A154)
        }
        if (status is { HasAudio: false, Broadcaster: not null }) ImGui.TextColored(Theme.Muted, "This broadcast has no sound.");
        else if (status is { HasAudio: true, Broadcaster: not null, AudioKbps: > 0 } && (config.ShowAdvanced || status.AudioConcealedPercent >= 2))
            ImGui.TextColored(status.AudioConcealedPercent >= 2 ? Theme.Warn : Theme.Muted, LiveText.AudioHealth(status.AudioKbps, status.AudioConcealedPercent));

        DrawCornerScreenOptions(); // A90
        if (Theme.BigButton("Leave")) LeaveRoom();
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "While you watch, your world screens show this broadcast instead of your own preview.");
        ImGui.PopTextWrapPos();
    }

    private void DrawJoin()
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Accent, "Got a room code from a friend? Paste it here");
        ImGui.PopTextWrapPos();

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ButtonWidth("Paste") - ImGui.GetStyle().ItemSpacing.X);
        if (focusJoin)
        {
            ImGui.SetKeyboardFocusHere();
            focusJoin = false;
        }
        var text = joinText;
        if (ImGui.InputTextWithHint("##joinCode", "room code or invite", ref text, InviteCode.MaxLength))
        {
            SetJoinText(text);
            savedMessage = null;
        }
        ImGui.SameLine();
        if (Theme.Button("Paste##joinPaste"))
        {
            SetJoinText((ImGui.GetClipboardText() ?? "").Trim());
            savedMessage = null;
            if (joinText.Length == 0) joinProblem = "The clipboard is empty.";
        }

        ImGui.PushTextWrapPos(0);
        if (joinParsed is { } p)
        {
            var host = LiveText.ServerLabel(p.ServerUrl, "the host's own PC"); // A140
            ImGui.TextColored(Theme.Good, $"{(p.Invite is null ? "Room code" : "Invite")}: room \"{SafeLabel(p.Room)}\" on {SafeLabel(host)}");
            ImGui.TextColored(Theme.Muted, p.Invite is { } invite
                ? $"You appear as \"{SafeLabel(invite.GuestName)}\". Valid until {invite.Expires.ToLocalTime():g}."
                : $"You appear as \"{SafeLabel(DisplayName)}\" (you can change your name in Settings).");
        }
        else if (joinProblem is not null) ImGui.TextColored(Theme.Warn, joinProblem);
        ImGui.PopTextWrapPos();

        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2;
        ImGui.BeginDisabled(joinParsed is null || !CanJoinNow);
        if (Theme.MainButton(roomJoinTask is not null ? "Asking the host…##joinGo" : "Join##joinGo", half)) AcceptInvite(joinText);
        ImGui.EndDisabled();
        if (live.IsWatching && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Leave the room you are watching first.");
        ImGui.SameLine();
        ImGui.BeginDisabled(joinParsed is null);
        if (Theme.BigButton("Save for later##joinSave", half) && joinParsed is { } keep) SaveForLater(keep);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Adds it to My rooms without joining. For a room code, KittyCast then asks its host about once a minute\nwhether the room is live (their server sees your IP address) until you forget it.");

        ImGui.PushTextWrapPos(0);
        if (savedMessage is not null) ImGui.TextColored(Theme.Info, savedMessage);
        DrawWatchFooter(invited: joinParsed?.Invite is not null); // A83: room codes use the Settings name
        ImGui.PopTextWrapPos();
    }

    // ---------------- My rooms ----------------

    private OwnRoom? OwnRoomNow()
    {
        if (!live.IsLive || live.BroadcastRoom is not { } room) return null;
        var code = room == config.LiveRoom ? CurrentRoomCode(out _) : null;
        return new OwnRoom(room, code, live.BroadcastStatus?.Viewers ?? 0, SavedRooms.KeyOf(InviteServerUrl, room));
    }

    private void DrawMyRooms()
    {
        ImGui.TextColored(Theme.Accent, "My rooms");
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Rooms you joined or saved. For room codes, KittyCast asks each host about once a minute whether the room is live "
            + "(their server then sees your IP address). Forget a room to stop that.");
        ImGui.PopTextWrapPos();

        SavedRoom? forget = null;
        var rows = SavedRooms.Rows(config.SavedRooms, OwnRoomNow());
        foreach (var row in rows)
        {
            ImGui.Separator();
            if (row.Own is { } own) { DrawOwnRoom(own); continue; }
            ImGui.PushID(row.Saved!.Code);
            DrawSavedRoom(row.Saved, ref forget);
            ImGui.PopID();
        }
        if (rows.Count == 0) ImGui.TextColored(Theme.Muted, "No rooms yet: paste a room code from a friend.");
        if (forget is not null)
        {
            SavedRooms.Forget(config.SavedRooms, SavedRooms.KeyOf(forget));
            save();
            savedRoomsChanged = true;
        }
    }

    private void DrawOwnRoom(OwnRoom own)
    {
        Dot(Theme.Good);
        ImGui.TextUnformatted("Your room: " + SafeLabel(own.Room));
        ImGui.TextColored(live.BroadcastState == LiveState.Live ? Theme.Good : Theme.Warn,
            live.BroadcastState == LiveState.Live ? $"Live now · {own.Viewers} watching" : "Connecting…");
        ImGui.BeginDisabled(own.Code is null);
        if (Theme.SmallButton("Copy code##ownRoom")) CopyRoomCode(own.Code!);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(UsesCloud ? "Your online server has no room codes. Send invites: they are under Share." : own.Code is null ? "No room code yet: make one under Share, below the Stop broadcast button." : "Anyone with this code can watch your room.");
        DrawHomeIpLine(); // A130
        if (roomCodeMessage is not null) ImGui.TextWrapped(roomCodeMessage);
    }

    private void DrawSavedRoom(SavedRoom room, ref SavedRoom? forget)
    {
        var key = SavedRooms.KeyOf(room) ?? "";
        var status = Poller?.StateOf(key) ?? default;
        var (color, label) = room.IsInvite()
            ? (Theme.Info, $"Invite · valid until {room.ExpiresUtc!.Value.ToLocalTime():g}")
            : status.State switch
            {
                LiveNowState.Live => (Theme.Good, $"Live now · {status.Viewers} watching"),
                LiveNowState.Offline => (Theme.Muted, "Offline"),
                LiveNowState.Unreachable => (Theme.Warn, Poller?.SecondsUntilNext(key) is { } s ? $"Can't reach · trying again in {Math.Max(1, (s + 59) / 60)} min" : "Can't reach"),
                LiveNowState.TooOld => (Theme.Muted, "Host's KittyCast is too old for live status"),
                LiveNowState.OldCode => (Theme.Warn, "This code no longer works (the host made a new one)"),
                _ => (Theme.Muted, "Checking…"),
            };
        Dot(color);
        if (!room.IsInvite() && config.AutoJoinTrustedRooms) // A159
        {
            if (Theme.IconButton("star", FontAwesomeIcon.Star, ImGui.GetTextLineHeight() * 1.3f, room.Favorite ? Theme.Warn : null))
            {
                room.Favorite = !room.Favorite;
                if (room.Favorite) room.AutoJoin = true;
                save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(room.Favorite
                    ? "Starred: when this room goes live you join it first, even if you're watching a room without a star."
                      + (room.AutoJoin ? "" : "\nAuto-join is off for this room, so the star does nothing now.")
                    : "Star this room: it wins over your other rooms when it goes live, even if you're watching one of them.\nAlso turns on Auto-join for it.");
            ImGui.SameLine();
        }
        ImGui.TextUnformatted(SafeLabel(room.Room));
        if (room.Host.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.Muted, "· " + SafeLabel(room.Host));
        }
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(color, label);
        ImGui.TextColored(Theme.Muted, room.LastJoinedUtc == default ? "Saved for later, not joined yet" : $"Joined {room.LastJoinedUtc.ToLocalTime():g}");
        ImGui.PopTextWrapPos();

        ImGui.BeginDisabled(!CanJoinNow);
        if (Theme.SmallButton("Join")) AcceptInvite(room.Code);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(live.IsWatching ? "Leave the room you are watching first."
                : room.IsInvite() ? "Joins with this invite, under the name in it." : "Joins with this room code, under your name (change it in Settings).");
        if (!room.IsInvite())
        {
            ImGui.SameLine();
            if (Theme.SmallButton(room.Notify ? "Notify: on##notify" : "Notify: off##notify"))
            {
                room.Notify = !room.Notify;
                save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Shows a notification when this room goes live (not during combat or duties; at most once every 30 minutes)."
                    + (config.NotifyRoomsLive ? "" : "\nNotifications are switched off in Settings."));
            if (config.AutoJoinTrustedRooms || room.AutoJoin) // A158
            {
                ImGui.SameLine();
                if (Theme.SmallButton(room.AutoJoin ? "Auto-join: on##autoJoin" : "Auto-join: off##autoJoin"))
                {
                    room.AutoJoin = !room.AutoJoin;
                    save();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Joins this room without asking when it goes live, or when its code is posted in chat."
                        + (config.AutoJoinTrustedRooms ? "" : "\nJoining trusted rooms by themselves is switched off in Settings."));
            }
        }
        ImGui.SameLine();
        if (Theme.SmallButton("Forget")) forget = room;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(room.IsInvite() ? "Removes the invite from this list." : "Removes the room from this list and stops asking its host whether it is live.");
    }

    private static void Dot(Vector4 colour)
    {
        var p = ImGui.GetCursorScreenPos();
        var h = ImGui.GetTextLineHeight();
        ImGui.GetWindowDrawList().AddCircleFilled(new Vector2(p.X + h * 0.4f, p.Y + h * 0.5f), h * 0.3f, ImGui.GetColorU32(colour));
        ImGui.Dummy(new Vector2(h, h));
        ImGui.SameLine();
    }
}
