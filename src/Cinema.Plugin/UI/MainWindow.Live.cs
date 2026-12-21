using System.Numerics;
using Cinema.Plugin.Rendering;
using Cinema.Shared.Audio;
using Cinema.Shared.Broadcast;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>Going live (Broadcast tab), the Watch tab and the streaming-server settings (Phase 4).</summary>
internal sealed partial class MainWindow
{
    private const string GoLivePopup = "Go live?###CinemaGoLive";
    private const string DefaultDisplayName = "KittyCast user";

    private bool goLiveChecked;
    private bool openGoLive;
    /// <summary>A110: the Go live dialog is for the audio-only session (Radio tab), not the screen capture.</summary>
    private bool goLiveAudioOnly;
    private string? liveMessage;
    private string? watchMessage;
    private bool showSecret;
    private string inviteGuest = "";
    private string? inviteMessage;
    private bool inviteMessageIsError;
    private string? serverMessage;

    private static readonly (string Label, double Hours)[] InviteLifetimes = [("6 hours", 6), ("1 day", 24), ("7 days", 168)];

    private string DisplayName => LiveText.IsDisplayName(config.LiveDisplayName) ? config.LiveDisplayName : DefaultDisplayName;

    /// <summary>The address put into invites: the public one if set, otherwise the one this PC uses.</summary>
    private string InviteServerUrl => config.LiveEasyHost
        ? hosting.PublicUrl ?? config.LiveEasyHostUrl // A76: this PC's public address (the last one, before going live)
        : config.LiveInviteUrl.Trim().Length > 0 ? config.LiveInviteUrl.Trim() : config.LiveServerUrl;

    /// <summary>Folder where tools/hosting/Install-CinemaServer.ps1 keeps this PC's server keys and name.</summary>
    private static string LocalServerFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CinemaServer");

    /// <summary>
    /// Fills in the server set up on this PC by the hosting scripts: this PC connects over loopback, guests
    /// get the public wss:// name in their invites. The keys are read from that private folder.
    /// </summary>
    private sealed record LocalServer(string Key, string Secret, string Domain);

    // This PC's server files, re-read at most every few seconds (ServerReady runs every frame) and always
    // right before a token is signed, so a reinstalled server's new keys are picked up without a button.
    private LocalServer? localServer;
    private string? localServerProblem;
    private long? localServerReadAt; // null = never read (a long.MinValue start overflowed the age check and never read; A59)

    private LocalServer? ReadLocalServer(bool fresh, out string? problem)
    {
        if (fresh || localServerReadAt is not { } readAt || Environment.TickCount64 - readAt > 5000)
        {
            localServerReadAt = Environment.TickCount64;
            localServer = null;
            localServerProblem = null;
            try
            {
                var keysFile = Path.Combine(LocalServerFolder, "livekit-keys.yaml");
                var domainFile = Path.Combine(LocalServerFolder, "duckdns-domain.txt");
                // File.Exists also says "no" when the file is there but can't be opened, so the folder state is reported precisely.
                if (!Directory.Exists(LocalServerFolder))
                    localServerProblem = $"No KittyCast server is set up on this PC: {LocalServerFolder} was not found (see SELF_HOSTING.md).";
                else if (!File.Exists(keysFile) || !File.Exists(domainFile))
                {
                    string[] names;
                    try { names = Directory.GetFiles(LocalServerFolder).Select(Path.GetFileName).OfType<string>().ToArray(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { names = [$"(can't list: {e.GetType().Name})"]; }
                    localServerProblem = $"{LocalServerFolder} has no {(File.Exists(keysFile) ? "duckdns-domain.txt" : "livekit-keys.yaml")} that KittyCast can open. "
                        + $"It holds: {(names.Length == 0 ? "nothing" : string.Join(", ", names))}.";
                }
                else
                {
                    var line = File.ReadLines(keysFile).FirstOrDefault(l => l.Contains(':')) ?? "";
                    var colon = line.IndexOf(':');
                    var key = colon > 0 ? line[..colon].Trim() : "";
                    var secret = colon > 0 ? line[(colon + 1)..].Trim() : "";
                    var domain = File.ReadAllText(domainFile).Trim();
                    if (key.Length == 0 || secret.Length < 32 || domain.Length is 0 or > 63
                        || !domain.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
                        localServerProblem = "The server files on this PC look damaged; run Install-CinemaServer.ps1 again.";
                    else localServer = new LocalServer(key, secret, domain);
                }
            }
            catch (IOException e) { localServerProblem = "Could not read this PC's server files: " + e.Message; }
            catch (UnauthorizedAccessException e) { localServerProblem = "Could not read this PC's server files: " + e.Message; }
        }
        problem = localServerProblem;
        return localServer;
    }

    private string? UseThisPcServer()
    {
        var server = ReadLocalServer(fresh: true, out var problem);
        if (server is null) return problem;
        config.LiveUseThisPc = true;
        config.LiveServerUrl = "ws://127.0.0.1:7880";
        config.LiveInviteUrl = $"wss://{server.Domain}.duckdns.org";
        // No copy of the keys in the settings file: they are read from the server's folder when needed.
        config.ClearOwnServerKeys();
        save();
        return null;
    }

    /// <summary>A92: own-server settings are stored (address, keys, invite address or "this PC's server").</summary>
    private bool HasOwnServerSettings => config.LiveServerUrl.Length > 0 || config.LiveApiKey.Length > 0
        || config.LiveApiSecret.Length > 0 || config.LiveInviteUrl.Length > 0 || config.LiveUseThisPc || config.OwnServerKeysUnreadable();

    /// <summary>A92: clears everything entered for your own server in one go (Host from this PC is untouched).</summary>
    private void DrawForgetOwnServer()
    {
        if (!HasOwnServerSettings) return;
        if (ImGui.SmallButton("Forget my own server##liveForget"))
        {
            config.LiveServerUrl = "";
            config.ClearOwnServerKeys();
            config.LiveInviteUrl = "";
            config.LiveUseThisPc = false;
            save();
            serverMessage = "Your own server's address and keys are cleared.";
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Clears the server address, keys and invite address entered here. Host from this PC is not affected.");
        if (config.LiveEasyHost && serverMessage is not null) ImGui.TextColored(Theme.Muted, serverMessage);
    }

    /// <summary>The keys to sign with: this PC's server's (read from its folder) or the ones entered in Settings.</summary>
    private bool TryGetKeys(bool fresh, out string key, out string secret, out string? problem)
    {
        if (config.LiveEasyHost)
        {
            var keys = ReadHostKeys(fresh);
            (key, secret) = keys ?? ("", "");
            problem = keys is null ? "Hosting from this PC is not set up yet (Settings tab)." : null;
            if (keys is not null && hosting.Status is { FirewallReady: false }) problem = "Hosting from this PC: allow it through the firewall first (Settings tab).";
            if (problem is not null) return false;
            return keys is not null;
        }
        if (config.LiveUseThisPc)
        {
            var server = ReadLocalServer(fresh, out problem);
            (key, secret) = server is null ? ("", "") : (server.Key, server.Secret);
            if (server is null) problem ??= "Could not read this PC's KittyCast server keys (Settings tab).";
            return server is not null;
        }
        (key, secret) = (config.LiveApiKey, config.LiveApiSecret);
        problem = key.Length == 0 || secret.Length == 0 ? "Enter your test server's API key and secret in the Settings tab." : null;
        return problem is null;
    }

    /// <summary>Server address and keys are filled in and well-formed.</summary>
    private bool ServerReady(out string? problem)
    {
        if (!LiveText.IsServerUrl(ConnectUrl, out problem)) { problem = "Streaming server: " + problem + " (Settings tab)"; return false; }
        return TryGetKeys(fresh: false, out _, out _, out problem);
    }

    /// <summary>Broadcaster and viewer use different identities so one PC can watch its own broadcast.</summary>
    private string? MintToken(string room, bool publish)
    {
        try
        {
            if (!TryGetKeys(fresh: true, out var key, out var secret, out _)) return null;
            var identity = config.EnsureLiveIdentity() + (publish ? "-pub" : "-sub");
            return DevToken.Mint(key, secret, room, identity, DisplayName, publish, !publish, DateTimeOffset.UtcNow);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private LiveVideoSettings LiveVideo()
    {
        var preset = QualityPresets.Get(config.QualityPresetId);
        var fps = Math.Clamp(Math.Min(preset.Fps, config.MaxFps), Cinema.Shared.Capture.CaptureLimits.MinFps, Cinema.Shared.Capture.CaptureLimits.MaxFps);
        return new LiveVideoSettings(preset.Width, preset.Height, fps, preset.TargetKbps, config.LiveHardwareEncoder);
    }

    // ---------------- Go live (Broadcast tab) ----------------

    private void DrawGoLive()
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Theme.Accent, "Go live");

        if (live.IsLive)
        {
            var status = live.BroadcastStatus;
            var (label, color) = live.BroadcastState switch
            {
                LiveState.Live => ($"● LIVE in room \"{live.BroadcastRoom}\"", Theme.Live),
                LiveState.Reconnecting => ("● Reconnecting…", Theme.Warn),
                _ => ("Connecting to the server…", Theme.Warn),
            };
            ImGui.TextColored(color, label);
            if (status is not null && live.BroadcastState == LiveState.Live)
            {
                var size = status.Width > 0 ? $"{status.Width}×{status.Height}" : "starting";
                ImGui.TextColored(Theme.Muted, $"{status.Viewers} watching · {size} · {status.SentFps:0} FPS sent");
                DrawViewerNames(status);
            }
            if (status?.Detail is { } detail) ImGui.TextColored(Theme.Warn, MainWindow.SafeLabel(detail));
            if (regionEditor.IsEditing)
                ImGui.TextColored(Theme.Muted, "Viewers keep seeing your saved region until you apply the new one.");

            ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
            if (ImGui.Button("■  Stop broadcast", new Vector2(ImGui.GetContentRegionAvail().X, 30))) live.StopLive();
            ImGui.PopStyleColor(2);
            ImGui.TextColored(Theme.Muted, "Stopping the capture also ends the broadcast.");
            DrawInvite(live.BroadcastRoom ?? config.LiveRoom);
            return;
        }

        var room = config.LiveRoom;
        ImGui.SetNextItemWidth(220);
        if (ImGui.InputText("Room##liveRoom", ref room, LiveLimits.MaxRoomLength)) config.LiveRoom = room;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        var roomOk = LiveText.IsRoomName(config.LiveRoom);
        var ready = ServerReady(out var problem);
        if (!ready) ImGui.TextColored(Theme.Muted, problem!);
        else if (!roomOk && config.LiveRoom.Length > 0) ImGui.TextColored(Theme.Warn, "Room names use letters, digits, spaces, - and _ (no leading or trailing space).");

        var canGo = ready && roomOk && controller.IsActive && controller.ActiveSessionId is not null && !AutoRun.IsWaiting;
        if (!canGo) ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
        if (ImGui.Button("●  Go live…", new Vector2(ImGui.GetContentRegionAvail().X, 30)))
        {
            goLiveChecked = false;
            goLiveAudioOnly = false;
            openGoLive = true;
        }
        ImGui.PopStyleColor(2);
        if (!canGo) ImGui.EndDisabled();
        if (AutoRun.IsWaiting)
            ImGui.TextColored(Theme.Warn, "Starting hosting on this PC… " + SafeLabel(hosting.Status?.Detail ?? ""));
        else         if (liveMessage is not null) ImGui.TextColored(Theme.Warn, liveMessage);
        else if (live.BroadcastStatus is { State: LiveState.Failed or LiveState.Off } last && last.Detail is { } why)
            ImGui.TextColored(Theme.Warn, MainWindow.SafeLabel(LiveText.Explain(why, watching: false)));
        DrawInvite(config.LiveRoom);
    }

    /// <summary>Makes a watch-only invite code for one guest and copies it (M3: friends watch without the server keys).</summary>
    /// <summary>Who is watching, by the names they chose (invite or Settings), never character names.</summary>
    private void DrawViewerNames(Cinema.Shared.Ipc.LiveStatus status) =>
        DrawPeople("Watching", status.ViewerNames ?? [], status.Viewers, DisplayName, hostIsYou: true); // A80, A91: you first, as host

    /// <summary>The room a right-click invite is for: the one you are live in, else your saved room (A74).</summary>
    public string InviteRoom => live.BroadcastRoom ?? config.LiveRoom;

    /// <summary>True when an invite can be made now (server, keys and room set).</summary>
    public bool CanInvite => ServerReady(out _) && LiveText.IsRoomName(InviteRoom);

    /// <summary>A74: a short invite for <paramref name="guest"/>, valid for the lifetime chosen on the Live tab.</summary>
    public string? CreateInvite(string guest, out string? problem, out DateTimeOffset validUntil)
    {
        validUntil = default;
        var index = Math.Clamp(config.InviteLifetimeIndex, 0, InviteLifetimes.Length - 1);
        var lifetime = TimeSpan.FromHours(InviteLifetimes[index].Hours);
        try
        {
            if (!ServerReady(out problem)) return null;
            if (!LiveText.IsRoomName(InviteRoom)) { problem = "Set a room name on KittyCast's Live tab first."; return null; }
            if (!TryGetKeys(fresh: true, out var key, out var secret, out problem)) return null;
            if (!LiveText.IsServerUrl(InviteServerUrl, out _)) { problem = "Go live once with hosting so KittyCast learns your internet address, then invite."; return null; }
            var code = InviteCode.Create(key, secret, InviteServerUrl, InviteRoom, guest, lifetime, DateTimeOffset.UtcNow);
            validUntil = DateTimeOffset.Now.Add(lifetime);
            return code;
        }
        catch (ArgumentException e)
        {
            problem = e.Message;
            return null;
        }
    }

    /// <summary>A74: the player accepted an invite that arrived by /tell: save it and join.</summary>
    public void AcceptInvite(string code)
    {
        if (code.StartsWith(RoomCode.Prefix, StringComparison.Ordinal))
        {
            // A81: a room code from chat: save it and ask the host for a pass once the companion is ready.
            if (RoomCode.TryParse(code, out var info, out var roomProblem))
            {
                config.WatchInvite = code;
                save();
                pendingRoomJoin = info;
                pendingJoinSince = Environment.TickCount64;
                watchMessage = "Joining…";
            }
            else watchMessage = roomProblem;
            showWatchTab = true;
            IsOpen = true;
            if (controller.State == Cinema.Shared.Capture.CaptureState.Offline) startCompanion();
            return;
        }
        if (!InviteCode.TryParse(code, DateTimeOffset.UtcNow, out var invite, out var problem))
        {
            watchMessage = problem;
        }
        else
        {
            config.WatchInvite = code;
            save();
            // A78: Cinema may have been closed, so its companion may not be running yet: join once it is.
            pendingJoin = invite;
            pendingJoinSince = Environment.TickCount64;
            watchMessage = "Joining…";
        }
        showWatchTab = true;
        IsOpen = true; // starts the companion when the window opens
        if (controller.State == Cinema.Shared.Capture.CaptureState.Offline) startCompanion(); // window already open, companion not running
        if (pendingJoin is not null) TryPendingJoin();
    }

    private Invite? pendingJoin;
    private long pendingJoinSince;
    private bool showWatchTab;

    /// <summary>A78: joins an accepted invite as soon as the companion is ready (gives up after 30 s).</summary>
    private void TryPendingJoin()
    {
        if (pendingRoomJoin is { } roomInfo)
        {
            if (controller.State is Cinema.Shared.Capture.CaptureState.Offline or Cinema.Shared.Capture.CaptureState.Connecting)
            {
                if (Environment.TickCount64 - pendingJoinSince < 30000) return;
                pendingRoomJoin = null;
                watchMessage = "KittyCast's capture companion did not start, so the room was not joined. Press Join below to try again.";
                return;
            }
            pendingRoomJoin = null;
            StartRoomJoin(roomInfo);
            return;
        }
        if (pendingJoin is not { } invite) return;
        if (controller.State is Cinema.Shared.Capture.CaptureState.Offline or Cinema.Shared.Capture.CaptureState.Connecting)
        {
            if (Environment.TickCount64 - pendingJoinSince < 30000) return;
            pendingJoin = null;
            watchMessage = "KittyCast's capture companion did not start, so the invite was not joined. Press Join below to try again.";
            return;
        }
        pendingJoin = null;
        watchMessage = Describe(live.RequestWatch(invite.ServerUrl, invite.Token, invite.Room, AudioResolver.ClampVolume(config.WatchVolume), config.WatchMuted));
    }

    private void DrawInvite(string room)
    {
        DrawRoomCode(); // A81: one code for the whole group
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("Invite a viewer##invite")) return;
        ImGui.TextWrapped($"Makes a code that lets one person watch room \"{room}\" on your server until it expires. "
            + "They paste it on their Watch tab and never see your server keys.");

        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("Their name##inviteGuest", "shown in the room", ref inviteGuest, LiveLimits.MaxNameLength);
        var index = Math.Clamp(config.InviteLifetimeIndex, 0, InviteLifetimes.Length - 1);
        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("Valid for##inviteLife", InviteLifetimes[index].Label))
        {
            for (var i = 0; i < InviteLifetimes.Length; i++)
            {
                if (ImGui.Selectable(InviteLifetimes[i].Label, i == index))
                {
                    config.InviteLifetimeIndex = i;
                    save();
                }
            }
            ImGui.EndCombo();
        }

        var guest = inviteGuest.Trim();
        var ready = ServerReady(out var problem);
        var ok = ready && LiveText.IsRoomName(room) && LiveText.IsDisplayName(guest) && LiveText.IsServerUrl(InviteServerUrl, out _);
        if (!ready) ImGui.TextColored(Theme.Muted, problem!);
        else if (!LiveText.IsRoomName(room)) ImGui.TextColored(Theme.Muted, "Enter a room name above first.");
        else if (!LiveText.IsServerUrl(InviteServerUrl, out _) && config.LiveEasyHost)
            ImGui.TextColored(Theme.Muted, "Go live once so KittyCast learns your internet address; then you can invite.");

        if (!ok) ImGui.BeginDisabled();
        if (ImGui.Button("Copy invite to clipboard##inviteCopy"))
        {
            try
            {
                var lifetime = TimeSpan.FromHours(InviteLifetimes[index].Hours);
                if (!TryGetKeys(fresh: true, out var key, out var secret, out var keyProblem)) throw new ArgumentException(keyProblem);
                var code = InviteCode.Create(key, secret, InviteServerUrl, room, guest, lifetime, DateTimeOffset.UtcNow);
                ImGui.SetClipboardText(code);
                inviteMessage = $"Invite for {guest} copied, valid until {DateTimeOffset.Now.Add(lifetime):g}. Send it to them privately."
                    + (config.LiveEasyHost ? " They can join while you are live." : "");
                inviteMessageIsError = false;
            }
            catch (ArgumentException e)
            {
                inviteMessage = e.Message;
                inviteMessageIsError = true;
            }
        }
        if (!ok) ImGui.EndDisabled();
        if (inviteMessage is not null) ImGui.TextColored(inviteMessageIsError ? Theme.Warn : Theme.Good, inviteMessage);
        ImGui.TextColored(Theme.Warn, "Anyone with the code can watch this room until it expires: one code per person, sent privately.");
        ImGui.TextColored(Theme.Muted, "Two people using the same code push each other out of the room.");
    }

    private void DrawGoLiveModal()
    {
        if (openGoLive)
        {
            ImGui.OpenPopup(GoLivePopup);
            openGoLive = false;
        }
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(460, 0), ImGuiCond.Always);
        if (!ImGui.BeginPopupModal(GoLivePopup, ref open, ImGuiWindowFlags.NoResize)) return;

        var source = controller.ActiveSource;
        Uri.TryCreate(config.LiveServerUrl.Trim(), UriKind.Absolute, out var uri);
        var host = config.LiveEasyHost ? "this PC" : uri?.Authority ?? "?";
        if (goLiveAudioOnly)
        {
            DrawGoLiveAudioOnly(host, uri);
            ImGui.EndPopup();
            return;
        }
        var preset = QualityPresets.Get(config.QualityPresetId);
        var region = config.ToCaptureOptions(source).Region;
        ImGui.TextWrapped($"Everyone who joins room \"{config.LiveRoom}\" on {host} will see and hear:");
        ImGui.Spacing();
        ImGui.BulletText("Picture: " + (source is null ? "?" : Label(source)));
        if (region is not null) ImGui.TextColored(Theme.Muted, $"    only your saved region ({region.Width}×{region.Height} at {region.X}, {region.Y})");
        ImGui.TextColored(Theme.Muted, $"    sent at up to {preset.Label}");
        var audio = controller.Options.Audio;
        ImGui.BulletText(audio is null ? "Sound: none" : "Sound: the sound you chose for this capture");
        if (controller.MicLive) ImGui.TextColored(Theme.Live, "    including your MICROPHONE");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Warn, "Anything visible in this source is broadcast, including private messages, notifications and passwords.");
        ImGui.TextWrapped("KittyCast does not record. The server only forwards the stream, but anyone watching could record their own screen.");
        if (!config.LiveEasyHost && !LiveText.IsLocal(config.LiveServerUrl) && uri?.Scheme == "ws")
            ImGui.TextColored(Theme.Warn, "This server address is not encrypted (ws://). Use wss:// for servers outside your PC.");
        ImGui.Spacing();
        ImGui.Checkbox("I understand, go live", ref goLiveChecked);
        ImGui.Spacing();
        if (!goLiveChecked) ImGui.BeginDisabled();
        if (ImGui.Button("Go live", new Vector2(120, 0)))
        {
            ConfirmGoLive(); // A76: starts hosting first when broadcasting through this PC
            ImGui.CloseCurrentPopup();
        }
        if (!goLiveChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static string Describe(GoLiveResult r) => r switch
    {
        GoLiveResult.NotConnected => "The capture companion is not connected.",
        GoLiveResult.NotCapturing => "Start the capture first; going live shares it.",
        GoLiveResult.AlreadyLive => "Already live.",
        GoLiveResult.ConsentRequired => "Going live needs your confirmation.",
        GoLiveResult.InvalidSettings => "The server address, keys or room name are not valid.",
        _ => r.ToString(),
    };

    // ---------------- Watch tab ----------------

    private void DrawWatch()
    {
        if (controller.State is Cinema.Shared.Capture.CaptureState.Offline or Cinema.Shared.Capture.CaptureState.Connecting)
        {
            DrawCompanionOffline();
            return;
        }

        DrawWatchPicture();
        ImGui.Spacing();

        if (live.IsWatching)
        {
            var status = live.WatchStatus;
            var text = live.WatchState switch
            {
                LiveState.Live when status?.Broadcaster is { } b => $"Watching {MainWindow.SafeLabel(b)} in room \"{live.WatchRoom}\"",
                LiveState.Live => $"In room \"{live.WatchRoom}\": waiting for a broadcast…",
                LiveState.Reconnecting => "Connection lost; reconnecting…",
                _ => "Connecting to the server…",
            };
            ImGui.TextColored(live.WatchState == LiveState.Live ? Theme.Good : Theme.Warn, text);
            if (status?.Detail is { } detail && status.Broadcaster is not null) ImGui.TextColored(Theme.Warn, MainWindow.SafeLabel(detail));
            if (status is not null && (status.ViewerNames is { Count: > 0 } || status.Broadcaster is not null)) // A80, A91: the host first
                DrawPeople("In the room", status.ViewerNames ?? [], status.ViewerNames?.Count ?? 0, status.Broadcaster);

            var volume = config.WatchVolume;
            var muted = config.WatchMuted;
            DrawVolumeRow("watch", volume, muted, v => config.WatchVolume = v, m => config.WatchMuted = m, null);
            if (volume != config.WatchVolume || muted != config.WatchMuted)
            {
                live.SetWatchVolume(config.WatchVolume, config.WatchMuted);
                save();
            }
            if (status is { HasAudio: false } && status.Broadcaster is not null) ImGui.TextColored(Theme.Muted, "This broadcast has no sound.");
            else if (status is { HasAudio: true, Broadcaster: not null } && status.AudioKbps > 0)
                ImGui.TextColored(status.AudioConcealedPercent >= 2 ? Theme.Warn : Theme.Muted, LiveText.AudioHealth(status.AudioKbps, status.AudioConcealedPercent));

            DrawCornerScreenOptions(compact: true); // A90
            if (ImGui.Button("Leave", new Vector2(ImGui.GetContentRegionAvail().X, 30))) live.StopWatch();
            ImGui.TextColored(Theme.Muted, "While you watch, your world screens show this broadcast instead of your own preview.");
            return;
        }

        // An invite from a host: server, room and a watch-only token, no keys needed (M3).
        if (config.WatchInvite.Length > 0)
        {
            // A81: a saved room code asks the host for a pass on each Join.
            if (config.WatchInvite.StartsWith(RoomCode.Prefix, StringComparison.Ordinal))
            {
                if (RoomCode.TryParse(config.WatchInvite, out var roomInfo, out var roomProblem)) DrawSavedRoomCode(roomInfo!);
                else ImGui.TextColored(Theme.Warn, roomProblem!);
            }
            else             if (InviteCode.TryParse(config.WatchInvite, DateTimeOffset.UtcNow, out var invite, out var inviteProblem))
            {
                var host = Uri.TryCreate(invite!.ServerUrl, UriKind.Absolute, out var inviteUri) ? inviteUri.Authority : "?";
                ImGui.TextColored(Theme.Good, $"Invite: room \"{invite.Room}\" on {host}");
                ImGui.TextColored(Theme.Muted, $"You appear as \"{invite.GuestName}\". Valid until {invite.Expires.ToLocalTime():g}.");
                // A65: a saved invite outlives the room it was made for; the host watching their own broadcast
                // through an old one sits in an empty room "waiting for a broadcast".
                if (live.IsLive && live.BroadcastRoom is { } broadcasting && !string.Equals(broadcasting, invite.Room, StringComparison.Ordinal))
                    ImGui.TextColored(Theme.Warn, $"You are broadcasting in room \"{MainWindow.SafeLabel(broadcasting)}\", but this invite is for \"{MainWindow.SafeLabel(invite.Room)}\". Forget it and paste a new one to watch yourself.");
                if (ImGui.Button("Join", new Vector2(ImGui.GetContentRegionAvail().X, 30)))
                    watchMessage = Describe(live.RequestWatch(invite.ServerUrl, invite.Token, invite.Room, AudioResolver.ClampVolume(config.WatchVolume), config.WatchMuted));
            }
            else
            {
                ImGui.TextColored(Theme.Warn, inviteProblem!);
            }
            if (ImGui.SmallButton("Forget this invite##forgetInvite"))
            {
                config.WatchInvite = "";
                watchMessage = null;
                save();
            }
            DrawWatchFooter(invited: !config.WatchInvite.StartsWith(RoomCode.Prefix, StringComparison.Ordinal)); // A83: room codes use the Settings name
            return;
        }

        if (ImGui.Button("Paste invite##pasteInvite", new Vector2(ImGui.GetContentRegionAvail().X, 30)))
        {
            var text = ImGui.GetClipboardText();
            if (RoomCode.Find(text) is { } pastedRoom && RoomCode.TryParse(pastedRoom, out _, out var roomPasteProblem))
            {
                config.WatchInvite = pastedRoom; // A81
                watchMessage = null;
                save();
            }
            else             if (InviteCode.TryParse(text, DateTimeOffset.UtcNow, out _, out var pasteProblem))
            {
                config.WatchInvite = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
                watchMessage = null;
                save();
            }
            else
            {
                watchMessage = pasteProblem;
            }
        }
        ImGui.TextColored(Theme.Muted, "Copy the invite or room code someone sent you, then press Paste invite.");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Muted, "Or, on a server you run yourself (keys in Settings):");

        var room = config.WatchRoom;
        ImGui.SetNextItemWidth(220);
        if (ImGui.InputText("Room##watchRoom", ref room, LiveLimits.MaxRoomLength)) config.WatchRoom = room;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        var roomOk = LiveText.IsRoomName(config.WatchRoom);
        var ready = ServerReady(out var problem);
        if (!ready) ImGui.TextColored(Theme.Muted, problem!);

        if (!ready || !roomOk) ImGui.BeginDisabled();
        if (ImGui.Button("Join##joinOwn", new Vector2(ImGui.GetContentRegionAvail().X, 30)))
        {
            var token = MintToken(config.WatchRoom, publish: false);
            watchMessage = token is null
                ? Describe(WatchResult.InvalidSettings)
                : Describe(live.RequestWatch(ConnectUrl, token, config.WatchRoom, AudioResolver.ClampVolume(config.WatchVolume), config.WatchMuted));
        }
        if (!ready || !roomOk) ImGui.EndDisabled();
        DrawWatchFooter(invited: false);
    }

    private static string? Describe(WatchResult r) => r switch
    {
        WatchResult.Sent => null,
        WatchResult.NotConnected => "The capture companion is not connected.",
        WatchResult.AlreadyWatching => "Already watching.",
        _ => "The server address, keys or room name are not valid.",
    };

    private void DrawWatchFooter(bool invited)
    {
        if (watchMessage is not null) ImGui.TextColored(Theme.Warn, watchMessage);
        if (watchMessage is not null && staleRoomCode is { } stale && ImGui.SmallButton("Remove this room##staleRoom"))
        {
            // A102: the host made a new room code, so this saved room can't be joined any more.
            Cinema.Shared.Community.SavedRooms.Forget(config.SavedRooms, Cinema.Shared.Community.SavedRooms.KeyOf(stale));
            save();
            savedRoomsChanged = true;
            staleRoomCode = null;
            watchMessage = "Removed from My rooms. Ask the host for the new room code.";
        }
        if (watchMessage is null && live.WatchStatus is { State: LiveState.Failed or LiveState.Off, Detail: { } why }) ImGui.TextColored(Theme.Muted, MainWindow.SafeLabel(why));
        ImGui.Spacing();
        ImGui.TextWrapped("Joining sends nothing from your PC: watching only receives. Others in the room see "
            + (invited ? "the name in the invite" : $"your display name (\"{DisplayName}\", set in Settings)") + ", never your character name.");
    }

    private void DrawWatchPicture()
    {
        var r = watchReceiver();
        var avail = ImGui.GetContentRegionAvail().X;
        var height = MathF.Min(avail * 9f / 16f, MathF.Max(160, ImGui.GetContentRegionAvail().Y * 0.5f));
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + new Vector2(avail, height), ImGui.GetColorU32(Theme.PreviewBg), 6f);
        if (live.IsWatching && r is not null && !r.TextureId.IsNull && r.Width > 0)
        {
            var aspect = (float)r.Width / r.Height;
            var size = avail / height > aspect ? new Vector2(height * aspect, height) : new Vector2(avail, avail / aspect);
            var pos = origin + (new Vector2(avail, height) - size) / 2;
            draw.AddImage(r.TextureId, pos, pos + size);
        }
        else
        {
            var text = !live.IsWatching ? "Paste an invite, or enter a room, then press Join."
                : live.WatchStatus?.Broadcaster is null ? "Waiting for a broadcast…"
                : LiveText.Listening(live.WatchStatus, SafeLabel(live.WatchRoom ?? "")) is { } listening ? "♪ " + listening // A108: Radio
                : r?.Error ?? "Waiting for the picture…";
            var ts = ImGui.CalcTextSize(text);
            draw.AddText(origin + (new Vector2(avail, height) - ts) / 2, ImGui.GetColorU32(Theme.Muted), text);
        }
        ImGui.Dummy(new Vector2(avail, height));
        if (live.IsWatching && r is { Width: > 0 })
        {
            var info = $"{r.Width}×{r.Height} · {live.WatchStatus?.Fps ?? 0:0} FPS";
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - ImGui.CalcTextSize(info).X);
            ImGui.TextColored(Theme.Muted, info);
        }
    }

    // ---------------- Settings ----------------

    private void DrawServerSettings()
    {
        DrawHostSettings();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Theme.Accent, "Your own server (advanced)");
        ImGui.TextWrapped("Or point KittyCast at a LiveKit server you run yourself (see SELF_HOSTING.md).");

        if (config.LiveEasyHost)
        {
            ImGui.TextColored(Theme.Muted, "Not used while you broadcast through this PC (Host from this PC, above).");
            DrawForgetOwnServer(); // A92: clear old settings without unticking hosting
        }
        else
        {
            var url = config.LiveServerUrl;
            ImGui.SetNextItemWidth(300);
            if (ImGui.InputTextWithHint("Server address##liveUrl", "ws://127.0.0.1:7880", ref url, LiveLimits.MaxUrlLength)) config.LiveServerUrl = url;
            if (ImGui.IsItemDeactivatedAfterEdit()) save();
            if (config.LiveServerUrl.Length > 0 && !LiveText.IsServerUrl(config.LiveServerUrl, out var urlProblem))
                ImGui.TextColored(Theme.Warn, urlProblem!);

            if (config.LiveUseThisPc)
            {
                // Keys come from this PC's server folder each time; nothing to type, nothing stored here.
                var server = ReadLocalServer(fresh: false, out var serverProblem);
                if (server is not null) ImGui.TextColored(Theme.Good, $"Keys: this PC's KittyCast server (key {server.Key}), read from its folder each time.");
                else ImGui.TextColored(Theme.Warn, serverProblem!);
                if (ImGui.SmallButton("Enter keys by hand instead##liveManualKeys"))
                {
                    config.LiveUseThisPc = false;
                    save();
                }
            }
            else
            {
                if (config.OwnServerKeysUnreadable())
                {
                    // A98/A107: encrypted for another Windows user or PC, or this system can't decrypt (Wine).
                    ImGui.PushTextWrapPos(0);
                    ImGui.TextColored(Theme.Warn, "Keys not set on this PC: the saved API key and secret can't be read here (another PC or Windows account, "
                        + "or this system can't decrypt them). Enter them again.");
                    ImGui.PopTextWrapPos();
                }
                else if (config.OwnServerKeysNotStored())
                {
                    ImGui.PushTextWrapPos(0);
                    ImGui.TextColored(Theme.Warn, "Keys not set on this PC: this system can't store them encrypted, so they work until the game closes "
                        + "and are not saved.");
                    ImGui.PopTextWrapPos();
                }
                var key = config.LiveApiKey;
                ImGui.SetNextItemWidth(200);
                if (ImGui.InputText("API key##liveKey", ref key, 128)) config.LiveApiKey = key.Trim();
                if (ImGui.IsItemDeactivatedAfterEdit()) save();

                var secret = config.LiveApiSecret;
                ImGui.SetNextItemWidth(200);
                if (ImGui.InputText("API secret##liveSecret", ref secret, 256, showSecret ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password))
                    config.LiveApiSecret = secret.Trim();
                if (ImGui.IsItemDeactivatedAfterEdit()) save();
                ImGui.SameLine();
                ImGui.Checkbox("Show##showSecret", ref showSecret);
            }

            if (ImGui.SmallButton("Use this PC's KittyCast server")) serverMessage = UseThisPcServer() ?? "Filled in from this PC's KittyCast server.";
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("For a server set up with tools/hosting (SELF_HOSTING.md): this PC connects directly, invites use your public wss:// name.");
            if (HasOwnServerSettings)
            {
                ImGui.SameLine();
                DrawForgetOwnServer();
            }
            if (serverMessage is not null) ImGui.TextColored(Theme.Muted, serverMessage);

            var inviteUrl = config.LiveInviteUrl;
            ImGui.SetNextItemWidth(300);
            if (ImGui.InputTextWithHint("Address for invites##liveInviteUrl", "same as the server address", ref inviteUrl, LiveLimits.MaxUrlLength)) config.LiveInviteUrl = inviteUrl.Trim();
            if (ImGui.IsItemDeactivatedAfterEdit()) save();
            if (config.LiveInviteUrl.Length > 0 && !LiveText.IsServerUrl(config.LiveInviteUrl, out var inviteUrlProblem))
                ImGui.TextColored(Theme.Warn, inviteUrlProblem!);
            ImGui.TextColored(Theme.Muted, "The address guests connect to, if it differs from yours (e.g. your wss:// name when the server runs on this PC).");
            if (!config.LiveUseThisPc)
            {
                ImGui.TextColored(Theme.Warn, "Whoever has these keys can control that server. Only use keys of a test server you run yourself.");
                ImGui.TextColored(Theme.Muted, "They are stored unencrypted in KittyCast's settings file. Later versions will not need them.");
            }

            // A92: a developer shortcut, folded away so players don't pick it by accident.
            if (ImGui.TreeNode("Developer tools##liveDev"))
            {
                if (ImGui.SmallButton("Use local dev-server keys"))
                {
                    // `livekit-server --dev` always uses these well-known keys; they only work on such a server.
                    config.LiveUseThisPc = false;
                    config.LiveApiKey = "devkey";
                    config.LiveApiSecret = "secret";
                    config.LiveInviteUrl = "";
                    if (config.LiveServerUrl.Length == 0) config.LiveServerUrl = "ws://127.0.0.1:7880";
                    save();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Fills in the keys a LiveKit server started with --dev uses. Only for testing KittyCast itself.");
                ImGui.TreePop();
            }

        }

        var name = config.LiveDisplayName;
        ImGui.SetNextItemWidth(200);
        if (ImGui.InputTextWithHint("Display name##liveName", DefaultDisplayName, ref name, LiveLimits.MaxNameLength)) config.LiveDisplayName = name;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        ImGui.TextColored(Theme.Muted, "Shown to others in the room. Your character name is never sent.");

        var firstName = config.InviteUsesFirstName;
        if (ImGui.Checkbox("Use the player's first name in right-click invites##inviteFirstName", ref firstName))
        {
            config.InviteUsesFirstName = firstName;
            save();
        }
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, firstName
            ? "Right-click invites show the guest by their character's first name. That name is then sent to the server inside the invite."
            : "Right-click invites show the guest as \"Guest\". No character name is sent.");
        ImGui.PopTextWrapPos();

        // A100: which chats may open the Join prompt (never during combat or duties; one per sender per 30 s).
        var tells = config.OfferCodesFromTells;
        if (ImGui.Checkbox("Offer invites from tells##offerTells", ref tells)) { config.OfferCodesFromTells = tells; save(); }
        var groups = config.OfferCodesFromGroups;
        if (ImGui.Checkbox("Offer room and screen codes from group chats##offerGroups", ref groups)) { config.OfferCodesFromGroups = groups; save(); }
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Group chats are Free Company, party, alliance and linkshells. Prompts wait until combat or a duty is over, "
            + "and each person can open at most one every 30 seconds.");
        ImGui.PopTextWrapPos();

        var hardware = config.LiveHardwareEncoder;
        if (ImGui.Checkbox("Encode on the graphics card (recommended)##liveHw", ref hardware))
        {
            config.LiveHardwareEncoder = hardware;
            save();
        }
        ImGui.TextColored(Theme.Muted, "Uses the graphics card's video encoder, which barely affects the game's frame rate. "
            + "If it can't be used, KittyCast encodes on the processor instead. Applies from the next Go live.");
    }
}
