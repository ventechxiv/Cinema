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
    private const string DefaultDisplayName = "Cinema user";

    private bool goLiveChecked;
    private bool openGoLive;
    private string? liveMessage;
    private string? watchMessage;
    private bool showSecret;

    private string DisplayName => LiveText.IsDisplayName(config.LiveDisplayName) ? config.LiveDisplayName : DefaultDisplayName;

    /// <summary>Server address and keys are filled in and well-formed.</summary>
    private bool ServerReady(out string? problem)
    {
        if (!LiveText.IsServerUrl(config.LiveServerUrl, out problem)) { problem = "Streaming server: " + problem + " (Settings tab)"; return false; }
        if (string.IsNullOrEmpty(config.LiveApiKey) || string.IsNullOrEmpty(config.LiveApiSecret))
        {
            problem = "Enter your test server's API key and secret in the Settings tab.";
            return false;
        }
        return true;
    }

    /// <summary>Broadcaster and viewer use different identities so one PC can watch its own broadcast.</summary>
    private string? MintToken(string room, bool publish)
    {
        try
        {
            var identity = config.EnsureLiveIdentity() + (publish ? "-pub" : "-sub");
            return DevToken.Mint(config.LiveApiKey, config.LiveApiSecret, room, identity, DisplayName, publish, !publish, DateTimeOffset.UtcNow);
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
                ImGui.TextColored(Theme.Muted, $"{status.Viewers} in the room · {size} · {status.SentFps:0} FPS sent");
            }
            if (status?.Detail is { } detail) ImGui.TextColored(Theme.Warn, MainWindow.SafeLabel(detail));
            if (regionEditor.IsEditing)
                ImGui.TextColored(Theme.Muted, "Viewers keep seeing your saved region until you apply the new one.");

            ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
            if (ImGui.Button("■  Stop broadcast", new Vector2(ImGui.GetContentRegionAvail().X, 30))) live.StopLive();
            ImGui.PopStyleColor(2);
            ImGui.TextColored(Theme.Muted, "Stopping the capture also ends the broadcast.");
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

        var canGo = ready && roomOk && controller.IsActive && controller.ActiveSessionId is not null;
        if (!canGo) ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
        if (ImGui.Button("●  Go live…", new Vector2(ImGui.GetContentRegionAvail().X, 30)))
        {
            goLiveChecked = false;
            openGoLive = true;
        }
        ImGui.PopStyleColor(2);
        if (!canGo) ImGui.EndDisabled();
        if (liveMessage is not null) ImGui.TextColored(Theme.Warn, liveMessage);
        else if (live.BroadcastStatus is { State: LiveState.Failed or LiveState.Off } last && last.Detail is { } why)
            ImGui.TextColored(Theme.Muted, MainWindow.SafeLabel(why));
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
        var host = Uri.TryCreate(config.LiveServerUrl.Trim(), UriKind.Absolute, out var uri) ? uri.Authority : "?";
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
        ImGui.TextWrapped("Cinema does not record. The server only forwards the stream, but anyone watching could record their own screen.");
        if (!LiveText.IsLocal(config.LiveServerUrl) && uri?.Scheme == "ws")
            ImGui.TextColored(Theme.Warn, "This server address is not encrypted (ws://). Use wss:// for servers outside your PC.");
        ImGui.Spacing();
        ImGui.Checkbox("I understand, go live", ref goLiveChecked);
        ImGui.Spacing();
        if (!goLiveChecked) ImGui.BeginDisabled();
        if (ImGui.Button("Go live", new Vector2(120, 0)))
        {
            var token = MintToken(config.LiveRoom, publish: true);
            var result = token is null
                ? GoLiveResult.InvalidSettings
                : live.RequestGoLive(goLiveChecked, controller.ActiveSessionId, config.LiveServerUrl, token, config.LiveRoom, LiveVideo(), region, audio is not null);
            liveMessage = result == GoLiveResult.Sent ? null : Describe(result);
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

            var volume = config.WatchVolume;
            var muted = config.WatchMuted;
            DrawVolumeRow("watch", volume, muted, v => config.WatchVolume = v, m => config.WatchMuted = m, null);
            if (volume != config.WatchVolume || muted != config.WatchMuted)
            {
                live.SetWatchVolume(config.WatchVolume, config.WatchMuted);
                save();
            }
            if (status is { HasAudio: false } && status.Broadcaster is not null) ImGui.TextColored(Theme.Muted, "This broadcast has no sound.");

            if (ImGui.Button("Leave", new Vector2(ImGui.GetContentRegionAvail().X, 30))) live.StopWatch();
            ImGui.TextColored(Theme.Muted, "While you watch, your world screens show this broadcast instead of your own preview.");
            return;
        }

        var room = config.WatchRoom;
        ImGui.SetNextItemWidth(220);
        if (ImGui.InputText("Room##watchRoom", ref room, LiveLimits.MaxRoomLength)) config.WatchRoom = room;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        var roomOk = LiveText.IsRoomName(config.WatchRoom);
        var ready = ServerReady(out var problem);
        if (!ready) ImGui.TextColored(Theme.Muted, problem!);

        if (!ready || !roomOk) ImGui.BeginDisabled();
        if (ImGui.Button("Join", new Vector2(ImGui.GetContentRegionAvail().X, 30)))
        {
            var token = MintToken(config.WatchRoom, publish: false);
            var result = token is null
                ? WatchResult.InvalidSettings
                : live.RequestWatch(config.LiveServerUrl, token, config.WatchRoom, AudioResolver.ClampVolume(config.WatchVolume), config.WatchMuted);
            watchMessage = result switch
            {
                WatchResult.Sent => null,
                WatchResult.NotConnected => "The capture companion is not connected.",
                WatchResult.AlreadyWatching => "Already watching.",
                _ => "The server address, keys or room name are not valid.",
            };
        }
        if (!ready || !roomOk) ImGui.EndDisabled();
        if (watchMessage is not null) ImGui.TextColored(Theme.Warn, watchMessage);
        else if (live.WatchStatus is { State: LiveState.Failed or LiveState.Off, Detail: { } why }) ImGui.TextColored(Theme.Muted, MainWindow.SafeLabel(why));
        ImGui.Spacing();
        ImGui.TextWrapped("Joining sends nothing from your PC: watching only receives. Others in the room see your display name "
            + $"(\"{DisplayName}\", set in Settings), never your character name.");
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
            var text = !live.IsWatching ? "Enter a room and press Join."
                : live.WatchStatus?.Broadcaster is null ? "Waiting for a broadcast…"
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
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Theme.Accent, "Streaming server (testing)");
        ImGui.TextWrapped("Cinema has no built-in server. For now, point it at your own LiveKit test server (see SELF_HOSTING.md).");

        var url = config.LiveServerUrl;
        ImGui.SetNextItemWidth(300);
        if (ImGui.InputTextWithHint("Server address##liveUrl", "ws://127.0.0.1:7880", ref url, LiveLimits.MaxUrlLength)) config.LiveServerUrl = url;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        if (config.LiveServerUrl.Length > 0 && !LiveText.IsServerUrl(config.LiveServerUrl, out var urlProblem))
            ImGui.TextColored(Theme.Warn, urlProblem!);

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

        if (ImGui.SmallButton("Use local dev-server keys"))
        {
            // `livekit-server --dev` always uses these well-known keys; they only work on such a server.
            config.LiveApiKey = "devkey";
            config.LiveApiSecret = "secret";
            if (config.LiveServerUrl.Length == 0) config.LiveServerUrl = "ws://127.0.0.1:7880";
            save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Fills in the keys a LiveKit server started with --dev uses.");
        ImGui.TextColored(Theme.Warn, "Whoever has these keys can control that server. Only use keys of a test server you run yourself.");
        ImGui.TextColored(Theme.Muted, "They are stored unencrypted in Cinema's settings file. Later versions will not need them.");

        var name = config.LiveDisplayName;
        ImGui.SetNextItemWidth(200);
        if (ImGui.InputTextWithHint("Display name##liveName", DefaultDisplayName, ref name, LiveLimits.MaxNameLength)) config.LiveDisplayName = name;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        ImGui.TextColored(Theme.Muted, "Shown to others in the room. Your character name is never sent.");

        var hardware = config.LiveHardwareEncoder;
        if (ImGui.Checkbox("Encode on the graphics card (recommended)##liveHw", ref hardware))
        {
            config.LiveHardwareEncoder = hardware;
            save();
        }
        ImGui.TextColored(Theme.Muted, "Uses the graphics card's video encoder, which barely affects the game's frame rate. "
            + "If it can't be used, Cinema encodes on the processor instead. Applies from the next Go live.");
    }
}
