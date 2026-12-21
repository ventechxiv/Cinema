using System.Numerics;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A110: the Radio tab: listen to audio-only broadcasts, broadcast sound with no picture (music, DJ sets), and
/// (later) a station. Audio-only sessions follow screen capture's rules: a source and a confirmation to start,
/// the microphone's own confirmation every time, the indicator, the stop paths, and one media session at a time.
/// </summary>
internal sealed partial class MainWindow
{
    private const string RadioConsentPopup = "Start audio capture?###CinemaRadioConsent";
    private const string RadioMicPopup = "Turn on the microphone?###CinemaRadioMic";
    private const string SwitchPopup = "Switch capture?###CinemaSwitch";

    private static readonly (AudioChoice Choice, string Label, string Help)[] RadioChoices =
    [
        (AudioChoice.Desktop, "Everything except FFXIV and KittyCast", "All sound your PC plays, except FFXIV and KittyCast itself, so a broadcast you listen to never loops back."),
        (AudioChoice.Application, "One application", "Only the audio of the application you choose (a music player, DJ software)."),
        (AudioChoice.Off, "Microphone only", "No music, just your microphone."),
    ];

    private static readonly RadioQuality[] RadioQualities = [RadioQuality.Standard, RadioQuality.High, RadioQuality.Studio];

    /// <summary>Microphone wanted for the next audio session. Never saved; asked for again every time.</summary>
    private bool radioMicWanted;
    private bool radioConsentChecked;
    private bool radioMicConsentChecked;
    private bool openRadioConsent;
    private bool openRadioMic;
    private string? radioMessage;
    private string? radioProblem;

    // A111: the question asked before switching between a screen capture and audio only.
    private string? switchQuestion;
    private Action? switchThen;
    private MediaKind switchTo;
    private bool openSwitch;

    private AudioOptions RadioOptions(bool micOn) =>
        RadioAudio.Resolve(config.GetRadioPreferences(micOn), controller.AudioApps, out radioProblem);

    private void DrawRadio()
    {
        if (controller.State is CaptureState.Offline or CaptureState.Connecting)
        {
            DrawCompanionOffline();
            return;
        }
        DrawRadioListen();
        ImGui.Spacing();
        ImGui.Separator();
        DrawRadioBroadcast();
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Theme.Accent, "Station");
        ImGui.TextColored(Theme.Muted, "Coming in a later update: your room as a station, with what's playing now.");
    }

    // ---------------- Listen ----------------

    private void DrawRadioListen()
    {
        ImGui.TextColored(Theme.Accent, "Listen");
        ImGui.PushTextWrapPos(0);
        if (live.IsWatching && live.WatchStatus is { } status)
        {
            var listening = LiveText.Listening(status, SafeLabel(live.WatchRoom ?? ""));
            ImGui.TextColored(Theme.Good, listening is not null ? "♪ " + listening + (status.Broadcaster is { } b ? $" (from {SafeLabel(b)})" : "")
                : status.Broadcaster is { } host ? $"Watching {SafeLabel(host)} in room \"{SafeLabel(live.WatchRoom ?? "")}\"" : $"In room \"{SafeLabel(live.WatchRoom ?? "")}\": waiting for a broadcast…");
            if (status is { HasAudio: true, AudioKbps: > 0 })
                ImGui.TextColored(status.AudioConcealedPercent >= 2 ? Theme.Warn : Theme.Muted, LiveText.AudioHealth(status.AudioKbps, status.AudioConcealedPercent));
            if (ImGui.Button("Leave##radioListen")) live.StopWatch();
            ImGui.SameLine();
        }
        else
        {
            ImGui.TextColored(Theme.Muted, "Join a room on the Watch tab (an invite or a room code). A Radio broadcast plays sound with no picture: the Watch view and the corner screen say \"Listening\".");
        }
        if (ImGui.Button("Open the Watch tab")) showWatchTab = true;
        ImGui.PopTextWrapPos();
    }

    // ---------------- Broadcast ----------------

    private void DrawRadioBroadcast()
    {
        ImGui.TextColored(Theme.Accent, "Broadcast sound only");
        var active = audioOnly.IsActive;
        var levels = active ? audioOnly.Levels : null;

        var current = RadioChoices.FirstOrDefault(c => c.Choice == config.RadioChoice);
        ImGui.SetNextItemWidth(280);
        if (ImGui.BeginCombo("Sound##radio", current.Label ?? RadioChoices[0].Label))
        {
            foreach (var c in RadioChoices)
            {
                if (ImGui.Selectable(c.Label, c.Choice == config.RadioChoice))
                {
                    config.RadioChoice = c.Choice;
                    save();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(c.Help);
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("Refresh##radioAudio")) controller.RefreshAudioSources();

        if (config.RadioChoice == AudioChoice.Application) DrawRadioApplicationPicker();
        if (config.RadioChoice != AudioChoice.Off)
            DrawVolumeRow("radio", config.RadioVolume, config.RadioMuted, v => config.RadioVolume = v, m => config.RadioMuted = m, levels?.Source);

        // Microphone: off by default, its own confirmation every time.
        var micOn = active ? audioOnly.MicLive : radioMicWanted;
        if (ImGui.Checkbox("Microphone##radio", ref micOn))
        {
            if (!active) radioMicWanted = micOn;
            else if (micOn) { radioMicConsentChecked = false; openRadioMic = true; }
            else audioOnly.SetOptions(RadioOptions(micOn: false));
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off by default. Needs its own confirmation every time, and turns off again when the audio capture stops.");
        if (micOn && active) { ImGui.SameLine(); ImGui.TextColored(Theme.Live, "● MIC ON"); }
        ImGui.SameLine();
        DrawMicPicker(false);
        if (micOn)
        {
            DrawVolumeRow("radioMic", config.MicVolume, config.MicMuted, v => config.MicVolume = v, m => config.MicMuted = m, levels?.Mic);
            var ns = config.RadioMicNoiseSuppression;
            if (ImGui.Checkbox("Reduce background noise on the microphone", ref ns)) { config.RadioMicNoiseSuppression = ns; save(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Only the microphone is cleaned up; the music is always sent untouched.");
            var talkOver = config.RadioTalkOver;
            if (ImGui.Checkbox("Talk-over: turn the music down while I speak", ref talkOver)) { config.RadioTalkOver = talkOver; save(); }
            if (config.RadioTalkOver)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(120);
                var depth = config.RadioTalkOverDepthDb;
                if (ImGui.SliderFloat("##radioDuck", ref depth, Ducker.MinDepthDb, Ducker.MaxDepthDb, "-%.0f dB")) config.RadioTalkOverDepthDb = depth;
                if (ImGui.IsItemDeactivatedAfterEdit()) save();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far the music goes down while you talk. It fades down and back up smoothly.");
            }
        }
        if (active && levels is not null)
        {
            ImGui.TextColored(Theme.Muted, "Mix");
            ImGui.SameLine(70);
            DrawMeter(levels.Mix, ImGui.GetContentRegionAvail().X);
        }

        // Quality and the listener estimate.
        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("Quality##radio", RadioAudio.Label(config.RadioQuality)))
        {
            foreach (var q in RadioQualities)
                if (ImGui.Selectable(RadioAudio.Label(q), q == config.RadioQuality)) { config.RadioQuality = q; save(); }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("48 kHz. Listeners hear it in mono for now (A113). Takes effect the next time you go live.");
        var upload = (float)config.RadioUploadMbps;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputFloat("Upload speed (Mbps)##radio", ref upload, 0, 0, "%.1f")) config.RadioUploadMbps = Math.Clamp(upload, 0, 100_000);
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("From a speed test. Only used for the estimate below; never sent anywhere.");
        var listeners = RadioAudio.ListenersFor(config.RadioUploadMbps, config.RadioQuality);
        ImGui.TextColored(Theme.Muted, config.RadioUploadMbps <= 0
            ? "Enter your upload speed to see how many listeners it can carry when you host on this PC."
            : $"About {listeners} listener{(listeners == 1 ? "" : "s")} at {RadioAudio.Label(config.RadioQuality)} when hosting on this PC (each listener gets its own copy).");

        // Keep the running session's volumes, mic device and talk-over in step with the settings.
        var resolved = RadioOptions(micOn: active ? audioOnly.MicLive : radioMicWanted);
        if (active && !resolved.IsSilent && resolved != audioOnly.Options) audioOnly.SetOptions(resolved);
        if (radioProblem is not null) ImGui.TextColored(Theme.Warn, radioProblem);

        ImGui.Spacing();
        var width = ImGui.GetContentRegionAvail().X;
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
            if (ImGui.Button("■  Stop audio", new Vector2(width, 32))) stopCapture();
            ImGui.PopStyleColor(2);
        }
        else
        {
            var canStart = !resolved.IsSilent;
            if (!canStart) ImGui.BeginDisabled();
            ImGui.PushStyleColor(ImGuiCol.Button, Theme.StartButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StartButtonHover);
            if (ImGui.Button("▶  Start audio", new Vector2(width, 32)))
            {
                AskToSwitch(MediaKind.AudioOnly, () =>
                {
                    radioConsentChecked = false;
                    radioMicConsentChecked = false;
                    openRadioConsent = true;
                    controller.RefreshAudioSources();
                });
            }
            ImGui.PopStyleColor(2);
            if (!canStart) ImGui.EndDisabled();
        }
        if (radioMessage is not null) ImGui.TextColored(Theme.Warn, radioMessage);
        else if (!active && audioOnly.LastStopMessage is { } stop) ImGui.TextColored(Theme.Muted, stop);
        ImGui.TextColored(Theme.Muted, "Emergency stop: Ctrl+Shift+F12 (works anywhere) · /kittycast stop");

        DrawRadioGoLive();
        DrawRadioMicModal();
    }

    private void DrawRadioApplicationPicker()
    {
        var apps = controller.AudioApps;
        ImGui.SetNextItemWidth(280);
        var label = string.IsNullOrWhiteSpace(config.RadioApplication) ? "Choose an application…" : SafeLabel(config.RadioApplication);
        if (!ImGui.BeginCombo("Application##radioApp", label)) return;
        if (apps.Count == 0) ImGui.TextColored(Theme.Muted, "No applications have audio open. Start playing something, then Refresh.");
        foreach (var app in apps.Where(a => !a.IsGame))
        {
            var text = SafeLabel(app.ProcessName) + (app.IsPlaying ? "  ♪ playing" : "");
            if (ImGui.Selectable(text + "##radioApp" + app.ProcessId, string.Equals(app.ProcessName, config.RadioApplication, StringComparison.OrdinalIgnoreCase)))
            {
                config.RadioApplication = app.ProcessName;
                save();
            }
        }
        ImGui.EndCombo();
    }

    private void DrawRadioGoLive()
    {
        ImGui.Spacing();
        if (live.IsLive && live.LiveMode == Cinema.Shared.Ipc.LiveMode.AudioOnly)
        {
            var status = live.BroadcastStatus;
            ImGui.TextColored(Theme.Live, live.BroadcastState switch
            {
                LiveState.Live => $"● ON AIR (audio) in room \"{SafeLabel(live.BroadcastRoom ?? "")}\"",
                LiveState.Reconnecting => "● Reconnecting…",
                _ => "Connecting to the server…",
            });
            if (status is { State: LiveState.Live })
            {
                ImGui.TextColored(Theme.Muted, $"{status.Viewers} listening · {(status.AudioKbps > 0 ? $"{status.AudioKbps} kbps sent" : "measuring…")} · {RadioAudio.Label(config.RadioQuality)}");
                DrawViewerNames(status);
            }
            if (status?.Detail is { } detail && detail != "audio only") ImGui.TextColored(Theme.Warn, SafeLabel(detail));
            ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
            if (ImGui.Button("■  Stop broadcast##radio", new Vector2(ImGui.GetContentRegionAvail().X, 30))) live.StopLive();
            ImGui.PopStyleColor(2);
            ImGui.TextColored(Theme.Muted, "Stopping the audio also ends the broadcast.");
            DrawInvite(live.BroadcastRoom ?? config.LiveRoom);
            return;
        }
        if (live.IsLive)
        {
            ImGui.TextColored(Theme.Muted, "You are live with a screen capture (Broadcast tab).");
            return;
        }

        var room = config.LiveRoom;
        ImGui.SetNextItemWidth(220);
        if (ImGui.InputText("Room##radioRoom", ref room, LiveLimits.MaxRoomLength)) config.LiveRoom = room;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        var ready = ServerReady(out var problem);
        if (!ready) ImGui.TextColored(Theme.Muted, problem!);
        var canGo = ready && LiveText.IsRoomName(config.LiveRoom) && audioOnly.ActiveSessionId is not null && !AutoRun.IsWaiting;
        if (!canGo) ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
        if (ImGui.Button("●  Go live (audio)…", new Vector2(ImGui.GetContentRegionAvail().X, 30)))
        {
            goLiveChecked = false;
            goLiveAudioOnly = true;
            openGoLive = true;
        }
        ImGui.PopStyleColor(2);
        if (!canGo) ImGui.EndDisabled();
        if (!audioOnly.IsActive) ImGui.TextColored(Theme.Muted, "Start the audio first; going live shares it. Uses the server and room from the Broadcast tab.");
        if (AutoRun.IsWaiting) ImGui.TextColored(Theme.Warn, "Starting hosting on this PC… " + SafeLabel(hosting.Status?.Detail ?? ""));
        else if (liveMessage is not null) ImGui.TextColored(Theme.Warn, liveMessage);
    }

    /// <summary>The Go live dialog's text for an audio-only broadcast (inside the open popup).</summary>
    private void DrawGoLiveAudioOnly(string host, Uri? uri)
    {
        var options = audioOnly.Options;
        ImGui.TextWrapped($"Everyone who joins room \"{SafeLabel(config.LiveRoom)}\" on {host} will hear:");
        ImGui.Spacing();
        ImGui.BulletText("Sound: " + SafeLabel(RadioAudio.Describe(options, controller.AudioApps)));
        ImGui.TextColored(Theme.Muted, $"    mono, {RadioAudio.Label(config.RadioQuality)}");
        if (audioOnly.MicLive) ImGui.TextColored(Theme.Live, "    including your MICROPHONE");
        ImGui.BulletText("Picture: none");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Warn, "Everything this sound source plays is broadcast, including notification sounds and voices in it.");
        ImGui.TextWrapped("KittyCast does not record. The server only forwards the stream, but anyone listening could record it.");
        if (!config.LiveEasyHost && !LiveText.IsLocal(config.LiveServerUrl) && uri?.Scheme == "ws")
            ImGui.TextColored(Theme.Warn, "This server address is not encrypted (ws://). Use wss:// for servers outside your PC.");
        ImGui.Spacing();
        ImGui.Checkbox("I understand, go live with this sound", ref goLiveChecked);
        ImGui.Spacing();
        if (!goLiveChecked) ImGui.BeginDisabled();
        if (ImGui.Button("Go live", new Vector2(120, 0)))
        {
            ConfirmGoLive();
            ImGui.CloseCurrentPopup();
        }
        if (!goLiveChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
    }

    // ---------------- Dialogs ----------------

    /// <summary>The audio-only consent dialog: worded for sound, with the microphone confirmed separately.</summary>
    private void DrawRadioConsentModal()
    {
        if (openRadioConsent)
        {
            ImGui.OpenPopup(RadioConsentPopup);
            openRadioConsent = false;
        }
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(440, 0), ImGuiCond.Always);
        if (!ImGui.BeginPopupModal(RadioConsentPopup, ref open, ImGuiWindowFlags.NoResize)) return;

        var options = RadioOptions(micOn: false);
        ImGui.TextWrapped("KittyCast will record: " + SafeLabel(RadioAudio.Describe(options, controller.AudioApps)) + ".");
        ImGui.Spacing();
        ImGui.TextWrapped("Starting only shows the sound on the meters: nothing is sent anywhere. Going live is a separate step with its own confirmation.");
        ImGui.TextColored(Theme.Warn, "Everything this source plays is recorded, including notification sounds and voices in it.");
        if (radioMicWanted)
        {
            ImGui.Spacing();
            ImGui.Checkbox($"Also record my microphone ({MicName()})", ref radioMicConsentChecked);
        }
        ImGui.Spacing();
        ImGui.Checkbox("I understand, start recording this sound", ref radioConsentChecked);
        ImGui.Spacing();
        if (!radioConsentChecked) ImGui.BeginDisabled();
        if (ImGui.Button("Start", new Vector2(120, 0)))
        {
            var withMic = radioMicWanted && radioMicConsentChecked;
            var chosen = RadioOptions(micOn: withMic);
            audioOnly.SetOptions(chosen);
            var result = audioOnly.RequestStart(userConsented: radioConsentChecked, micConsented: withMic,
                RadioAudio.Describe(chosen, controller.AudioApps));
            radioMessage = result == StartResult.Sent ? null : Describe(result);
            radioMicWanted = false; // asked for again next time
            ImGui.CloseCurrentPopup();
        }
        if (!radioConsentChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawRadioMicModal()
    {
        if (openRadioMic)
        {
            ImGui.OpenPopup(RadioMicPopup);
            openRadioMic = false;
        }
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(400, 0), ImGuiCond.Always);
        if (!ImGui.BeginPopupModal(RadioMicPopup, ref open, ImGuiWindowFlags.NoResize)) return;
        ImGui.TextWrapped($"Your microphone ({MicName()}) will be recorded{(live.IsLive && live.LiveMode == Cinema.Shared.Ipc.LiveMode.AudioOnly ? " and broadcast at once" : "")}.");
        ImGui.Checkbox("Turn on my microphone", ref radioMicConsentChecked);
        if (!radioMicConsentChecked) ImGui.BeginDisabled();
        if (ImGui.Button("Turn on", new Vector2(120, 0)))
        {
            if (!audioOnly.SetOptions(RadioOptions(micOn: true), micConsented: radioMicConsentChecked))
                radioMessage = "The microphone could not be turned on.";
            ImGui.CloseCurrentPopup();
        }
        if (!radioMicConsentChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    /// <summary>A111: runs <paramref name="then"/> now, or after the player agrees to stop the other media session.</summary>
    private void AskToSwitch(MediaKind wanted, Action then)
    {
        var question = MediaSessions.SwitchQuestion(wanted, controller.IsActive, audioOnly.IsActive);
        if (question is null)
        {
            then();
            return;
        }
        switchQuestion = question;
        switchThen = then;
        switchTo = wanted;
        openSwitch = true;
    }

    private void DrawSwitchModal()
    {
        if (openSwitch)
        {
            ImGui.OpenPopup(SwitchPopup);
            openSwitch = false;
        }
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(400, 0), ImGuiCond.Always);
        if (!ImGui.BeginPopupModal(SwitchPopup, ref open, ImGuiWindowFlags.NoResize)) return;
        ImGui.TextWrapped(switchQuestion ?? "");
        if (live.IsLive) ImGui.TextColored(Theme.Warn, "Your broadcast ends too.");
        ImGui.TextColored(Theme.Muted, "KittyCast captures one thing at a time.");
        ImGui.Spacing();
        if (ImGui.Button("Yes, switch", new Vector2(120, 0)))
        {
            if (switchTo == MediaKind.AudioOnly) controller.RequestStop(); else audioOnly.RequestStop();
            var then = switchThen;
            switchThen = null;
            ImGui.CloseCurrentPopup();
            then?.Invoke();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(120, 0)))
        {
            switchThen = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
}
