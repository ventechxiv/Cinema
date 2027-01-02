using System.Numerics;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>A115: Settings (the gear in the title bar). Everything technical is behind the Advanced switch.</summary>
internal sealed partial class MainWindow
{
    private void DrawSettings()
    {
        ImGui.TextColored(Theme.Accent, "Settings");
        Card("setName", DrawNameSettings);
        Card("setHost", DrawHostSettings);
        DrawCloudCard(); // A175, A176
        Card("setPlayer", DrawPlayerSettings);
        Card("setNotify", DrawNotificationSettings);
        Card("setChat", DrawChatSettings);
        if (config.BannedGuests.Count > 0) Card("setBans", DrawBans); // A167
        Card("setPrivacy", DrawPrivacySettings);
        Card("setAdvanced", () =>
        {
            var advanced = config.ShowAdvanced;
            if (ImGui.Checkbox("Advanced##advanced", ref advanced))
            {
                config.ShowAdvanced = advanced;
                // Its switch is hidden now, so don't leave the screens red.
                if (!advanced && screens.Renderer is { } renderer) renderer.DebugDepth = false;
                save();
            }
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.Muted, "Shows the technical parts here and in the other tabs: frame rates and encoder, screen diagnostics, your own server and developer tools.");
            ImGui.PopTextWrapPos();
        });
        if (!config.ShowAdvanced) return;
        Card("setEncoder", DrawEncoderSettings);
        Card("setRadio", DrawRadioUploadSettings);
        Card("setServer", DrawOwnServer);
        Card("setServerWatch", DrawOwnServerWatch);
        Card("setDiagnostics", DrawDiagnostics);
    }

    private void DrawNotificationSettings()
    {
        ImGui.TextColored(Theme.Accent, "Notifications");
        var on = config.NotifyRoomsLive;
        if (ImGui.Checkbox("Tell me when a saved room goes live##notifyRooms", ref on)) { config.NotifyRoomsLive = on; save(); }
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Only for rooms with \"Notify: on\" under My rooms on Home. Never during combat or duties.");
        ImGui.PopTextWrapPos();
    }

    private void DrawPrivacySettings()
    {
        ImGui.TextColored(Theme.Accent, "Privacy");
        var indicatorLocked = config.IndicatorLocked;
        if (ImGui.Checkbox("Lock the capture indicator in place", ref indicatorLocked)) { config.IndicatorLocked = indicatorLocked; save(); }
        var indicatorSmall = config.IndicatorSmall; // A180
        if (ImGui.Checkbox("Small capture indicator##indicatorSmall", ref indicatorSmall)) { config.IndicatorSmall = indicatorSmall; save(); }
        ImGui.TextColored(Theme.Muted, "Shrinks the bar to a dot and a word, such as LIVE. Point at it for the full bar with the Stop button. "
            + "It also opens by itself for a few seconds when something changes, and stays open if there's a problem.");
        ImGui.TextWrapped("The capture indicator is always shown while capturing and cannot be hidden. Capture never starts automatically, and nothing is recorded or saved.");
        ImGui.TextColored(Theme.Muted, "Emergency stop hotkey: Ctrl+Shift+F12 (system-wide, held by the companion).");
        ImGui.TextColored(Theme.Muted, "Capture stops automatically when the source closes, the game exits, or the plugin unloads.");
    }

    private void DrawDiagnostics()
    {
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
        var busy = restarting; // A153: changes while this is drawn
        ImGui.BeginDisabled(busy);
        if (Theme.Button(busy ? "Restarting…" : "Restart companion"))
        {
            // Stop() waits for the process to exit; never block the render thread on it.
            restarting = true;
            Task.Run(() =>
            {
                try { companion.Stop(); startCompanion(); }
                finally { restarting = false; }
            });
        }
        if (busy && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Restarting…");
        ImGui.EndDisabled();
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
