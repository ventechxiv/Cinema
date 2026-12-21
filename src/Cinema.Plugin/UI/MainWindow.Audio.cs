using System.Numerics;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>Audio section of Share: source audio choice, microphone (own consent), volume, mute, meters.</summary>
internal sealed partial class MainWindow
{
    private const string MicConsentPopup = "Turn on the microphone?###CinemaMicConsent";
    /// <summary>A119: what happens to the microphone, the same words in every dialog that asks for it.</summary>
    private const string MicGoesWhere = "While you're live, your microphone is sent to everyone in the room. When you're not live, it stays on this PC.";
    private const float MeterFloorDb = -60f;

    /// <summary>Microphone wanted for the next capture. Session-only (never saved), reset after each start.</summary>
    private bool micWanted;
    private bool micConsentChecked;
    private bool openMicConsent;
    private bool audioListRequested;
    private string? audioProblem;
    private IReadOnlyList<AudioAppInfo>? lastAudioApps;

    private static readonly (AudioChoice Choice, string Label, string Help)[] Choices =
    [
        (AudioChoice.Automatic, "Automatic (match the source)", "A window: that application's audio only. A monitor: everything your PC plays except FFXIV."),
        (AudioChoice.Desktop, "Everything except FFXIV", "All sound your PC plays, except FFXIV and KittyCast themselves (so viewers don't hear an echo)."),
        (AudioChoice.Application, "One application", "Only the audio of the application you choose."),
        (AudioChoice.Off, "No audio", "Capture the picture only."),
    ];

    /// <summary>Options for a source. Mic: <paramref name="micOn"/> if given, otherwise whatever the live capture has.</summary>
    private CaptureOptions OptionsFor(CaptureSourceInfo? source, bool? micOn = null)
    {
        var audio = AudioResolver.Resolve(config.GetAudioPreferences(micOn ?? controller.MicLive), source, controller.AudioApps, out audioProblem);
        var options = config.ToCaptureOptions(source, audio);
        return regionEditor.IsEditing ? options with { Region = null } : options;
    }

    private void ApplyAudioChange()
    {
        save();
        controller.SetOptions(OptionsFor(SelectedSource));
    }

    private void DrawAudio()
    {
        if (!audioListRequested)
        {
            audioListRequested = true;
            controller.RefreshAudioSources();
        }

        ImGui.TextColored(Theme.Accent, "Audio");
        var levels = controller.Levels;
        var active = controller.IsActive;

        // --- Source audio ---
        var current = Choices.FirstOrDefault(c => c.Choice == config.AudioChoice);
        ImGui.SetNextItemWidth(260);
        if (ImGui.BeginCombo("Sound", current.Label ?? "?"))
        {
            foreach (var c in Choices)
            {
                if (ImGui.Selectable(c.Label, c.Choice == config.AudioChoice))
                {
                    config.AudioChoice = c.Choice;
                    ApplyAudioChange();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(c.Help);
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (Theme.Button("Refresh##audio")) controller.RefreshAudioSources();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Refresh the list of applications with audio and microphones.");

        if (config.AudioChoice == AudioChoice.Application) DrawApplicationPicker();
        if (config.AudioChoice != AudioChoice.Off)
        {
            DrawVolumeRow("source", config.AudioVolume, config.AudioMuted, v => config.AudioVolume = v, m => config.AudioMuted = m,
                active ? levels?.Source : null);
        }
        // Resolve once per frame so the problem text is current. If the app list changed during a capture
        // (e.g. the chosen application started playing and the user pressed Refresh), apply it now.
        var resolved = OptionsFor(SelectedSource);
        if (!ReferenceEquals(lastAudioApps, controller.AudioApps))
        {
            lastAudioApps = controller.AudioApps;
            if (active) controller.SetOptions(resolved);
        }
        if (audioProblem is not null) ImGui.TextColored(Theme.Warn, audioProblem);

        // --- Microphone ---
        ImGui.Spacing();
        var micOn = active ? controller.MicLive : micWanted;
        if (ImGui.Checkbox("Microphone", ref micOn))
        {
            if (!active) micWanted = micOn; // asked for separately when starting
            else if (micOn) { micConsentChecked = false; openMicConsent = true; }
            else controller.SetOptions(OptionsFor(SelectedSource, micOn: false));
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off by default. Needs its own confirmation every time, and turns off again when the capture stops.");
        if (micOn && active) { ImGui.SameLine(); ImGui.TextColored(Theme.Live, "● MIC ON"); }
        ImGui.SameLine();
        DrawMicPicker(active);
        if (micOn || active && controller.MicLive)
        {
            DrawVolumeRow("mic", config.MicVolume, config.MicMuted, v => config.MicVolume = v, m => config.MicMuted = m,
                active ? levels?.Mic : null);
        }

        if (active && levels is not null)
        {
            ImGui.TextColored(Theme.Muted, "Mix");
            ImGui.SameLine(70);
            DrawMeter(levels.Mix, ImGui.GetContentRegionAvail().X);
        }
        DrawMicConsentModal();
    }

    private void DrawApplicationPicker()
    {
        var apps = controller.AudioApps;
        ImGui.SetNextItemWidth(260);
        var label = string.IsNullOrWhiteSpace(config.AudioApplication) ? "Choose an application…" : SafeLabel(AppNames.Label(config.AudioApplication));
        if (ImGui.BeginCombo("Application##audioApp", label))
        {
            if (ImGui.IsWindowAppearing()) controller.RefreshAudioSources(); // A128: always current when opened
            if (apps.Count == 0) ImGui.TextColored(Theme.Muted, "Nothing to choose from yet. Open your browser or music player, then press Refresh.");
            foreach (var app in apps)
            {
                var text = SafeLabel(AppNames.Label(app.ProcessName)) + (app.IsPlaying ? "  ♪ playing" : "") + (app.IsGame ? "  [this game]" : "");
                if (ImGui.Selectable(text + "##app" + app.ProcessId, string.Equals(app.ProcessName, config.AudioApplication, StringComparison.OrdinalIgnoreCase)))
                {
                    config.AudioApplication = app.ProcessName;
                    ApplyAudioChange();
                }
            }
            ImGui.EndCombo();
        }
        DrawBrowserNote(config.AudioApplication);
    }

    /// <summary>A128: a browser is captured whole, so say which sound that includes.</summary>
    private static void DrawBrowserNote(string? application)
    {
        if (AppNames.IsBrowser(application))
            ImGui.TextColored(Theme.Muted, "Shares the sound of every tab in this browser, so close or mute the ones you don't want heard.");
    }

    private void DrawMicPicker(bool active)
    {
        var mics = controller.Microphones;
        var selected = mics.FirstOrDefault(m => m.Id == config.MicDeviceId);
        var defaultMic = mics.FirstOrDefault(m => m.IsDefault);
        var label = selected is not null ? SafeLabel(selected.Name)
            : "Default" + (defaultMic is null ? "" : $" ({SafeLabel(defaultMic.Name)})");
        ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X));
        if (ImGui.BeginCombo("##micDevice", label))
        {
            if (ImGui.Selectable("Default microphone", config.MicDeviceId is null))
            {
                config.MicDeviceId = null;
                ApplyAudioChange();
            }
            foreach (var m in mics)
            {
                if (ImGui.Selectable(SafeLabel(m.Name) + "##mic" + m.Id, m.Id == config.MicDeviceId))
                {
                    config.MicDeviceId = m.Id;
                    ApplyAudioChange();
                }
            }
            ImGui.EndCombo();
        }
        if (active && ImGui.IsItemHovered()) ImGui.SetTooltip("Changing the device while the microphone is on switches to it immediately.");
    }

    private void DrawVolumeRow(string id, float volume, bool muted, Action<float> setVolume, Action<bool> setMuted, AudioMeterReading? meter)
    {
        var percent = (int)MathF.Round(volume * 100);
        ImGui.SetNextItemWidth(160);
        if (ImGui.SliderInt($"##vol{id}", ref percent, 0, (int)(AudioLimits.MaxVolume * 100), "%d%%"))
        {
            setVolume(percent / 100f);
            controller.SetOptions(OptionsFor(SelectedSource)); // live while dragging
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) save(); // write the config once, not every frame of the drag
        ImGui.SameLine();
        var m = muted;
        if (ImGui.Checkbox($"Mute##{id}", ref m))
        {
            setMuted(m);
            ApplyAudioChange();
        }
        ImGui.SameLine();
        DrawMeter(meter, ImGui.GetContentRegionAvail().X);
    }

    /// <summary>Horizontal meter: RMS bar, peak tick, −60…0 dBFS.</summary>
    private static void DrawMeter(AudioMeterReading? meter, float width)
    {
        var height = ImGui.GetFrameHeight() * 0.6f;
        var pos = ImGui.GetCursorScreenPos() + new Vector2(0, (ImGui.GetFrameHeight() - height) / 2);
        width = Math.Max(40, width);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(Theme.PreviewBg), 3f);
        if (meter is { Active: true })
        {
            float Frac(float db) => Math.Clamp((db - MeterFloorDb) / -MeterFloorDb, 0f, 1f);
            var rms = Frac(meter.RmsDb);
            var peak = Frac(meter.PeakDb);
            var color = meter.PeakDb >= -1f ? Theme.Live : meter.PeakDb >= -9f ? Theme.Warn : Theme.Good;
            draw.AddRectFilled(pos, pos + new Vector2(width * rms, height), ImGui.GetColorU32(color), 3f);
            var x = pos.X + width * peak;
            draw.AddLine(new Vector2(x, pos.Y), new Vector2(x, pos.Y + height), ImGui.GetColorU32(color), 2f);
        }
        ImGui.Dummy(new Vector2(width, ImGui.GetFrameHeight()));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(meter is { Active: true } ? $"Peak {meter.PeakDb:0.0} dBFS · RMS {meter.RmsDb:0.0} dBFS" : "No signal (not capturing, or nothing playing)");
    }

    private void DrawMicConsentModal()
    {
        if (openMicConsent)
        {
            ImGui.OpenPopup(MicConsentPopup);
            openMicConsent = false;
        }
        if (!BeginDialog(MicConsentPopup, 420)) return;
        ImGui.TextWrapped($"KittyCast will capture your microphone: {MicName()}.");
        ImGui.Spacing();
        ImGui.TextWrapped(MicGoesWhere + " It turns off when the capture stops.");
        if (live.IsLive) ImGui.TextColored(Theme.Warn, "You are live now: the room hears you as soon as you turn it on.");
        ImGui.Spacing();
        ImGui.Checkbox("Turn on my microphone", ref micConsentChecked);
        ImGui.Spacing();
        if (!micConsentChecked) ImGui.BeginDisabled();
        if (Theme.Button("Turn on", new Vector2(120, 0)))
        {
            if (!controller.SetOptions(OptionsFor(SelectedSource, micOn: true), micConsented: micConsentChecked))
                startMessage = "The microphone could not be turned on.";
            ImGui.CloseCurrentPopup();
        }
        if (!micConsentChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (Theme.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
        EndDialog();
    }

    private string MicName()
    {
        var mics = controller.Microphones;
        var m = mics.FirstOrDefault(x => x.Id == config.MicDeviceId) ?? mics.FirstOrDefault(x => x.IsDefault);
        return m is null ? "the default microphone" : SafeLabel(m.Name);
    }

    /// <summary>Audio lines for the start-capture consent dialog. Returns whether the mic was requested.</summary>
    private bool DrawConsentAudio(CaptureSourceInfo? source)
    {
        var options = OptionsFor(source, micOn: false);
        ImGui.TextWrapped("Sound: " + AudioResolver.Describe(options.Audio, source, controller.AudioApps) + ".");
        if (audioProblem is not null) ImGui.TextColored(Theme.Warn, audioProblem);
        if (!micWanted) return false;
        ImGui.Spacing();
        ImGui.Checkbox($"Also capture my microphone ({MicName()})", ref micConsentChecked);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Separate permission. Leave unticked to start without the microphone.");
        ImGui.TextWrapped(MicGoesWhere);
        return true;
    }
}
