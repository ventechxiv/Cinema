using System.Numerics;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// Drag-to-select crop editor drawn over the preview. While editing, the preview shows the whole
/// source (locally only) so the user can see what they are selecting; the chosen region is applied
/// when they press Apply. All geometry is in source pixels via <see cref="RegionMath"/>.
/// </summary>
internal sealed class RegionEditor
{
    private const float GrabPixels = 8f;
    private const float HandleSize = 7f;
    private const float CreateThresholdPixels = 3f;

    private RegionHandle dragHandle;
    private CaptureRegion? dragStart;
    private (int X, int Y) dragOrigin;
    private Vector2 pressScreenPos;
    private bool creating;
    private int fullFrameGeneration;

    public bool IsEditing { get; private set; }
    public string? SourceId { get; private set; }
    public CaptureRegion Draft { get; set; } = new(0, 0, 1280, 720);

    /// <summary>Starts editing. <paramref name="surfaceGeneration"/> is the surface showing when editing began;
    /// if a crop was active, the editor waits for a newer (full-frame) surface before accepting input.</summary>
    public void Begin(string sourceId, CaptureRegion? current, int surfaceGeneration, bool cropWasActive)
    {
        IsEditing = true;
        SourceId = sourceId;
        Draft = current ?? new CaptureRegion(0, 0, 0, 0);
        fullFrameGeneration = cropWasActive ? surfaceGeneration + 1 : surfaceGeneration;
        ResetDrag();
    }

    public void End()
    {
        IsEditing = false;
        SourceId = null;
        ResetDrag();
    }

    /// <summary>True once the preview shows the uncropped source.</summary>
    public bool HasFullFrame(CaptureSurface? surface) => surface is not null && surface.Generation >= fullFrameGeneration;

    /// <summary>Draws the overlay and handles the mouse. imagePos/imageSize are the on-screen rectangle of the
    /// preview image, which shows the whole source (sourceWidth × sourceHeight).</summary>
    public void Draw(Vector2 imagePos, Vector2 imageSize, int sourceWidth, int sourceHeight)
    {
        if (Draft.Width <= 0 || Draft.Height <= 0)
            Draft = DefaultDraft(sourceWidth, sourceHeight);
        if (!creating && dragStart is null)
            Draft = RegionMath.Fit(Draft, sourceWidth, sourceHeight);

        var scale = imageSize.X / sourceWidth;
        var grab = Math.Max(1, (int)MathF.Ceiling(GrabPixels / scale));

        // Capture the mouse over the image so dragging doesn't move the window.
        ImGui.SetCursorScreenPos(imagePos);
        ImGui.InvisibleButton("##cinemaRegionCanvas", imageSize, ImGuiButtonFlags.MouseButtonLeft);
        var mouse = ImGui.GetMousePos() - imagePos;
        var (mx, my) = RegionMath.PreviewToSource(mouse.X, mouse.Y, imageSize.X, imageSize.Y, sourceWidth, sourceHeight);

        if (ImGui.IsItemActivated())
        {
            pressScreenPos = ImGui.GetMousePos();
            var hit = RegionMath.HitTest(Draft, mx, my, grab);
            if (hit == RegionHandle.None)
            {
                creating = true;
            }
            else
            {
                dragHandle = hit;
                dragStart = Draft;
            }
            dragOrigin = (mx, my);
        }

        if (ImGui.IsItemActive())
        {
            if (creating)
            {
                if (Vector2.Distance(ImGui.GetMousePos(), pressScreenPos) >= CreateThresholdPixels)
                    Draft = RegionMath.FromCorners(dragOrigin.X, dragOrigin.Y, mx, my, sourceWidth, sourceHeight);
            }
            else if (dragStart is { } start)
            {
                Draft = RegionMath.Drag(start, dragHandle, mx - dragOrigin.X, my - dragOrigin.Y, sourceWidth, sourceHeight);
            }
            SetCursor(creating ? RegionHandle.None : dragHandle, creating);
        }
        else if (ImGui.IsItemHovered())
        {
            var hover = RegionMath.HitTest(Draft, mx, my, grab);
            SetCursor(hover, hover == RegionHandle.None);
        }

        if (ImGui.IsItemDeactivated()) ResetDrag();

        DrawOverlay(imagePos, imageSize, scale);
    }

    private void DrawOverlay(Vector2 imagePos, Vector2 imageSize, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        var min = imagePos + new Vector2(Draft.X, Draft.Y) * scale;
        var max = imagePos + new Vector2(Draft.X + Draft.Width, Draft.Y + Draft.Height) * scale;
        var end = imagePos + imageSize;
        var dim = ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f));

        // Darken everything outside the selection.
        draw.AddRectFilled(imagePos, new Vector2(end.X, min.Y), dim);
        draw.AddRectFilled(new Vector2(imagePos.X, max.Y), end, dim);
        draw.AddRectFilled(new Vector2(imagePos.X, min.Y), new Vector2(min.X, max.Y), dim);
        draw.AddRectFilled(new Vector2(max.X, min.Y), new Vector2(end.X, max.Y), dim);

        var accent = ImGui.GetColorU32(Theme.Accent);
        draw.AddRect(min, max, accent, 0, ImDrawFlags.None, 2f);

        var mid = (min + max) / 2;
        foreach (var p in new[]
                 {
                     min, max, new Vector2(max.X, min.Y), new Vector2(min.X, max.Y),
                     new Vector2(mid.X, min.Y), new Vector2(mid.X, max.Y), new Vector2(min.X, mid.Y), new Vector2(max.X, mid.Y),
                 })
        {
            draw.AddRectFilled(p - new Vector2(HandleSize / 2), p + new Vector2(HandleSize / 2), accent);
        }

        var label = $"{Draft.Width}×{Draft.Height} at {Draft.X}, {Draft.Y}";
        var size = ImGui.CalcTextSize(label);
        // Math.Max guards the clamp range when the preview is narrower than the label (Clamp throws if min > max).
        var labelX = Math.Clamp(min.X, imagePos.X, Math.Max(imagePos.X, end.X - size.X - 6));
        var labelPos = new Vector2(labelX, min.Y - size.Y - 6 < imagePos.Y ? min.Y + 4 : min.Y - size.Y - 6);
        draw.AddRectFilled(labelPos - new Vector2(3, 1), labelPos + size + new Vector2(3, 1), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.75f)), 3f);
        draw.AddText(labelPos, ImGui.GetColorU32(new Vector4(1, 1, 1, 1)), label);
    }

    private static void SetCursor(RegionHandle h, bool crosshairArea)
    {
        var cursor = h switch
        {
            RegionHandle.Move => ImGuiMouseCursor.ResizeAll,
            RegionHandle.Left or RegionHandle.Right => ImGuiMouseCursor.ResizeEw,
            RegionHandle.Top or RegionHandle.Bottom => ImGuiMouseCursor.ResizeNs,
            RegionHandle.TopLeft or RegionHandle.BottomRight => ImGuiMouseCursor.ResizeNwse,
            RegionHandle.TopRight or RegionHandle.BottomLeft => ImGuiMouseCursor.ResizeNesw,
            _ => crosshairArea ? ImGuiMouseCursor.Hand : ImGuiMouseCursor.Arrow,
        };
        ImGui.SetMouseCursor(cursor);
    }

    private static CaptureRegion DefaultDraft(int w, int h) =>
        RegionMath.FromCorners(w / 4, h / 4, w * 3 / 4, h * 3 / 4, w, h);

    private void ResetDrag()
    {
        creating = false;
        dragStart = null;
        dragHandle = RegionHandle.None;
    }
}
