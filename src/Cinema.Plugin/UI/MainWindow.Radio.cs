using System.Numerics;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A110 (Radio): Share's "Sound only": broadcast sound with no picture (music, DJ sets). Listening is on Home.
/// Audio-only sessions follow screen capture's rules: a source and a confirmation to start,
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
        (AudioChoice.Application, "One application (browser, music player…)", "Only the sound of the application you choose, for example YouTube in your browser, a music player or DJ software."),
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

    /// <summary>A155: changes the running sound and what the indicator says is captured, together.</summary>
    private bool SetRunningRadio(AudioOptions options, bool micConsented = false) =>
        audioOnly.SetOptions(options, micConsented, RadioAudio.Describe(options, controller.AudioApps));

    // ---------------- Broadcast ----------------

    private void DrawRadioBroadcast()
    {
        Card("radioSound", DrawRadioSound);
        Card("radioLive", DrawRadioGoLive);
        DrawRadioMicModal();
    }

    private void DrawRadioSound()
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
        if (Theme.Button("Refresh##radioAudio")) controller.RefreshAudioSources();

        if (config.RadioChoice == AudioChoice.Application) DrawRadioApplicationPicker();
        if (config.RadioChoice != AudioChoice.Off)
            DrawVolumeRow("radio", config.RadioVolume, config.RadioMuted, v => config.RadioVolume = v, m => config.RadioMuted = m, levels?.Source);

        // Microphone: off by default, its own confirmation every time.
        var micOn = active ? audioOnly.MicLive : radioMicWanted;
        if (ImGui.Checkbox("Microphone##radio", ref micOn))
        {
            if (!active) radioMicWanted = micOn;
            else if (micOn) { radioMicConsentChecked = false; openRadioMic = true; }
            else SetRunningRadio(RadioOptions(micOn: false));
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
        var listeners = RadioAudio.ListenersFor(config.RadioUploadMbps, config.RadioQuality, !config.RadioSaveUpload);
        ImGui.TextColored(Theme.Muted, config.RadioUploadMbps <= 0
            ? "Enter your upload speed to see how many listeners it can carry when you host on this PC."
            : $"About {listeners} listener{(listeners == 1 ? "" : "s")} at {RadioAudio.Label(config.RadioQuality)} when hosting on this PC (each gets its own copy, about {RadioAudio.PerListenerKbps(config.RadioQuality, !config.RadioSaveUpload)} kbps).");

        // Keep the running session's volumes, mic device and talk-over in step with the settings.
        var resolved = RadioOptions(micOn: active ? audioOnly.MicLive : radioMicWanted);
        if (active && !resolved.IsSilent && resolved != audioOnly.Options) SetRunningRadio(resolved);
        if (radioProblem is not null) ImGui.TextColored(Theme.Warn, radioProblem);

        ImGui.Spacing();
        if (active)
        {
            if (Theme.StopWide("■  Stop audio")) stopCapture();
        }
        else
        {
            var canStart = !resolved.IsSilent && !controller.IsStopping && !audioOnly.IsStopping;
            if (!canStart) ImGui.BeginDisabled();
            if (Theme.MainButton("▶  Start audio"))
            {
                AskToSwitch(MediaKind.AudioOnly, () =>
                {
                    radioConsentChecked = false;
                    radioMicConsentChecked = false;
                    openRadioConsent = true;
                    controller.RefreshAudioSources();
                });
            }
            if (!canStart) ImGui.EndDisabled();
        }
        if (radioMessage is not null) ImGui.TextColored(Theme.Warn, radioMessage);
        else if (!active && audioOnly.LastStopMessage is { } stop) ImGui.TextColored(Theme.Muted, stop);
        ImGui.TextColored(Theme.Muted, "Emergency stop: Ctrl+Shift+F12 (works anywhere) · /kittycast stop");
    }

    /// <summary>A121: Settings, Advanced: sound-only broadcasts without redundant audio.</summary>
    private void DrawRadioUploadSettings()
    {
        ImGui.TextColored(Theme.Accent, "Sound only");
        var saveUpload = config.RadioSaveUpload;
        if (ImGui.Checkbox("Save upload (no redundant audio)##radioSave", ref saveUpload)) { config.RadioSaveUpload = saveUpload; save(); }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Upload for each listener, off / on:\n"
                + string.Join("\n", RadioQualities.Select(q => $"{RadioAudio.Label(q)}: about {RadioAudio.PerListenerKbps(q, red: true)} / {RadioAudio.PerListenerKbps(q, red: false)} kbps")));
        }
        ImGui.TextColored(Theme.Muted, "Normally every bit of sound is sent twice, to cover short network losses. Turning this on sends it once: "
            + "about half the upload, but losses are more likely to be heard. Only for Sound only; applies from the next Go live.");
    }

    private void DrawRadioApplicationPicker()
    {
        var apps = controller.AudioApps;
        ImGui.SetNextItemWidth(280);
        var label = string.IsNullOrWhiteSpace(config.RadioApplication) ? "Choose an application…" : SafeLabel(AppNames.Label(config.RadioApplication));
        if (!ImGui.BeginCombo("Application##radioApp", label))
        {
            DrawBrowserNote(config.RadioApplication);
            return;
        }
        if (ImGui.IsWindowAppearing()) controller.RefreshAudioSources(); // A128: always current when opened
        if (apps.Count == 0) ImGui.TextColored(Theme.Muted, "Nothing to choose from yet. Open your browser or music player, then press Refresh.");
        foreach (var app in apps.Where(a => !a.IsGame))
        {
            var text = SafeLabel(AppNames.Label(app.ProcessName)) + (app.IsPlaying ? "  ♪ playing" : "");
            if (ImGui.Selectable(text + "##radioApp" + app.ProcessId, string.Equals(app.ProcessName, config.RadioApplication, StringComparison.OrdinalIgnoreCase)))
            {
                config.RadioApplication = app.ProcessName;
                save();
            }
        }
        ImGui.EndCombo();
        DrawBrowserNote(config.RadioApplication);
    }

    private void DrawRadioGoLive()
    {
        ImGui.TextColored(Theme.Accent, "Go live");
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
                ImGui.TextColored(Theme.Muted, $"{status.Viewers} listening"
                    + (config.ShowAdvanced ? $" · {(status.AudioKbps > 0 ? $"{status.AudioKbps} kbps sent" : "measuring…")} · {RadioAudio.Label(config.RadioQuality)}" : ""));
                DrawViewerNames(status);
            }
            if (status?.Detail is { } detail && detail != "audio only") ImGui.TextColored(Theme.Warn, SafeLabel(detail));
            if (Theme.StopWide("■  Stop broadcast##radio")) live.StopLive();
            ImGui.TextColored(Theme.Muted, "Stopping the audio also ends the broadcast.");
            DrawInvite(live.BroadcastRoom ?? config.LiveRoom);
            return;
        }
        if (live.IsLive)
        {
            ImGui.TextColored(Theme.Muted, "You are live with a screen capture (Screen + sound, above).");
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
        if (Theme.MainButton("●  Go live (audio)…"))
        {
            AskGoLive(audioOnlyBroadcast: true);
        }
        if (!canGo) ImGui.EndDisabled();
        if (!audioOnly.IsActive) ImGui.TextColored(Theme.Muted, "Start the audio first; going live shares it. It uses the same server and room as Screen + sound.");
        if (AutoRun.IsWaiting) ImGui.TextColored(Theme.Warn, "Starting hosting on this PC… " + SafeLabel(hosting.Status?.Detail ?? ""));
        else if (liveMessage is not null)
        {
            ImGui.TextColored(Theme.Warn, liveMessage);
            OfferCloud(liveMessage, "radio"); // A175
        }
        else if (live.BroadcastStatus is { State: LiveState.Failed or LiveState.Off } last && last.Detail is { } why && why != "audio only")
            ImGui.TextColored(Theme.Warn, SafeLabel(LiveText.Explain(why, watching: false)));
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
        ImGui.TextWrapped("KittyCast does not record. The server only forwards the stream, but anyone listening could record what they hear.");
        if (!config.LiveEasyHost && !LiveText.IsLocal(config.LiveServerUrl) && uri?.Scheme == "ws")
            ImGui.TextColored(Theme.Warn, "This server address is not encrypted (ws://). Use wss:// for servers outside your PC.");
        ImGui.Spacing();
        ImGui.Checkbox("I understand, go live with this sound", ref goLiveChecked);
        ImGui.Spacing();
        if (!goLiveChecked) ImGui.BeginDisabled();
        if (Theme.Button("Go live", new Vector2(120, 0)))
        {
            ConfirmGoLive();
            ImGui.CloseCurrentPopup();
        }
        if (!goLiveChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (Theme.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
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
        if (!BeginDialog(RadioConsentPopup, 440)) return;

        var options = RadioOptions(micOn: false);
        ImGui.TextWrapped("KittyCast will capture: " + SafeLabel(RadioAudio.Describe(options, controller.AudioApps)) + ".");
        ImGui.Spacing();
        ImGui.TextWrapped("Starting only shows the sound on the meters: nothing is sent anywhere. Going live is a separate step with its own confirmation.");
        ImGui.TextColored(Theme.Warn, "Everything this source plays will be captured, including notification sounds and voices in it.");
        if (radioMicWanted)
        {
            ImGui.Spacing();
            ImGui.Checkbox($"Also capture my microphone ({MicName()})", ref radioMicConsentChecked);
            ImGui.TextWrapped(MicGoesWhere);
        }
        ImGui.Spacing();
        ImGui.Checkbox("I understand, start capturing this sound", ref radioConsentChecked);
        ImGui.Spacing();
        if (!radioConsentChecked) ImGui.BeginDisabled();
        if (Theme.Button("Start", new Vector2(120, 0)))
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
        if (Theme.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
        EndDialog();
    }

    private void DrawRadioMicModal()
    {
        if (openRadioMic)
        {
            ImGui.OpenPopup(RadioMicPopup);
            openRadioMic = false;
        }
        if (!BeginDialog(RadioMicPopup, 400)) return;
        ImGui.TextWrapped($"Your microphone ({MicName()}) will be captured{(live.IsLive && live.LiveMode == Cinema.Shared.Ipc.LiveMode.AudioOnly ? " and shared at once" : "")}.");
        ImGui.TextWrapped(MicGoesWhere + " It turns off when the audio stops.");
        ImGui.Checkbox("Turn on my microphone", ref radioMicConsentChecked);
        if (!radioMicConsentChecked) ImGui.BeginDisabled();
        if (Theme.Button("Turn on", new Vector2(120, 0)))
        {
            if (!SetRunningRadio(RadioOptions(micOn: true), micConsented: radioMicConsentChecked))
                radioMessage = "The microphone could not be turned on.";
            ImGui.CloseCurrentPopup();
        }
        if (!radioMicConsentChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (Theme.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
        EndDialog();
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
        if (!BeginDialog(SwitchPopup, 400)) return;
        ImGui.TextWrapped(switchQuestion ?? "");
        if (live.IsLive) ImGui.TextColored(Theme.Warn, "Your broadcast ends too.");
        ImGui.TextColored(Theme.Muted, "KittyCast captures one thing at a time.");
        ImGui.Spacing();
        if (Theme.Button("Yes, switch", new Vector2(120, 0)))
        {
            if (switchTo == MediaKind.AudioOnly) controller.RequestStop(); else audioOnly.RequestStop();
            var then = switchThen;
            switchThen = null;
            ImGui.CloseCurrentPopup();
            then?.Invoke();
        }
        ImGui.SameLine();
        if (Theme.Button("Cancel", new Vector2(120, 0)))
        {
            switchThen = null;
            ImGui.CloseCurrentPopup();
        }
        EndDialog();
    }
}
