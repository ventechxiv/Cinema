using Cinema.Plugin.Companion;
using Cinema.Plugin.Rendering;
using Cinema.Plugin.Screens;
using Cinema.Plugin.UI;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using Cinema.Shared.Player;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Cinema.Plugin;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/kittycast";
    private const string OldCommand = "/cinema"; // the name before the rename to KittyCast; still works

    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly IGameGui gameGui;
    private readonly IClientState clientState;
    private readonly Configuration config;
    private readonly CompanionClient companion;
    private readonly CaptureController controller;
    private readonly AudioOnlyController audioOnly; // A110: Radio
    private readonly LiveController live;
    private readonly Cinema.Shared.Hosting.HostController hosting;
    private readonly WindowSystem windows = new("Cinema");
    // The capture indicator lives apart so it stays visible when the game UI is hidden (privacy).
    private readonly WindowSystem overlays = new("CinemaOverlays");
    // A129: the media player, apart because a setting keeps it visible when the game UI is hidden.
    private readonly WindowSystem playerWindows = new("CinemaPlayer");
    private readonly PlayerController player;
    private readonly PlayerWindow playerWindow;
    private readonly PlayerWindowRules playerRules = new();
    private int? playerCapture;
    private readonly WhatsNewWindow whatsNew;
    private readonly MainWindow main;
    private SharedTextureReceiver? receiver;
    private SharedTextureReceiver? watchReceiver;
    private int previewMemoryRequestedFor;
    private WatchSurface? watchSurfaceSeen;
    private CaptureSurface? watchSurfaceAsCapture;
    private readonly ScreenService screens;
    private readonly InviteService invites;
    private readonly ICondition condition;
    private readonly INotificationManager notifications;
    private readonly Community.LiveNowPoller poller;                        // A104
    private readonly Cinema.Shared.Community.LiveNotifyGate notifyGate = new(); // A105

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IChatGui chat, IPluginLog log,
        IClientState clientState, IPlayerState playerState, IGameGui gameGui, IObjectTable objects, IDataManager data, IContextMenu contextMenu, ICondition condition,
        INotificationManager notifications, ITextureProvider textures)
    {
        this.pi = pi;
        this.commands = commands;
        this.chat = chat;
        this.log = log;
        this.gameGui = gameGui;
        this.clientState = clientState;
        this.condition = condition;
        this.notifications = notifications;
        config = pi.GetPluginConfig() as Configuration ?? new Configuration();
        config.BannedGuests = Cinema.Shared.Live.GuestBans.Clean(config.BannedGuests); // A169
        if (config.LoadSecrets()) pi.SavePluginConfig(config); // A98: plain-text keys from older versions are encrypted now

        var pluginDir = pi.AssemblyLocation.DirectoryName ?? throw new InvalidOperationException("No plugin directory.");
        companion = new CompanionClient(pluginDir, log);
        // A110/A111: screen captures and audio-only sessions share one id sequence and never run together.
        var mediaIds = new MediaSessionIds();
        AudioOnlyController? radio = null;
        controller = new CaptureController(companion.Send, null, mediaIds, () => radio?.IsActive == true);
        audioOnly = radio = new AudioOnlyController(companion.Send, mediaIds, () => controller.IsActive);
        controller.SetOptions(config.ToCaptureOptions(null));
        live = new LiveController(companion.Send);
        hosting = new Cinema.Shared.Hosting.HostController(companion.Send);
        hosting.StateChanged += s => log.Information($"Hosting: {s.State}{(s.Detail is { } d ? " (" + d + ")" : "")}.");

        companion.Connected += controller.OnConnected;
        companion.Disconnected += controller.OnDisconnected;
        companion.Connected += audioOnly.OnConnected;
        companion.Disconnected += audioOnly.OnDisconnected;
        audioOnly.Stopped += OnAudioOnlyStopped;
        companion.Connected += live.OnConnected;
        companion.Disconnected += _ => live.OnDisconnected();
        companion.Disconnected += _ => hosting.OnDisconnected();
        player = new PlayerController(companion.Send);
        companion.Connected += player.OnConnected;
        companion.Disconnected += _ => player.OnDisconnected();
        player.CommandFailed += OnPlayerCommandFailed;
        live.Notice += OnLiveNotice;
        companion.MessageReceived += OnCompanionMessage;
        controller.Stopped += OnCaptureStopped;

        screens = new ScreenService(pi, clientState, playerState, gameGui, objects, data, config, Save);
        main = new MainWindow(controller, live, companion, () => receiver, () => watchReceiver, screens, config, Save, StartCompanion, StopCapture, hosting, audioOnly, new Mascots(textures), () => playerState.IsLoaded ? playerState.CharacterName : "");
        MainWindow.DiagnosticLog = m => log.Warning(m); // A83
        windows.AddWindow(main);
        var invitePrompt = new InvitePromptWindow(main);
        windows.AddWindow(invitePrompt);
        var homeCodeNotice = new HomeCodeNoticeWindow(main); // A130
        windows.AddWindow(homeCodeNotice);
        // A85: "What's new" opens once after an update; /kittycast changelog shows every version.
        whatsNew = new WhatsNewWindow(config, Save);
        windows.AddWindow(whatsNew);
        whatsNew.ShowIfUpdated(typeof(Plugin).Assembly.GetName().Version ?? new Version(0, 0));
        invites = new InviteService(contextMenu, chat, log, main, invitePrompt, homeCodeNotice, config, Save, condition);
        poller = new Community.LiveNowPoller(m => log.Warning(m)); // A104
        main.Poller = poller;
        overlays.AddWindow(new CaptureIndicatorWindow(controller, audioOnly, live, config, StopCapture));
        // A90: the corner screen hides with the game's UI, like Cinema's other windows.
        windows.AddWindow(new CornerScreenWindow(config, Save, CornerSource, CornerWaiting));

        playerWindow = new PlayerWindow(config, Save, player, PlayerRoleNow);
        playerWindows.AddWindow(playerWindow);
        main.PlayerOpen = () => playerWindow.IsOpen;
        main.TogglePlayer = TogglePlayer;

        // World screens are part of the scene, so keep drawing when the player hides the UI or enters
        // group pose; Cinema's own window is then skipped by hand in OnDraw.
        pi.UiBuilder.DisableUserUiHide = true;
        pi.UiBuilder.DisableGposeUiHide = true;
        pi.UiBuilder.Draw += OnDraw;
        pi.UiBuilder.OpenMainUi += ToggleMain;
        pi.UiBuilder.OpenConfigUi += main.OpenSettings;
        commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open KittyCast. /kittycast stop — stop capturing immediately. /kittycast corner — corner screen on, unlock, off. /kittycast player — media player; play, pause, playpause, next and prev press its buttons. /kittycast settings — settings. /kittycast changelog — what changed in each version." });
        commands.AddHandler(OldCommand, new CommandInfo(OnCommand) { ShowInHelp = false });
    }

    private void Save() => pi.SavePluginConfig(config);

    /// <summary>A90: the corner screen shows what the world screens show: a watched broadcast, else your own capture.</summary>
    private SharedTextureReceiver? CornerSource() =>
        live.IsWatching && watchSurfaceAsCapture is not null ? watchReceiver : controller.IsActive ? receiver : null;

    private string? CornerWaiting() =>
        live.IsWatching ? (live.WatchStatus?.Broadcaster is null ? "Waiting for a broadcast…"
            : LiveText.Listening(live.WatchStatus, UI.MainWindow.SafeLabel(live.WatchRoom ?? "")) is { } listening ? "♪ " + listening // A108: Radio, no picture
            : "Waiting for the picture…")
        : controller.IsActive ? "Waiting for the first frame…" : null;

    private void ToggleCorner()
    {
        string said;
        if (!config.CornerScreen) { config.CornerScreen = true; said = "Corner screen on. It shows the broadcast you watch (or your own capture) while you move around."; }
        else if (config.CornerScreenLocked) { config.CornerScreenLocked = false; said = "Corner screen unlocked: drag it to move it, drag an edge to resize it."; }
        else { config.CornerScreen = false; said = "Corner screen off."; }
        Save();
        chat.Print("[KittyCast] " + said);
    }

    private PlayerRole PlayerRoleNow() => PlayerWindowRules.RoleOf(controller.IsActive || audioOnly.IsActive, live.IsWatching);

    private void TogglePlayer()
    {
        playerWindow.IsOpen = !playerWindow.IsOpen;
        playerRules.ByHand();
        if (playerWindow.IsOpen) StartCompanion();
    }

    /// <summary>A129: a button press typed as a command or from a macro. Only OnCommand calls this.</summary>
    private void PlayerCommand(PlayerButton button)
    {
        if (PlayerRoleNow() == PlayerRole.Listener)
        {
            chat.Print("[KittyCast] No media controls while you're watching a room.");
            return;
        }
        StartCompanion();
        player.Press(button, command: true);
    }

    // May come from the companion's reader thread; chat is safe to print from there.
    private void OnPlayerCommandFailed(string message) => chat.Print("[KittyCast] " + message + ".");

    /// <summary>A129, once a frame: opens and closes the player with a capture, and looks at media apps only while needed.</summary>
    private void UpdatePlayer()
    {
        var capture = controller.ActiveSessionId ?? audioOnly.ActiveSessionId;
        if (capture != playerCapture)
        {
            playerCapture = capture;
            if (capture is not null) player.Choose(null); // a new capture starts with its own app again
        }
        var sound = (controller.ActiveSessionId is not null ? controller.Options.Audio : audioOnly.Options)?.Mode ?? Cinema.Shared.Audio.AudioCaptureMode.Off;
        if (playerRules.Update(config.PlayerAutoOpen, capture, sound, playerWindow.IsOpen, player.Status) is { } open) playerWindow.IsOpen = open;
        player.SetWatching(playerWindow.IsOpen ? PlayerRoleNow() == PlayerRole.Host : playerRules.WantsStatus(config.PlayerAutoOpen, capture));
        player.Tick();
    }

    private void ToggleMain() => main.Toggle();

    private void StartCompanion()
    {
        if (companion.IsRunning) return;
        if (pi.UiBuilder.DeviceHandle == 0)
        {
            log.Warning("Graphics device not ready; companion not started.");
            return;
        }
        controller.OnConnecting();
        companion.Start(SharedTextureReceiver.GetAdapterLuid(pi.UiBuilder.DeviceHandle));
    }

    /// <summary>The stop button, the indicator and /kittycast stop: ends whichever media session runs (A110).</summary>
    private void StopCapture()
    {
        controller.RequestStop();
        audioOnly.RequestStop();
    }

    private bool stuckStopHandled;

    /// <summary>A134: a stop the companion does not confirm in time: end the companion, which ends whatever it captures.</summary>
    private void EndStuckStop()
    {
        if (!controller.IsStopping && !audioOnly.IsStopping)
        {
            stuckStopHandled = false;
            return;
        }
        if (stuckStopHandled || (controller.StoppingFor < StopLimits.GiveUp && audioOnly.StoppingFor < StopLimits.GiveUp)) return;
        stuckStopHandled = true;
        log.Error("The capture companion did not confirm a stop within {Seconds} s; ending it.", StopLimits.GiveUp.TotalSeconds);
        if (companion.Kill())
            chat.Print("[KittyCast] The capture did not stop by itself, so KittyCast shut its capture helper down.");
        else
            chat.PrintError("[KittyCast] The capture did not stop, and Windows would not let KittyCast shut its helper down. It may still be capturing: open Task Manager and end \"Cinema.Capture\", or close the game.");
    }

    // Pipe diagnostics (AUDIT A60: the watched picture took 76 s to reach the game; were messages queued?).
    // Reader thread only, so no locking.
    private readonly Dictionary<string, int> ipcCounts = [];
    private readonly System.Diagnostics.Stopwatch ipcWindow = System.Diagnostics.Stopwatch.StartNew();
    private double ipcSlowestMs;
    private string ipcSlowest = "";
    private string? watchBroadcasterLogged;
    private int watchGenerationLogged;

    private void OnCompanionMessage(IpcMessage message)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        HandleCompanionMessage(message);
        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var kind = message.GetType().Name;
        ipcCounts[kind] = ipcCounts.GetValueOrDefault(kind) + 1;
        if (ms > ipcSlowestMs) (ipcSlowestMs, ipcSlowest) = (ms, kind);
        if (ms > 100) log.Warning("Pipe: handling {Kind} took {Ms:0} ms.", kind, ms);

        if (message is WatchStatus ws && ws.Broadcaster != watchBroadcasterLogged)
        {
            log.Information("Watch {Id}: plugin sees broadcaster {Name} (state {State}).", ws.WatchId, ws.Broadcaster ?? "none", ws.State);
            watchBroadcasterLogged = ws.Broadcaster;
        }
        if (message is WatchSurface wsf && wsf.Generation != watchGenerationLogged)
        {
            log.Information("Watch {Id}: plugin got picture surface {W}x{H} (generation {G}); accepted: {Ok}.",
                wsf.WatchId, wsf.Width, wsf.Height, wsf.Generation, ReferenceEquals(live.WatchSurface, wsf));
            watchGenerationLogged = wsf.Generation;
        }

        if (ipcWindow.Elapsed.TotalSeconds >= 5 && (live.IsLive || live.IsWatching))
        {
            log.Information("Pipe: {Total} messages in {S:0.0} s ({Kinds}); slowest {Ms:0.0} ms ({Kind}).",
                ipcCounts.Values.Sum(), ipcWindow.Elapsed.TotalSeconds,
                string.Join(", ", ipcCounts.OrderByDescending(p => p.Value).Select(p => $"{p.Key} {p.Value}")), ipcSlowestMs, ipcSlowest);
            ipcCounts.Clear();
            ipcSlowestMs = 0;
            ipcWindow.Restart();
        }
        else if (ipcWindow.Elapsed.TotalSeconds >= 5)
        {
            ipcCounts.Clear();
            ipcSlowestMs = 0;
            ipcWindow.Restart();
        }
    }

    private void HandleCompanionMessage(IpcMessage message)
    {
        if (message is IpcError error)
        {
            log.Warning("Capture companion: {Code}: {Message}", error.Code, error.Message);
            if (error.Code is "hotkeyUnavailable" or "graphicsStuck" or "graphicsLost") chat.PrintError("[KittyCast] " + error.Message);
            if (error.Code == "graphicsStuck")
                foreach (var step in FreezeHelp.Steps) chat.Print(step);
            return;
        }
        if (live.Handle(message)) return;
        if (hosting.Handle(message)) return;
        if (main.HandleRoomCode(message)) return;
        if (player.Handle(message)) return; // A129
        if (audioOnly.Handle(message)) return; // A110: its own messages and its levels; the rest is the screen capture's
        controller.Handle(message);
    }

    // Messages come from the companion's reader thread; chat is safe to print from there.
    private void OnLiveNotice(string notice) => chat.Print("[KittyCast] " + notice);

    /// <summary>
    /// Once per frame: a broadcast ends whenever its capture is no longer running (stop button, hotkey,
    /// source closed, error), and viewers get the saved region. The region editor's draft is never
    /// sent: it only reaches the saved region when the user applies it.
    /// </summary>
    private void UpdateLive()
    {
        // A110: one rule for screen captures and audio-only sessions: a broadcast ends when its media session does.
        live.EndIfMediaGone(controller.ActiveSessionId, audioOnly.ActiveSessionId);
        // A136: never without knowing the source: "no region" would mean "send everything".
        if (live.LiveMode == LiveMode.Video && live.LiveMediaSession is not null && controller.ActiveSource is { } liveSource)
            live.UpdateRegion(config.ToCaptureOptions(liveSource).Region);

        main.UpdateFrame(); // A76: Go live through this PC waits for hosting, which stops after the broadcast

        var watched = live.IsWatching ? live.WatchSurface : null;
        if (!ReferenceEquals(watched, watchSurfaceSeen))
        {
            watchSurfaceSeen = watched;
            watchSurfaceAsCapture = watched is null ? null
                : new CaptureSurface(0, "watch", watched.SharedTextureName, watched.Width, watched.Height, watched.Generation, watched.SharedHandle, watched.MemoryName);
        }

        // A70: this PC's game refuses shared textures; have the companion send the pictures through shared memory.
        if (watchReceiver is { GpuSharingRefused: true } && live.RequestFrameMemory())
            log.Information("Watch: the game could not open the shared picture; switching to shared memory.");
    }

    private void OnCaptureStopped(StopReason reason, string? detail)
    {
        // User-initiated stops from the UI don't come through here; everything else is worth a line in chat.
        chat.Print("[KittyCast] " + CaptureController.Describe(reason, detail));
    }

    private void OnAudioOnlyStopped(StopReason reason, string? detail) =>
        chat.Print("[KittyCast] Audio capture: " + CaptureController.Describe(reason, detail));

    /// <summary>A69: a texture the game cannot open is logged with what the game draws through.</summary>
    private void LogTextureFailure(string which, string message)
    {
        var luid = SharedTextureReceiver.GetAdapterLuid(pi.UiBuilder.DeviceHandle);
        // A84: listing the game's modules took 7.6 s under Wine, on the UI thread; do it in the background.
        _ = Task.Run(() => log.Warning($"{which} picture: {message} Game GPU LUID {luid:X}. Graphics: {GraphicsDiagnostics.Describe()}"));
    }

    private void OnDraw()
    {
        if (receiver is null && pi.UiBuilder.DeviceHandle != 0)
            receiver = new SharedTextureReceiver(pi.UiBuilder.DeviceHandle, m => LogTextureFailure("Preview", m), () => companion.ProcessHandle);
        if (watchReceiver is null && pi.UiBuilder.DeviceHandle != 0)
            watchReceiver = new SharedTextureReceiver(pi.UiBuilder.DeviceHandle, m => LogTextureFailure("Watch", m), () => companion.ProcessHandle);
        try
        {
            EndStuckStop();
            UpdateLive();
        }
        catch (Exception ex)
        {
            log.Error(ex, "Streaming update failed.");
        }
        try
        {
            receiver?.Update(controller.IsActive ? controller.Surface : null);
            // A71: the same for the local preview: ask once per capture session.
            if (receiver is { GpuSharingRefused: true } && controller.Surface is { SessionId: > 0 } previewSurface
                && previewSurface.SessionId != previewMemoryRequestedFor)
            {
                previewMemoryRequestedFor = previewSurface.SessionId;
                companion.Send(new UseCaptureFrameMemory(previewSurface.SessionId));
                log.Information("Preview: the game could not open the shared picture; switching to shared memory.");
            }
            watchReceiver?.Update(watchSurfaceAsCapture);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Preview texture update failed.");
        }
        try
        {
            // Drawn before the plugin windows so Cinema's own UI stays on top of the screens.
            // A watched broadcast takes the screens over; otherwise they show the local capture.
            if (pi.UiBuilder.DeviceHandle != 0)
            {
                var watching = watchReceiver is { ShaderResourceView: not 0 } && watchSurfaceAsCapture is not null;
                var source = watching ? watchReceiver : controller.IsActive ? receiver : null;
                screens.Draw(source?.ShaderResourceView ?? 0, source?.Width ?? 0, source?.Height ?? 0);
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "World screens failed.");
        }
        invites.Draw();
        try
        {
            UpdatePlayer();
        }
        catch (Exception ex)
        {
            log.Error(ex, "Media player update failed.");
        }
        try
        {
            UpdateLiveNow();
        }
        catch (Exception ex)
        {
            log.Error(ex, "Live-now update failed.");
        }
        // Hidden UI / group pose: screens and the capture indicator only.
        var uiHidden = gameGui.GameUiHidden || clientState.IsGPosing;
        if (!uiHidden) windows.Draw();
        if (!uiHidden || config.PlayerWithHiddenUi) playerWindows.Draw();
        overlays.Draw();
    }

    /// <summary>A104/A105: tells the poller whether we're logged in; shows "went live" notifications when allowed.</summary>
    private void UpdateLiveNow()
    {
        poller.LoggedIn = clientState.IsLoggedIn;
        var now = DateTime.UtcNow;
        while (poller.WentLive.TryDequeue(out var key))
        {
            main.RoomWentLive(key); // A158
            if (main.NotifyRoom(key) is not null) notifyGate.WentLive(key, now);
        }
        var watching = live.IsWatching;
        if (main.JoinRoomThatWentLive(PlayState.Busy(condition)) is { } trusted)
        {
            if (watching && trusted.Favorite) chat.Print($"[KittyCast] \"{trusted.Room}\", a room you starred, went live, so you're moving there. Take the star off under My rooms to stop this.");
            else if (watching) chat.Print($"[KittyCast] \"{trusted.Room}\", a room you trust, went live, and the broadcast you were watching has ended, so you're moving there.");
            else
            chat.Print($"[KittyCast] \"{trusted.Room}\" went live, so you're joining it: you trust this room. Turn this off in KittyCast's Settings or under My rooms.");
            log.Information("A trusted room went live; joining it.");
        }
        foreach (var key in notifyGate.TakeReady(PlayState.Busy(condition), now))
        {
            if (main.NotifyRoom(key) is not { } room) continue; // notify turned off or room forgotten meanwhile
            var host = room.Host.Length > 0 ? MainWindow.SafeLabel(room.Host) : "The host";
            var active = notifications.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification
            {
                Title = "KittyCast",
                Content = $"{host} is live in {MainWindow.SafeLabel(room.Room)}.",
                Type = Dalamud.Interface.ImGuiNotification.NotificationType.Info,
                InitialDuration = TimeSpan.FromSeconds(20),
            });
            var code = room.Code;
            active.DrawActions += _ =>
            {
                if (Dalamud.Bindings.ImGui.ImGui.Button("Watch##kittycastNotifyWatch"))
                {
                    main.AcceptInvite(code);
                    active.DismissNow();
                }
            };
            log.Information("A saved room went live; notified the player.");
        }
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "stop":
                if (controller.IsActive || audioOnly.IsActive)
                {
                    var what = audioOnly.IsActive ? "Audio capture" : "Capture";
                    StopCapture();
                    chat.Print($"[KittyCast] {what} stopping.");
                }
                else if (controller.IsStopping || audioOnly.IsStopping)
                {
                    chat.Print("[KittyCast] Still stopping… If it doesn't finish:");
                    foreach (var step in FreezeHelp.Steps.Skip(1)) chat.Print(step);
                }
                else
                {
                    chat.Print("[KittyCast] Nothing is being captured.");
                }
                break;
            case "corner":
            case "pip":
                ToggleCorner();
                break;
            case "player":
                TogglePlayer();
                break;
            case "play":
                PlayerCommand(PlayerButton.Play);
                break;
            case "pause":
                PlayerCommand(PlayerButton.Pause);
                break;
            case "playpause":
                PlayerCommand(PlayerButton.PlayPause);
                break;
            case "next":
                PlayerCommand(PlayerButton.Next);
                break;
            case "prev":
            case "previous":
                PlayerCommand(PlayerButton.Previous);
                break;
            case "settings":
                main.OpenSettings();
                break;
            case "changelog":
            case "whatsnew":
                whatsNew.ShowAll();
                break;
            default:
                ToggleMain();
                break;
        }
    }

    public void Dispose()
    {
        MainWindow.DiagnosticLog = null; // A83
        commands.RemoveHandler(Command);
        commands.RemoveHandler(OldCommand);
        invites.Dispose();
        pi.UiBuilder.Draw -= OnDraw;
        poller.Dispose();
        pi.UiBuilder.OpenMainUi -= ToggleMain;
        pi.UiBuilder.OpenConfigUi -= main.OpenSettings;
        live.StopLive();
        live.StopWatch();
        controller.RequestStop();
        audioOnly.RequestStop();
        companion.MessageReceived -= OnCompanionMessage;
        controller.Stopped -= OnCaptureStopped;
        audioOnly.Stopped -= OnAudioOnlyStopped;
        live.Notice -= OnLiveNotice;
        player.CommandFailed -= OnPlayerCommandFailed;
        companion.Dispose();
        windows.RemoveAllWindows();
        overlays.RemoveAllWindows();
        playerWindows.RemoveAllWindows();
        screens.Dispose();
        receiver?.Dispose();
        receiver = null;
        watchReceiver?.Dispose();
        watchReceiver = null;
    }
}
