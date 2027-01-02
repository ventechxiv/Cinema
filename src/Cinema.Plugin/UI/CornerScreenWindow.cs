using System.Numerics;
using Cinema.Plugin.Rendering;
using Cinema.Shared.Screens;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

/// <summary>
/// A90: the corner screen. A small picture of the broadcast (or of your own capture) drawn on the
/// game's screen rather than in the world, so it stays with you while your character travels.
/// Drag it to move it, drag its edge to resize it. Locked, it ignores the mouse so it never gets
/// in the way of the game; unlock it from KittyCast or with /kittycast corner.
/// </summary>
internal sealed class CornerScreenWindow : Window
{
    private const ImGuiWindowFlags BaseFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar
        | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking
        | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoBackground;

    private readonly Configuration config;
    private readonly Action save;
    private readonly Func<SharedTextureReceiver?> source;
    private readonly Func<string?> waiting;
    private bool placed;
    private readonly Theme.Scope theme = new();

    /// <param name="source">The picture to show: the watched broadcast, else your own capture, else null.</param>
    /// <param name="waiting">What to say while there is no picture yet, or null when there is nothing to show at all.</param>
    public CornerScreenWindow(Configuration config, Action save, Func<SharedTextureReceiver?> source, Func<string?> waiting)
        : base("KittyCast corner screen###CinemaCornerScreen", BaseFlags)
    {
        this.config = config;
        this.save = save;
        this.source = source;
        this.waiting = waiting;
        IsOpen = true;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
        AllowPinning = false;
        AllowClickthrough = false;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(CornerLayout.MinWidth, 90), MaximumSize = new Vector2(8000, 8000) };
    }

    public override bool DrawConditions() => config.CornerScreen && (HasPicture || waiting() is not null);

    private bool HasPicture => source() is { Width: > 0 } r && !r.TextureId.IsNull;

    public override void PreDraw()
    {
        // ImGui may only be queried during a frame, so the first placement is worked out here.
        if (!placed)
        {
            var game = ImGui.GetMainViewport();
            var (pos, size) = CornerLayout.Default(game.Size);
            Position = game.Pos + pos; // A171: on the game window, wherever it is
            PositionCondition = ImGuiCond.FirstUseEver;
            Size = size / ImGuiHelpers.GlobalScale; // A173: Dalamud multiplies it by the interface scale
            SizeCondition = ImGuiCond.FirstUseEver;
            placed = true;
        }
        Flags = config.CornerScreenLocked
            ? BaseFlags | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMouseInputs
            : BaseFlags;
        theme.Push();
        theme.Var(ImGuiStyleVar.WindowRounding, 0); // the picture has square corners
        theme.Var(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        theme.Var(ImGuiStyleVar.WindowBorderSize, config.CornerScreenLocked ? 0f : 1f);
    }

    public override void PostDraw() => theme.Pop();

    public override void Draw()
    {
        var origin = ImGui.GetWindowPos();
        var box = ImGui.GetWindowSize();
        var draw = ImGui.GetWindowDrawList();
        var alpha = Math.Clamp(config.CornerScreenOpacity, 0.2f, 1f);
        draw.AddRectFilled(origin, origin + box, ImGui.GetColorU32(new Vector4(0, 0, 0, alpha)));

        var r = source();
        if (r is { Width: > 0 } && !r.TextureId.IsNull)
        {
            var (offset, size) = CornerLayout.Fit(box, r.Width, r.Height);
            draw.AddImage(r.TextureId, origin + offset, origin + offset + size, Vector2.Zero, Vector2.One,
                ImGui.GetColorU32(new Vector4(1, 1, 1, alpha)));
        }
        else
        {
            var text = waiting() ?? "";
            var ts = ImGui.CalcTextSize(text);
            draw.AddText(origin + (box - ts) / 2, ImGui.GetColorU32(Theme.Muted), text);
        }

        // Locked windows take no mouse input, so the controls only appear while it is unlocked and hovered.
        if (config.CornerScreenLocked || !ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)) return;
        DrawControls(origin, box);
    }

    private void DrawControls(Vector2 origin, Vector2 box)
    {
        var style = ImGui.GetStyle();
        var lockSize = ImGui.CalcTextSize("Lock") + style.FramePadding * 2;
        var hideSize = ImGui.CalcTextSize("Hide") + style.FramePadding * 2;
        var y = 6f;
        ImGui.SetCursorScreenPos(origin + new Vector2(box.X - lockSize.X - hideSize.X - 6 - style.ItemSpacing.X, y));
        if (Theme.SmallButton("Lock##corner"))
        {
            config.CornerScreenLocked = true;
            save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Keep it where it is and let clicks pass through to the game.\nUnlock it on Decorate in KittyCast or with /kittycast corner.");
        ImGui.SameLine();
        if (Theme.SmallButton("Hide##corner"))
        {
            config.CornerScreen = false;
            save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Turn the corner screen off (/kittycast corner turns it back on).");

        const string hint = "Drag to move · drag an edge to resize";
        var hs = ImGui.CalcTextSize(hint);
        if (hs.X + 28 * Theme.Scale < box.X && box.Y > 70)
        {
            var draw = ImGui.GetWindowDrawList();
            var at = origin + new Vector2(10, box.Y - hs.Y - 10);
            Theme.TextOnPicture(draw, at, Theme.Muted, hint);
        }
    }
}
