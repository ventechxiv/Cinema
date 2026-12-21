using System.Numerics;
using Cinema.Plugin.Companion;
using Cinema.Plugin.Rendering;
using Cinema.Plugin.Screens;
using Cinema.Shared.Broadcast;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

internal sealed partial class MainWindow : Window
{
    private const string ConsentPopup = "Start capture?###CinemaConsent";

    private readonly CaptureController controller;
    private readonly LiveController live;
    private readonly Func<SharedTextureReceiver?> watchReceiver;
    private readonly CompanionClient companion;
    private readonly Func<SharedTextureReceiver?> receiver;
    private readonly ScreenService screens;
    private readonly Configuration config;
    private readonly Action save;
    private readonly Action startCompanion;
    private readonly Action stopCapture;
    private readonly Cinema.Shared.Hosting.HostController hosting;
    private readonly AudioOnlyController audioOnly; // A110: Radio

    private readonly RegionEditor regionEditor = new();
    private volatile bool restarting;
    private bool consentChecked;
    private bool openConsent;
    private string? startMessage;

    public MainWindow(CaptureController controller, LiveController live, CompanionClient companion, Func<SharedTextureReceiver?> receiver,
        Func<SharedTextureReceiver?> watchReceiver, ScreenService screens,
        Configuration config, Action save, Action startCompanion, Action stopCapture, Cinema.Shared.Hosting.HostController hosting,
        AudioOnlyController audioOnly)
        : base("KittyCast###CinemaMain")
    {
        this.controller = controller;
        this.live = live;
        this.watchReceiver = watchReceiver;
        this.companion = companion;
        this.receiver = receiver;
        this.screens = screens;
        this.config = config;
        this.save = save;
        this.startCompanion = startCompanion;
        this.stopCapture = stopCapture;
        this.hosting = hosting;
        this.audioOnly = audioOnly;
        Size = new Vector2(560, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 420), MaximumSize = new Vector2(4000, 4000) };
    }

    public override void OnOpen() => startCompanion();

    public override void Draw()
    {
        DrawHeader();
        if (!ImGui.BeginTabBar("##cinemaTabs")) return;
        if (ImGui.BeginTabItem("Home")) { DrawHome(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Broadcast")) { DrawBroadcast(); ImGui.EndTabItem(); }
        // A78: an accepted invite brings the Watch tab forward once.
        var watchFlags = showWatchTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        showWatchTab = false;
        if (ImGui.BeginTabItem("Watch", watchFlags)) { DrawWatch(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Screens")) { DrawScreens(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Radio")) { DrawRadio(); ImGui.EndTabItem(); } // A110
        if (ImGui.BeginTabItem("Community")) { DrawCommunity(); ImGui.EndTabItem(); } // A101
        if (ImGui.BeginTabItem("Settings")) { DrawSettings(); ImGui.EndTabItem(); }
        ImGui.EndTabBar();
        DrawConsentModal();
        DrawRadioConsentModal(); // A110
        DrawSwitchModal();       // A111
        DrawGoLiveModal();
    }

    private void DrawHeader()
    {
        ImGui.TextColored(Theme.Accent, "KittyCast");
        ImGui.SameLine();
        ImGui.TextColored(Theme.Muted, "· early build (capture, world screens, test streaming)");
        var state = controller.State;
        var (label, color) = state switch
        {
            CaptureState.Capturing => ("● CAPTURING", Theme.Live),
            CaptureState.Starting => ("● STARTING", Theme.Warn),
            CaptureState.Idle => ("Ready", Theme.Good),
            CaptureState.Connecting => ("Connecting…", Theme.Warn),
            _ => ("Offline", Theme.Muted),
        };
        if (audioOnly.IsActive) (label, color) = ("● AUDIO", Theme.Live);
        if (live.IsLive) (label, color) = live.LiveMode == Cinema.Shared.Ipc.LiveMode.AudioOnly ? ("● ON AIR (audio)", Theme.Live) : ("● LIVE", Theme.Live);
        else if (live.IsWatching) (label, color) = ("Watching", Theme.Good);
        ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.CalcTextSize(label).X);
        ImGui.TextColored(color, label);
    }

    // ---------------- Home ----------------

    private void DrawHome()
    {
        ImGui.Spacing();
        ImGui.TextWrapped("KittyCast brings screen sharing, watch parties and virtual screens into FFXIV. This build captures a monitor or window, shows it in game, and can stream it through your own test server.");
        ImGui.Spacing();
        if (controller.IsActive)
        {
            ImGui.TextColored(Theme.Live, "You are capturing: " + (controller.ActiveSource?.Name ?? "?"));
            if (ImGui.Button("Stop capture")) stopCapture();
        }
        else
        {
            ImGui.TextColored(Theme.Muted, "Nothing is being captured.");
        }
        // A80: who is here, front and centre.
        // A91: the host is listed too, first.
        if (live.IsLive && live.BroadcastStatus is { State: LiveState.Live } liveStatus)
            DrawPeople($"In your room \"{SafeLabel(live.BroadcastRoom ?? "")}\"", liveStatus.ViewerNames ?? [], liveStatus.Viewers, DisplayName, hostIsYou: true);
        if (live.IsWatching && live.WatchStatus is { } watchStatus && (watchStatus.ViewerNames is { Count: > 0 } || watchStatus.Broadcaster is not null))
            DrawPeople(watchStatus.Broadcaster is { } host ? $"Watching {SafeLabel(host)} with you" : "In the room", watchStatus.ViewerNames ?? [], watchStatus.ViewerNames?.Count ?? 0, watchStatus.Broadcaster);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Rooms you join with a room code are kept on the Community tab, with a dot when they're live.");
        ImGui.PopTextWrapPos();
    }

    // ---------------- Broadcast ----------------

    private void DrawBroadcast()
    {
        if (controller.State is CaptureState.Offline or CaptureState.Connecting)
        {
            DrawCompanionOffline();
            return;
        }

        // Leave the region editor if its capture ended or another source is now active.
        if (regionEditor.IsEditing && (!controller.IsActive || controller.ActiveSourceId != regionEditor.SourceId))
            EndRegionEditing(SelectedSource);

        DrawPreview();
        ImGui.Spacing();
        DrawSourcePicker();
        ImGui.Spacing();
        DrawCaptureOptions();
        ImGui.Spacing();
        ImGui.Separator();
        DrawStats();
        ImGui.Separator();
        ImGui.Spacing();
        DrawStartStop();
        if (controller.IsActive || live.IsLive) DrawGoLive();
    }

    private void DrawCompanionOffline()
    {
        ImGui.Spacing();
        if (controller.State == CaptureState.Connecting)
        {
            ImGui.TextColored(Theme.Warn, "Starting the capture companion…");
            return;
        }
        ImGui.TextColored(Theme.Muted, "The capture companion (Cinema.Capture) is not running.");
        if (!companion.CompanionInstalled)
            ImGui.TextColored(Theme.Live, "Its files are missing from the plugin folder (capture\\). Reinstall KittyCast.");
        if (companion.LastError is { } err)
            ImGui.TextWrapped("Last error: " + err);
        if (ImGui.Button("Start companion")) startCompanion();
    }

    private void DrawPreview()
    {
        var r = receiver();
        var avail = ImGui.GetContentRegionAvail().X;
        var height = MathF.Min(avail * 9f / 16f, MathF.Max(160, ImGui.GetContentRegionAvail().Y * 0.45f));
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + new Vector2(avail, height), ImGui.GetColorU32(Theme.PreviewBg), 6f);

        if (r is not null && !r.TextureId.IsNull && r.Width > 0)
        {
            var aspect = (float)r.Width / r.Height;
            var size = avail / height > aspect ? new Vector2(height * aspect, height) : new Vector2(avail, avail / aspect);
            var pos = origin + (new Vector2(avail, height) - size) / 2;
            draw.AddImage(r.TextureId, pos, pos + size);

            if (regionEditor.IsEditing)
            {
                var surface = controller.Surface;
                // Only accept input once the uncropped frame is on screen, or the box would map to the wrong pixels.
                if (regionEditor.HasFullFrame(surface) && surface!.Width == r.Width && surface.Height == r.Height)
                {
                    regionEditor.Draw(pos, size, r.Width, r.Height);
                    ImGui.SetCursorScreenPos(origin);
                }
                else
                {
                    const string wait = "Loading the full view…";
                    var ws = ImGui.CalcTextSize(wait);
                    draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)));
                    draw.AddText(origin + (new Vector2(avail, height) - ws) / 2, ImGui.GetColorU32(Theme.Muted), wait);
                }
            }
        }
        else
        {
            var text = controller.State switch
            {
                CaptureState.Starting => "Starting capture…",
                CaptureState.Capturing when r?.Error is { } e => e,
                CaptureState.Capturing => "Waiting for the first frame…",
                _ => "Pick a source and press Start preview.",
            };
            var ts = ImGui.CalcTextSize(text);
            draw.AddText(origin + (new Vector2(avail, height) - ts) / 2, ImGui.GetColorU32(Theme.Muted), text);
        }

        if (controller.IsActive)
        {
            draw.AddText(origin + new Vector2(10, height - 22), ImGui.GetColorU32(Theme.Live),
                regionEditor.IsEditing ? "● EDITING REGION · whole source shown to you only"
                : live.IsLive ? "● LIVE · this is being broadcast" : "● LOCAL PREVIEW (not broadcast)");
        }
        ImGui.Dummy(new Vector2(avail, height));

        if (r is { Width: > 0 })
        {
            var info = $"Preview · {r.Width}×{r.Height} · {r.PreviewFps:0} FPS";
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - ImGui.CalcTextSize(info).X);
            ImGui.TextColored(Theme.Muted, info);
        }
    }

    private void DrawSourcePicker()
    {
        ImGui.TextUnformatted("Capture source");
        var sources = controller.Sources;
        var selected = sources.FirstOrDefault(s => s.Id == controller.SelectedSourceId);
        var active = controller.IsActive;

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 90);
        if (active) ImGui.BeginDisabled();
        if (ImGui.BeginCombo("##source", selected is null ? "Choose a monitor or window…" : Label(selected)))
        {
            DrawSourceGroup("Applications (recommended)", sources.Where(s => s.Kind == CaptureSourceKind.Window));
            DrawSourceGroup("Entire monitor", sources.Where(s => s.Kind == CaptureSourceKind.Monitor));
            ImGui.EndCombo();
        }
        if (active) ImGui.EndDisabled();
        if (active && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Stop the capture to change the source.");
        ImGui.SameLine();
        if (ImGui.Button("Refresh", new Vector2(80, 0))) controller.RefreshSources();

        if (selected is { IsGameClient: true })
            ImGui.TextColored(Theme.Warn, "This is the game window itself: the preview will show itself recursively.");
        else if (selected is { Kind: CaptureSourceKind.Monitor })
            ImGui.TextColored(Theme.Warn, "Whole-monitor capture can show private messages, notifications and passwords. Prefer a single application.");
    }

    private void DrawSourceGroup(string header, IEnumerable<CaptureSourceInfo> items)
    {
        var list = items.ToList();
        if (list.Count == 0) return;
        ImGui.TextColored(Theme.Muted, header);
        foreach (var s in list)
        {
            if (ImGui.Selectable(Label(s) + "##" + s.Id, s.Id == controller.SelectedSourceId))
            {
                controller.Select(s.Id);
                controller.SetOptions(OptionsFor(s)); // load this source's remembered region
            }
        }
    }

    private static string Label(CaptureSourceInfo s) => SafeLabel(s.Kind switch
    {
        CaptureSourceKind.Monitor => s.Name,
        _ => s.ProcessName is { } p ? $"{s.Name}  ({p})" : s.Name,
    } + (s.IsGameClient ? "  [this game]" : ""));

    /// <summary>Window titles are arbitrary text: "##" would hide the rest of an ImGui label or change its ID.</summary>
    internal static string SafeLabel(string text) => text.Replace("##", "#\u200B#", StringComparison.Ordinal);

    private void DrawCaptureOptions()
    {
        var changed = false;
        var cursor = config.ShowCursor;
        if (ImGui.Checkbox("Show mouse cursor", ref cursor)) { config.ShowCursor = cursor; changed = true; }

        ImGui.SameLine(ImGui.GetContentRegionAvail().X * 0.5f);
        var fps = config.MaxFps;
        ImGui.SetNextItemWidth(120);
        if (ImGui.SliderInt("Max FPS", ref fps, 5, 60)) { config.MaxFps = fps; changed = true; }

        DrawRegionControls(SelectedSource);

        var preset = QualityPresets.Get(config.QualityPresetId);
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo("Broadcast quality", preset.Label))
        {
            foreach (var p in QualityPresets.All)
                if (ImGui.Selectable(p.Label, p.Id == preset.Id)) { config.QualityPresetId = p.Id; save(); }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Saved now; used once broadcasting to other players arrives (Phase 4). The local preview is full resolution.");

        ImGui.Spacing();
        DrawAudio();

        if (changed)
        {
            controller.SetOptions(OptionsFor(SelectedSource));
            save();
        }
    }

    private const long NoSourceFramesHintMs = 5000;
    private long noSourceFramesSince;

    private void DrawStats()
    {
        var stats = controller.Stats;
        var r = receiver();
        if (ImGui.BeginTable("##stats", 4, ImGuiTableFlags.SizingStretchSame))
        {
            Stat("Source FPS", stats is null ? "–" : $"{stats.SourceFps:0}");
            Stat("Preview FPS", r is null || !controller.IsActive ? "–" : $"{r.PreviewFps:0}");
            Stat("Dropped", stats is null ? "–" : $"{stats.FramesDropped}");
            Stat("Duration", controller.IsActive ? Theme.FormatDuration(controller.Duration) : "–");
            ImGui.EndTable();
        }

        // A75: a covered browser stops drawing, so its capture goes silent. A still window does too, so this is a hint only.
        var stalled = controller.IsActive && controller.ActiveSource is { Kind: CaptureSourceKind.Window } && stats is { SourceFps: < 0.5 };
        if (!stalled) noSourceFramesSince = 0;
        else if (noSourceFramesSince == 0) noSourceFramesSince = Environment.TickCount64;
        if (stalled && Environment.TickCount64 - noSourceFramesSince >= NoSourceFramesHintMs)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.Warn, "No new pictures from this window. If it should be moving: browsers stop drawing a window that is completely covered (for example by the game). "
                + "Turning off the browser's hardware acceleration can fix this; or leave part of it visible, or move it to another monitor (see Troubleshooting).");
            ImGui.PopTextWrapPos();
        }
    }

    private static void Stat(string label, string value)
    {
        ImGui.TableNextColumn();
        ImGui.TextColored(Theme.Muted, label);
        ImGui.TextUnformatted(value);
    }

    private void DrawStartStop()
    {
        var width = ImGui.GetContentRegionAvail().X;
        if (controller.IsActive)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
            if (ImGui.Button("■  Stop capture", new Vector2(width, 34))) stopCapture();
            ImGui.PopStyleColor(2);
        }
        else
        {
            var canStart = controller.SelectedSourceId is not null;
            if (!canStart) ImGui.BeginDisabled();
            ImGui.PushStyleColor(ImGuiCol.Button, Theme.StartButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StartButtonHover);
            if (ImGui.Button("▶  Start preview", new Vector2(width, 34)))
            {
                // A111: one media session at a time; ask before ending audio only.
                AskToSwitch(MediaKind.Screen, () =>
                {
                    consentChecked = false;
                    micConsentChecked = false;
                    openConsent = true;
                    controller.RefreshAudioSources(); // the dialog names the audio; make sure the app list is current
                });
            }
            ImGui.PopStyleColor(2);
            if (!canStart) ImGui.EndDisabled();
        }

        if (startMessage is not null) ImGui.TextColored(Theme.Warn, startMessage);
        if (controller.Warning is { } warning) ImGui.TextColored(Theme.Warn, warning);
        else if (!controller.IsActive && controller.LastStopMessage is { } stop) ImGui.TextColored(Theme.Muted, stop);
        ImGui.TextColored(Theme.Muted, "Emergency stop: Ctrl+Shift+F12 (works anywhere) · /kittycast stop");
    }

    private void DrawConsentModal()
    {
        if (openConsent)
        {
            ImGui.OpenPopup(ConsentPopup);
            openConsent = false;
        }
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(440, 0), ImGuiCond.Always);
        if (!ImGui.BeginPopupModal(ConsentPopup, ref open, ImGuiWindowFlags.NoResize)) return;

        var source = controller.Sources.FirstOrDefault(s => s.Id == controller.SelectedSourceId);
        ImGui.TextWrapped($"KittyCast will capture: {(source is null ? "?" : Label(source))}");
        ImGui.Spacing();
        ImGui.TextWrapped("Starting the capture only shows it to you as a preview: nothing is sent anywhere. Going live is a separate step with its own confirmation.");
        if (controller.Options.Region is { } region) ImGui.TextWrapped($"Only your saved region is shown ({region.Width}×{region.Height} at {region.X}, {region.Y}).");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Warn, "Anything visible in this source will be captured, including private messages, notifications and passwords.");
        ImGui.Spacing();
        var micAsked = DrawConsentAudio(source);
        ImGui.Spacing();
        ImGui.Checkbox("I understand, start capturing this source", ref consentChecked);
        ImGui.Spacing();
        if (!consentChecked) ImGui.BeginDisabled();
        if (ImGui.Button("Start", new Vector2(120, 0)))
        {
            var withMic = micAsked && micConsentChecked;
            controller.SetOptions(OptionsFor(source, micOn: withMic));
            var result = controller.RequestStart(userConsented: consentChecked, micConsented: withMic);
            startMessage = result == StartResult.Sent ? null : Describe(result);
            micWanted = false; // the microphone is asked for again next time
            ImGui.CloseCurrentPopup();
        }
        if (!consentChecked) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(120, 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static string Describe(StartResult r) => r switch
    {
        StartResult.NotConnected => "The capture companion is not connected.",
        StartResult.AlreadyCapturing => "Already capturing.",
        StartResult.NoSourceSelected => "Choose a source first.",
        StartResult.SourceUnavailable => "That source is no longer available. Press Refresh.",
        StartResult.ConsentRequired => "Capture needs your confirmation.",
        StartResult.InvalidOptions => "The capture options are invalid (check the region).",
        StartResult.MicConsentRequired => "The microphone needs its own confirmation.",
        StartResult.OtherMediaRunning => "Stop the other capture first (one at a time).",
        _ => r.ToString(),
    };

    // ---------------- Region ----------------

    private CaptureSourceInfo? SelectedSource => controller.Sources.FirstOrDefault(s => s.Id == controller.SelectedSourceId);

    private void DrawRegionControls(CaptureSourceInfo? source)
    {
        if (source is null) return;
        config.Regions.TryGetValue(RegionMath.KeyFor(source), out var setting);
        var owner = source.Kind == CaptureSourceKind.Monitor ? "this monitor" : SafeLabel(source.ProcessName ?? "this window");

        if (regionEditor.IsEditing)
        {
            ImGui.TextColored(Theme.Accent, "Drag on the preview to draw a region; drag the box or its handles to adjust.");
            var draft = regionEditor.Draft;
            if (DrawRegionNumbers(ref draft)) regionEditor.Draft = draft;
            if (ImGui.Button("Apply region")) ApplyRegion(source, regionEditor.Draft);
            ImGui.SameLine();
            if (ImGui.Button("Use whole source"))
            {
                config.RegionFor(source).Enabled = false;
                save();
                EndRegionEditing(source);
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) EndRegionEditing(source);
            ImGui.TextColored(Theme.Muted, "While you edit, the whole source is shown here — only to you.");
            return;
        }

        var enabled = setting?.Enabled ?? false;
        var canEdit = controller.IsActive && controller.ActiveSourceId == source.Id && controller.Surface is not null;
        if (ImGui.Checkbox("Capture only a region", ref enabled))
        {
            var isNew = setting is null;
            setting = config.RegionFor(source);
            setting.Enabled = enabled;
            save();
            controller.SetOptions(OptionsFor(source));
            if (enabled && isNew && canEdit) BeginRegionEditing(source); // first time: go straight to drawing it
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Show only part of the source. Remembered for {owner}.");
        ImGui.SameLine();
        if (!canEdit) ImGui.BeginDisabled();
        if (ImGui.Button(enabled ? "Adjust on preview…" : "Select on preview…")) BeginRegionEditing(source);
        if (!canEdit) ImGui.EndDisabled();
        if (!canEdit && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Start the preview of this source first, then draw the region on it.");

        if (enabled && setting is not null)
        {
            var r = setting.ToRegion();
            if (DrawRegionNumbers(ref r))
            {
                setting.Set(r);
                save();
                controller.SetOptions(OptionsFor(source));
            }
            ImGui.TextColored(Theme.Muted, $"Remembered for {owner}. Pixels from the top-left of the captured image.");
        }
    }

    /// <summary>Exact-value inputs. Returns true when changed.</summary>
    private static bool DrawRegionNumbers(ref CaptureRegion r)
    {
        int x = r.X, y = r.Y, w = r.Width, h = r.Height;
        var changed = false;
        ImGui.SetNextItemWidth(80);
        changed |= ImGui.InputInt("X##rx", ref x, 0);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80);
        changed |= ImGui.InputInt("Y##ry", ref y, 0);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80);
        changed |= ImGui.InputInt("W##rw", ref w, 0);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80);
        changed |= ImGui.InputInt("H##rh", ref h, 0);
        if (changed)
            r = new CaptureRegion(Math.Clamp(x, 0, CaptureLimits.MaxDimension), Math.Clamp(y, 0, CaptureLimits.MaxDimension),
                Math.Clamp(w, CaptureLimits.MinDimension, CaptureLimits.MaxDimension), Math.Clamp(h, CaptureLimits.MinDimension, CaptureLimits.MaxDimension));
        return changed;
    }

    private void BeginRegionEditing(CaptureSourceInfo source)
    {
        config.Regions.TryGetValue(RegionMath.KeyFor(source), out var setting);
        var cropActive = controller.Options.Region is not null;
        regionEditor.Begin(source.Id, setting?.ToRegion(), controller.Surface?.Generation ?? 0, cropActive);
        controller.SetOptions(OptionsFor(source));
    }

    private void ApplyRegion(CaptureSourceInfo source, CaptureRegion region)
    {
        var setting = config.RegionFor(source);
        setting.Set(region);
        setting.Enabled = true;
        save();
        EndRegionEditing(source);
    }

    private void EndRegionEditing(CaptureSourceInfo? source)
    {
        regionEditor.End();
        controller.SetOptions(OptionsFor(source));
    }

    // ---------------- Settings ----------------

    private void DrawSettings()
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "Privacy");
        var indicatorLocked = config.IndicatorLocked;
        if (ImGui.Checkbox("Lock the capture indicator in place", ref indicatorLocked)) { config.IndicatorLocked = indicatorLocked; save(); }
        ImGui.TextWrapped("The capture indicator is always shown while capturing and cannot be hidden. Capture never starts automatically, and nothing is recorded or saved.");
        ImGui.TextColored(Theme.Muted, "Emergency stop hotkey: Ctrl+Shift+F12 (system-wide, held by the companion).");
        ImGui.TextColored(Theme.Muted, "Capture stops automatically when the source closes, the game exits, or the plugin unloads.");

        DrawServerSettings();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Theme.Accent, "Diagnostics");
        var r = receiver();
        if (ImGui.BeginTable("##diag", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg))
        {
            // ImGui's Framerate is a rolling average of the last ~60 frames: the game's own frame rate.
            var gameFps = ImGui.GetIO().Framerate;
            Row("Game frame time", gameFps > 0 ? $"{1000f / gameFps:0.00} ms ({gameFps:0} FPS)" : "–");
            Row("Companion", companion.ProcessId is { } pid ? $"running (pid {pid})" : "not running");
            Row("State", controller.State.ToString());
            var surface = controller.Surface;
            Row("Surface", surface is null ? "–" : $"{surface.Width}×{surface.Height}, generation {surface.Generation}");
            var s = controller.Stats;
            Row("Capture FPS (source / delivered)", s is null ? "–" : $"{s.SourceFps:0.0} / {s.DeliveredFps:0.0}");
            Row("Frames skipped (FPS cap) / dropped (busy)", s is null ? "–" : $"{s.FramesSkipped} / {s.FramesDropped}");
            Row("Companion copy time", s is null ? "–" : $"{s.AvgCopyMs:0.000} ms");
            Row("Preview FPS (in game)", r is null ? "–" : $"{r.PreviewFps:0.0}");
            Row("In-game copy time (CPU submit)", r is null ? "–" : $"{r.AvgCopyMs:0.000} ms");
            Row("Frames received", r is null ? "–" : r.FramesReceived.ToString());
            Row("Receiver", r is null ? "–" : r.Status + (r.Error is { } e ? $": {e}" : ""));
            var a = controller.Levels;
            Row("Audio age at capture (audio / video)", a is null ? "–" : $"{a.CaptureLatencyMs:0} ms / {a.VideoLatencyMs:0} ms (offset {a.CaptureLatencyMs - a.VideoLatencyMs:+0;-0;0} ms)");
            Row("Audio underruns / resyncs / clipped samples", a is null ? "–" : $"{a.Underruns} / {a.Resyncs} / {a.ClippedSamples}");
            var ls = live.BroadcastStatus;
            Row("Broadcast", ls is null ? live.BroadcastState.ToString() : $"{ls.State}, {ls.Viewers} in room, {ls.Width}×{ls.Height}, {ls.SentFps:0.0} FPS sent" + (ls.Encoder is { } enc ? $", encoder: {enc}" : ""));
            var ws = live.WatchStatus;
            var wr = watchReceiver();
            Row("Watching", ws is null ? live.WatchState.ToString() : $"{ws.State}, {ws.Fps:0.0} FPS handed to the game, drawn {wr?.PreviewFps ?? 0:0.0} FPS, sound {(ws.HasAudio ? "yes" : "no")}");
            Row("Last companion error", companion.LastError ?? "–");
            ImGui.EndTable();
        }
        if (restarting) ImGui.BeginDisabled();
        if (ImGui.Button(restarting ? "Restarting…" : "Restart companion"))
        {
            // Stop() waits for the process to exit; never block the render thread on it.
            restarting = true;
            Task.Run(() =>
            {
                try { companion.Stop(); startCompanion(); }
                finally { restarting = false; }
            });
        }
        if (restarting && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Restarting…");
        if (restarting) ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stops any capture and relaunches Cinema.Capture.");
    }

    private static void Row(string label, string value)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextColored(Theme.Muted, label);
        ImGui.TableNextColumn();
        ImGui.TextWrapped(value);
    }
}
