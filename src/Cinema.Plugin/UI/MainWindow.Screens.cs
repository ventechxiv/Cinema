using System.Numerics;
using Cinema.Plugin.Screens;
using Cinema.Shared.Screens;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>Decorate: place, move, rotate and size world screens for the current location.</summary>
internal sealed partial class MainWindow
{
    private Guid selectedScreen;
    private int presetIndex = 1; // "Wall screen"
    private bool editInProgress;  // an undo step is still owed for the drag/typing that just started
    private ScreenCodeInfo? pendingScreens; // A89: a pasted screen code waiting for "Use these screens"
    private string screenShareNote = "";
    private string lastScreenCode = "";     // the code this player copied last (their own, when it comes back in chat)

    private void DrawScreens()
    {
        screens.KeepEmptyScreensVisible(); // empty screens show only while placing them (A67)
        PictureCard("decorateHeader", Cat.HeadphoneKitten, "Decorate", "Put screens in your house, or anywhere you go.");
        Card("cornerScreen", DrawCornerScreenCard); // A127
        Card("screensAbout", () =>
        {
            ImGui.TextColored(Theme.Warn, "Experimental");
            ImGui.TextWrapped("Only you can see these screens; nothing is changed in your house. Where they are is sent to no one, unless you share a screen code yourself.");
            ImGui.TextWrapped("Screens show what you capture or watch. With nothing playing they are hidden, except while this tab is open, when they show as dark panels so you can arrange them.");
        });

        if (screens.Layout is not { } layout)
        {
            screens.View.CollectMaskNames = false;
            Card("screensHere", () =>
            {
                DrawLocation();
                ImGui.TextColored(Theme.Muted, "Log in and enter a zone to place screens.");
            });
            return;
        }

        Card("screensHere", () =>
        {
            DrawLocation();
            DrawAddScreen(layout);
            DrawScreenList(layout);
        });
        if (layout.Screens.FirstOrDefault(s => s.Id == selectedScreen) is { } screen) Card("screenEdit", () => DrawScreenEditor(layout, screen));
        Card("screenShare", () => DrawScreenSharing(layout));
        Card("screenDisplay", () =>
        {
            DrawScreenDisplayOptions();
            if (config.ShowAdvanced) DrawScreenDiagnostics();
            else screens.View.CollectMaskNames = false;
        });
    }

    private void DrawLocation()
    {
        ImGui.TextColored(Theme.Accent, "Here:");
        ImGui.SameLine();
        ImGui.TextWrapped(screens.LocationLabel);
        if (screens.StorageProblem is { } problem) ImGui.TextColored(Theme.Warn, problem);
    }

    private void DrawAddScreen(ScreenLayout layout)
    {
        var presets = ScreenLimits.Presets;
        presetIndex = Math.Clamp(presetIndex, 0, presets.Count - 1);
        ImGui.SetNextItemWidth(170);
        if (ImGui.BeginCombo("##preset", presets[presetIndex].Label))
        {
            for (var i = 0; i < presets.Count; i++)
                if (ImGui.Selectable(presets[i].Label, i == presetIndex)) presetIndex = i;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        var canAdd = screens.CanAddHere;
        if (!canAdd) ImGui.BeginDisabled();
        if (Theme.Button("Add screen in front of me") && screens.TryGetPlayer(out var pos, out var rot))
        {
            var preset = presets[presetIndex];
            var distance = Math.Max(2f, preset.Width * 0.9f);
            var placed = ScreenMath.InFrontOf(pos, rot, distance, preset.Width, $"Screen {layout.Screens.Count + 1}");
            if (layout.Add(placed)) selectedScreen = placed.Id;
        }
        if (!canAdd) ImGui.EndDisabled();
        if (!layout.CanAdd) ImGui.TextColored(Theme.Muted, $"Up to {ScreenLimits.MaxScreensPerLocation} screens per place.");
        else NextOnLine("Undo");
        ImGui.BeginDisabled(!layout.CanUndo); // A153: the press may change CanUndo, so the end never asks again
        if (Theme.Button("Undo")) { layout.Undo(); editInProgress = false; }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!layout.CanRedo);
        if (Theme.Button("Redo")) { layout.Redo(); editInProgress = false; }
        ImGui.EndDisabled();
    }

    /// <summary>A89: copy this place's screens as a code, or paste a friend's.</summary>
    private void DrawScreenSharing(ScreenLayout layout)
    {
        ImGui.TextColored(Theme.Accent, "Share screens");
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "A code with where your screens are here, so friends get the same ones.");
        ImGui.PopTextWrapPos();
        ImGui.BeginDisabled(layout.Screens.Count == 0 || screens.Location is null);
        if (Theme.Button("Copy screen code") && screens.Location is { } here)
        {
            try
            {
                var code = ScreenCode.Create(here, layout.Screens);
                ImGui.SetClipboardText(code);
                lastScreenCode = code;
                screenShareNote = ScreenCode.FitsInChat(code)
                    ? "Copied. Paste it in FC chat, party, a linkshell, a tell or Discord: friends with KittyCast are asked if they want these screens."
                    : $"Copied, but it is too long for game chat ({code.Length} characters): share it on Discord, where friends use Paste screen code.";
            }
            catch (Exception e) when (e is ArgumentException or OverflowException)
            {
                screenShareNote = "These screens could not be made into a code: " + e.Message;
            }
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (Theme.Button("Paste screen code"))
        {
            if (ScreenCode.TryParse(ImGui.GetClipboardText(), out var info, out var problem))
            {
                pendingScreens = info;
                screenShareNote = "";
            }
            else
            {
                pendingScreens = null;
                screenShareNote = problem ?? "That is not a KittyCast screen code.";
            }
        }
        if (pendingScreens is { } pending)
        {
            var (label, note) = DescribeScreenCode(pending);
            ImGui.TextColored(Theme.Good, label);
            ImGui.TextColored(Theme.Muted, note);
            if (Theme.Button("Use these screens"))
            {
                screenShareNote = UseScreenCode(pending);
                pendingScreens = null;
            }
            ImGui.SameLine();
            if (Theme.Button("Cancel##screencode")) pendingScreens = null;
        }
        if (screenShareNote.Length > 0) ImGui.TextWrapped(screenShareNote);
    }

    /// <summary>A89: what a shared layout is and what using it would replace (also for the chat prompt).</summary>
    internal (string Label, string Note) DescribeScreenCode(ScreenCodeInfo info)
    {
        var n = info.Screens.Count;
        var label = $"{(n == 1 ? "1 screen" : $"{n} screens")} for {screens.Describe(info.Location)}";
        var have = screens.SavedScreensAt(info.Location);
        var note = screens.IsHere(info.Location)
            ? have > 0 ? $"You are here: they replace your {have} screen(s) here (Undo brings them back)." : "You are here: they appear right away."
            : have > 0 ? $"They replace the {have} screen(s) you saved there, and appear when you go there." : "They appear when you go there.";
        return (label, note + " Only you see your screens.");
    }

    internal string UseScreenCode(ScreenCodeInfo info) => screenShareNote = screens.UseShared(info);

    internal bool IsOwnScreenCode(string code) => code == lastScreenCode;

    private void DrawScreenList(ScreenLayout layout)
    {
        if (layout.Screens.Count == 0)
        {
            ImGui.TextColored(Theme.Muted, "No screens here yet.");
            return;
        }
        foreach (var s in layout.Screens)
        {
            ImGui.PushID(s.Id.ToString());
            var visible = s.Visible;
            if (ImGui.Checkbox("##vis", ref visible)) layout.Update(s with { Visible = visible });
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(visible ? "Shown" : "Hidden");
            ImGui.SameLine();
            if (ImGui.Selectable($"{s.Name}  ({s.Width:0.##} m wide)", s.Id == selectedScreen))
                selectedScreen = s.Id;
            ImGui.PopID();
        }
    }

    private void DrawScreenEditor(ScreenLayout layout, ScreenPlacement s)
    {
        ImGui.TextColored(Theme.Accent, "Edit " + s.Name);

        var name = s.Name;
        if (ImGui.InputText("Name", ref name, ScreenLimits.MaxNameLength)) Live(layout, s with { Name = name });
        TrackEdit();

        var snap = config.ScreenSnap;
        var moveStep = snap ? config.ScreenSnapMove : 0f;
        var angleStep = snap ? config.ScreenSnapAngle : 0f;

        var position = s.Position;
        if (ImGui.DragFloat3("Position", ref position, snap ? moveStep : 0.01f, -ScreenLimits.MaxCoordinate, ScreenLimits.MaxCoordinate, "%.2f"))
            Live(layout, s with { Position = new Vector3(ScreenMath.Snap(position.X, moveStep), ScreenMath.Snap(position.Y, moveStep), ScreenMath.Snap(position.Z, moveStep)) });
        TrackEdit();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("X / Y (height) / Z in game units (about a metre). Drag, or Ctrl+click to type.");

        var yaw = s.Yaw;
        if (ImGui.DragFloat("Turn (yaw)", ref yaw, snap ? angleStep : 0.5f, -180f, 180f, "%.1f°"))
            Live(layout, s with { Yaw = ScreenMath.Snap(yaw, angleStep) });
        TrackEdit();
        var pitch = s.Pitch;
        if (ImGui.DragFloat("Tilt (pitch)", ref pitch, snap ? angleStep : 0.5f, -90f, 90f, "%.1f°"))
            Live(layout, s with { Pitch = ScreenMath.Snap(pitch, angleStep) });
        TrackEdit();
        var roll = s.Roll;
        if (ImGui.DragFloat("Roll", ref roll, snap ? angleStep : 0.5f, -180f, 180f, "%.1f°"))
            Live(layout, s with { Roll = ScreenMath.Snap(roll, angleStep) });
        TrackEdit();
        var width = s.Width;
        if (ImGui.DragFloat("Width", ref width, snap ? 0.25f : 0.02f, ScreenLimits.MinWidth, ScreenLimits.MaxWidth, "%.2f m"))
            Live(layout, s with { Width = snap ? Math.Max(ScreenLimits.MinWidth, ScreenMath.Snap(width, 0.25f)) : width });
        TrackEdit();

        var first = true;
        foreach (var preset in ScreenLimits.Presets)
        {
            if (!first) NextOnLine(preset.Label);
            first = false;
            if (Theme.SmallButton(preset.Label)) layout.Update(s with { Width = preset.Width });
        }

        if (ImGui.Checkbox("Snap", ref snap)) { config.ScreenSnap = snap; save(); }
        if (snap)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            var mv = config.ScreenSnapMove;
            if (ImGui.DragFloat("Move step", ref mv, 0.01f, 0.01f, 5f, "%.2f")) config.ScreenSnapMove = Math.Clamp(mv, 0.01f, 5f);
            if (ImGui.IsItemDeactivatedAfterEdit()) save();
            ImGui.SameLine();
            ImGui.SetNextItemWidth(70);
            var ang = config.ScreenSnapAngle;
            if (ImGui.DragFloat("Angle step", ref ang, 0.5f, 1f, 90f, "%.0f°")) config.ScreenSnapAngle = Math.Clamp(ang, 1f, 90f);
            if (ImGui.IsItemDeactivatedAfterEdit()) save();
        }

        var hasPlayer = screens.TryGetPlayer(out var playerPos, out var playerRot);
        if (!hasPlayer) ImGui.BeginDisabled();
        if (Theme.Button("Face me"))
            layout.Update(s with { Yaw = ScreenMath.YawToward(s.Position, playerPos), Pitch = 0, Roll = 0 });
        ImGui.SameLine();
        if (Theme.Button("Move in front of me"))
        {
            var moved = ScreenMath.InFrontOf(playerPos, playerRot, Math.Max(2f, s.Width * 0.9f), s.Width, s.Name);
            layout.Update(s with { Position = moved.Position, Yaw = moved.Yaw, Pitch = 0, Roll = 0 });
        }
        if (!hasPlayer) ImGui.EndDisabled();
        NextOnLine("Forward 5 cm");
        // Off a wall: a screen just behind the wall surface is hidden by the depth check.
        if (Theme.Button("Forward 5 cm")) layout.Update(ScreenMath.MoveForward(s, 0.05f));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Moves the screen out of its front face. Use it if a screen on a wall is hidden (all red in the depth check, under Advanced in Settings).");
        NextOnLine("Back 5 cm");
        if (Theme.Button("Back 5 cm")) layout.Update(ScreenMath.MoveForward(s, -0.05f));
        NextOnLine("Delete");
        if (Theme.StopButton("Delete"))
        {
            layout.Remove(s.Id);
            selectedScreen = Guid.Empty;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Undo brings it back.");
    }

    /// <summary>Applies a continuous edit. The first change of a drag or typing session records one undo step.</summary>
    private void Live(ScreenLayout layout, ScreenPlacement changed)
    {
        if (!editInProgress)
        {
            layout.Checkpoint();
            editInProgress = true;
        }
        layout.SetLive(changed);
    }

    /// <summary>Ends the undo step when the widget just edited is released.</summary>
    private void TrackEdit()
    {
        if (ImGui.IsItemDeactivated()) editInProgress = false;
    }

    private void DrawScreenDisplayOptions()
    {
        ImGui.TextColored(Theme.Accent, "Display");
        var opacity = config.ScreenOpacity;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("Opacity", ref opacity, 0.05f, 1f, "%.2f")) config.ScreenOpacity = opacity;
        if (ImGui.IsItemDeactivatedAfterEdit()) save();

        var depth = config.ScreenDepthOcclusion;
        if (ImGui.Checkbox("Hide behind walls and characters", ref depth)) { config.ScreenDepthOcclusion = depth; save(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Uses the game's depth buffer. Turn off if screens vanish or flicker.");
        var mask = config.ScreenUiMask;
        if (ImGui.Checkbox("Hide under game windows", ref mask)) { config.ScreenUiMask = mask; save(); }
        if (config.ShowAdvanced && screens.Renderer is { } r)
        {
            var debug = r.DebugDepth;
            if (ImGui.Checkbox("Show hidden parts in red (depth check)", ref debug)) r.DebugDepth = debug;
        }
    }

    private void DrawScreenDiagnostics()
    {
        var open = ImGui.CollapsingHeader("Screen diagnostics");
        screens.View.CollectMaskNames = open;
        if (!open) return;
        if (!ImGui.BeginTable("##screenDiag", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg)) return;
        Row("Camera", screens.View.Status);
        Row("Depth", screens.View.DepthInfo);
        Row("Camera position", screens.View.CameraCheck);
        Row("Frames hidden by the camera check", screens.View.HiddenFrames.ToString());
        Row("Hidden under these game windows", screens.View.MaskNames.Count == 0 ? "–" : string.Join(", ", screens.View.MaskNames));
        Row("Renderer", screens.Renderer is null ? "Not started (no visible screens yet)." : screens.Renderer.Error ?? "Ready");
        Row("Screens drawn last frame", screens.Renderer?.ScreensDrawn.ToString() ?? "0");
        Row("Saved places", $"{config.Screens.Count} / {ScreenLimits.MaxLocations}");
        Row("Location key", screens.Location?.Key ?? "–");
        ImGui.EndTable();
    }
}
