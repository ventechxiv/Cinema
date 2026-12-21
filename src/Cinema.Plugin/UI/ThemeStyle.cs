using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace Cinema.Plugin.UI;

/// <summary>
/// A115: the ImGui side of the theme. Colours and shapes are pushed in a window's PreDraw and popped in its
/// PostDraw (Dalamud runs PostDraw whenever it ran PreDraw, also when Draw throws), so nothing outside
/// KittyCast's own windows changes. The helpers below push and pop around a single control.
/// </summary>
internal static partial class Theme
{
    public static float Scale => ImGuiHelpers.GlobalScale;
    /// <summary>Height of the main buttons.</summary>
    public static float MainHeight => 44f * Scale;

    private static readonly (ImGuiCol Slot, Vector4 Colour)[] Colours =
    [
        (ImGuiCol.Text, Text), (ImGuiCol.TextDisabled, Muted),
        (ImGuiCol.WindowBg, Window), (ImGuiCol.ChildBg, Panel), (ImGuiCol.PopupBg, Panel),
        (ImGuiCol.Border, BorderStrong), (ImGuiCol.BorderShadow, Vector4.Zero),
        (ImGuiCol.FrameBg, Border), (ImGuiCol.FrameBgHovered, BorderStrong), (ImGuiCol.FrameBgActive, Pressed),
        (ImGuiCol.TitleBg, Window), (ImGuiCol.TitleBgActive, Panel), (ImGuiCol.TitleBgCollapsed, Window), (ImGuiCol.MenuBarBg, Panel),
        (ImGuiCol.ScrollbarBg, Window), (ImGuiCol.ScrollbarGrab, BorderStrong), (ImGuiCol.ScrollbarGrabHovered, Pressed), (ImGuiCol.ScrollbarGrabActive, Grab),
        (ImGuiCol.CheckMark, Mint), (ImGuiCol.SliderGrab, Grab), (ImGuiCol.SliderGrabActive, Grab),
        // Controls ImGui draws itself (combo arrows, title bar buttons) keep light text, so they stay dark; ours use Button below.
        (ImGuiCol.Button, BorderStrong), (ImGuiCol.ButtonHovered, Pressed), (ImGuiCol.ButtonActive, Grab),
        (ImGuiCol.Header, BorderStrong), (ImGuiCol.HeaderHovered, Pressed), (ImGuiCol.HeaderActive, Grab),
        (ImGuiCol.Separator, BorderStrong), (ImGuiCol.SeparatorHovered, Lavender), (ImGuiCol.SeparatorActive, Pink),
        (ImGuiCol.ResizeGrip, BorderStrong), (ImGuiCol.ResizeGripHovered, Lavender), (ImGuiCol.ResizeGripActive, Pink),
        (ImGuiCol.PlotHistogram, Grab), (ImGuiCol.PlotHistogramHovered, Grab),
        (ImGuiCol.TableHeaderBg, Border), (ImGuiCol.TableBorderStrong, BorderStrong), (ImGuiCol.TableBorderLight, Border),
        (ImGuiCol.TableRowBg, Vector4.Zero), (ImGuiCol.TableRowBgAlt, Border with { W = 0.45f }),
        (ImGuiCol.TextSelectedBg, Grab), (ImGuiCol.NavHighlight, Lavender),
        // Not ModalWindowDimBg: ImGui reads it at the end of the frame, after PostDraw, so only a leak could change it.
    ];

    /// <summary>One per window: Push in PreDraw, Pop in PostDraw.</summary>
    public sealed class Scope
    {
        private int colours;
        private int vars;

        public void Push()
        {
            foreach (var (slot, colour) in Colours) ImGui.PushStyleColor(slot, colour);
            colours = Colours.Length;
            vars = 0;
            var s = Scale;
            Var(ImGuiStyleVar.WindowRounding, 16 * s);
            Var(ImGuiStyleVar.ChildRounding, 14 * s);
            Var(ImGuiStyleVar.PopupRounding, 12 * s);
            Var(ImGuiStyleVar.FrameRounding, 12 * s);
            Var(ImGuiStyleVar.GrabRounding, 12 * s);
            Var(ImGuiStyleVar.ScrollbarRounding, 12 * s);
            Var(ImGuiStyleVar.TabRounding, 12 * s);
            Var(ImGuiStyleVar.WindowBorderSize, 1);
            Var(ImGuiStyleVar.ChildBorderSize, 1);
            Var(ImGuiStyleVar.PopupBorderSize, 1);
            Var(ImGuiStyleVar.FrameBorderSize, 0);
            Var(ImGuiStyleVar.WindowPadding, new Vector2(16, 14) * s);
            Var(ImGuiStyleVar.FramePadding, new Vector2(12, 7) * s);
            Var(ImGuiStyleVar.ItemSpacing, new Vector2(10, 8) * s);
            Var(ImGuiStyleVar.ItemInnerSpacing, new Vector2(8, 6) * s);
            Var(ImGuiStyleVar.WindowTitleAlign, new Vector2(0, 0.5f));
        }

        /// <summary>A window's own style variable on top of the theme's; popped with it.</summary>
        public void Var(ImGuiStyleVar slot, float value) { ImGui.PushStyleVar(slot, value); vars++; }
        public void Var(ImGuiStyleVar slot, Vector2 value) { ImGui.PushStyleVar(slot, value); vars++; }

        public void Pop()
        {
            if (vars > 0) ImGui.PopStyleVar(vars);
            if (colours > 0) ImGui.PopStyleColor(colours);
            vars = colours = 0;
        }
    }

    /// <summary>Secondary button (lavender).</summary>
    public static bool Button(string label, Vector2 size = default) => Coloured(label, size, Lavender, LavenderHover, LavenderPressed);

    public static bool SmallButton(string label) => Coloured(label, null, Lavender, LavenderHover, LavenderPressed);

    /// <summary>Main action (pink, 44 px tall). Width 0 = the rest of the line.</summary>
    public static bool MainButton(string label, float width = 0) =>
        Coloured(label, new Vector2(width > 0 ? width : ImGui.GetContentRegionAvail().X, MainHeight), Pink, PinkHover, PinkPressed);

    /// <summary>Second main action (lavender, 44 px tall).</summary>
    public static bool BigButton(string label, float width = 0) =>
        Coloured(label, new Vector2(width > 0 ? width : ImGui.GetContentRegionAvail().X, MainHeight), Lavender, LavenderHover, LavenderPressed);

    /// <summary>Stops or deletes something (coral).</summary>
    public static bool StopButton(string label, Vector2 size = default) => Coloured(label, size, Coral, CoralHover, CoralPressed);

    /// <summary>Stop button across the line, 44 px tall.</summary>
    public static bool StopWide(string label) => StopButton(label, new Vector2(ImGui.GetContentRegionAvail().X, MainHeight));

    public static bool StopSmallButton(string label) => Coloured(label, null, Coral, CoralHover, CoralPressed);

    /// <summary>A pill-shaped tab: pink when selected.</summary>
    public static bool Pill(string label, bool selected, float width = 0)
    {
        var height = 34f * Scale;
        var size = new Vector2(width > 0 ? width : ImGui.CalcTextSize(label).X + 36 * Scale, height);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, height / 2);
        var pressed = selected ? Coloured(label, size, Pink, PinkHover, PinkPressed) : Coloured(label, size, Lavender, LavenderHover, LavenderPressed);
        ImGui.PopStyleVar();
        return pressed;
    }

    private static bool Coloured(string label, Vector2? size, Vector4 normal, Vector4 hovered, Vector4 pressed)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, normal);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, pressed);
        ImGui.PushStyleColor(ImGuiCol.Text, DarkText);
        bool clicked;
        if (size is { } s) clicked = ImGui.Button(label, s);
        else
        {
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, 3) * Scale); // small, but not cramped
            clicked = ImGui.Button(label);
            ImGui.PopStyleVar();
        }
        ImGui.PopStyleColor(4);
        return clicked;
    }

    /// <summary>Text lying on a picture, on a dark strip so it can be read whatever is behind it.</summary>
    public static void TextOnPicture(ImDrawListPtr draw, Vector2 at, Vector4 colour, string text)
    {
        var pad = new Vector2(6, 3) * Scale;
        draw.AddRectFilled(at - pad, at + ImGui.CalcTextSize(text) + pad, ImGui.GetColorU32(Scrim), 6 * Scale);
        draw.AddText(at, ImGui.GetColorU32(colour), text);
    }

    /// <summary>The paw after the title. Call at the start of Draw; does nothing for a docked window (no title bar).</summary>
    public static void TitlePaw(string title)
    {
        if (ImGui.IsWindowDocked()) return;
        var style = ImGui.GetStyle();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var bar = ImGui.GetFrameHeight();
        var x = pos.X + style.FramePadding.X + ImGui.CalcTextSize(title).X + 8 * Scale;
        if (style.WindowMenuButtonPosition == ImGuiDir.Left) x += ImGui.GetFontSize() + style.ItemInnerSpacing.X; // the collapse arrow
        var icon = FontAwesomeIcon.Paw.ToIconString();
        ImGui.PushFont(UiBuilder.IconFont);
        var iconSize = ImGui.CalcTextSize(icon);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(pos, pos + new Vector2(size.X, bar), false);
        draw.AddText(new Vector2(x, pos.Y + (bar - iconSize.Y) / 2), ImGui.GetColorU32(Pink), icon);
        draw.PopClipRect();
        ImGui.PopFont();
    }
}
