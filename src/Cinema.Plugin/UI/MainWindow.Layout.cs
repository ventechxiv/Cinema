using System.Numerics;
using Cinema.Shared.Capture;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

internal enum MainView { Home, Share, Decorate, Settings }

/// <summary>A115: the window's frame: theme, title bar (paw, gear), the three tabs, cards.</summary>
internal sealed partial class MainWindow
{
    private const string Title = "KittyCast";
    private static readonly (MainView View, string Label)[] Tabs = [(MainView.Home, "Home"), (MainView.Share, "Share"), (MainView.Decorate, "Decorate")];

    private readonly Theme.Scope theme = new();
    private readonly Dictionary<string, float> cardHeights = [];
    private MainView view = MainView.Home;
    private MainView viewBeforeSettings = MainView.Home;
    private bool scrollToTop;
    private float viewHeight;       // the window's height: cards are as tall as their content, so they can't be asked
    private bool shareSoundOnly;    // Share's switch: "Sound only" instead of "Screen + sound"

    private void AddSettingsButton() => TitleBarButtons.Add(new TitleBarButton
    {
        Icon = FontAwesomeIcon.Cog,
        IconOffset = new Vector2(2, 1),
        ShowTooltip = () => ImGui.SetTooltip("Settings"),
        Click = button => { if (button == ImGuiMouseButton.Left) ToggleSettings(); },
    });

    public override void PreDraw() => theme.Push();

    public override void PostDraw() => theme.Pop();

    /// <summary>Switches to a view (and back to its top).</summary>
    private void Show(MainView wanted)
    {
        if (wanted == MainView.Settings && view != MainView.Settings) viewBeforeSettings = view;
        view = wanted;
        scrollToTop = true;
    }

    private void ToggleSettings() => Show(view == MainView.Settings ? viewBeforeSettings : MainView.Settings);

    /// <summary>/kittycast settings, and the settings button in Dalamud's plugin list.</summary>
    public void OpenSettings()
    {
        Show(MainView.Settings);
        IsOpen = true;
    }

    public override void Draw()
    {
        if (scrollToTop) { ImGui.SetScrollY(0); scrollToTop = false; }
        viewHeight = ImGui.GetWindowSize().Y;
        Theme.TitlePaw(Title);
        DrawTabs();
        if (view != MainView.Decorate) screens.View.CollectMaskNames = false;
        switch (view)
        {
            case MainView.Share: DrawShare(); break;
            case MainView.Decorate: DrawScreens(); break;
            case MainView.Settings: DrawSettings(); break;
            default: DrawHome(); break;
        }
        DrawConsentModal();
        DrawRadioConsentModal(); // A110
        DrawSwitchModal();       // A111
        DrawHomeIpModal();       // A130: before Go live, which it can lead to
        DrawGoLiveModal();
    }

    private void DrawTabs()
    {
        var rowY = ImGui.GetCursorPosY();
        foreach (var (tab, label) in Tabs)
        {
            if (Theme.Pill(label, view == tab)) Show(tab);
            ImGui.SameLine();
        }
        // A docked window has no title bar, so no gear either.
        if (ImGui.IsWindowDocked())
        {
            if (Theme.Pill("Settings", view == MainView.Settings)) ToggleSettings();
            ImGui.SameLine();
        }

        var (status, colour) = StatusLabel();
        var width = ImGui.CalcTextSize(status).X;
        var room = ImGui.GetContentRegionAvail().X - width;
        if (room >= 0)
        {
            // Text after a button on the same line is moved down by the frame padding; take that off again.
            ImGui.SetCursorPos(new Vector2(ImGui.GetCursorPosX() + room, rowY + (34 * Theme.Scale - ImGui.GetTextLineHeight()) / 2 - ImGui.GetStyle().FramePadding.Y));
            ImGui.TextColored(colour, status);
            ImGui.SetCursorPosY(rowY + 34 * Theme.Scale + ImGui.GetStyle().ItemSpacing.Y);
        }
        else
        {
            ImGui.NewLine();
            ImGui.TextColored(colour, status);
        }
    }

    private (string Label, Vector4 Colour) StatusLabel()
    {
        if (live.IsLive) return (live.LiveMode == Cinema.Shared.Ipc.LiveMode.AudioOnly ? "● ON AIR (audio)" : "● LIVE", Theme.Live);
        if (live.IsWatching) return ("Watching", Theme.Good);
        if (audioOnly.IsActive) return ("● AUDIO", Theme.Live);
        if (!controller.IsActive && (controller.IsStopping || audioOnly.IsStopping)) return ("Stopping…", Theme.Warn);
        return controller.State switch
        {
            CaptureState.Capturing => ("● CAPTURING", Theme.Live),
            CaptureState.Starting => ("● STARTING", Theme.Warn),
            CaptureState.Idle => ("Ready", Theme.Good),
            CaptureState.Connecting => ("Connecting…", Theme.Warn),
            _ => ("Offline", Theme.Muted),
        };
    }

    /// <summary>
    /// A rounded panel as tall as its content. ImGui 1.88 can't size a child to its content, so the height
    /// measured in the last frame is used; the content always runs, also while the card is scrolled out of view.
    /// </summary>
    private void Card(string id, Action content)
    {
        var visible = ImGui.BeginChild("##card-" + id, new Vector2(0, cardHeights.GetValueOrDefault(id, 80 * Theme.Scale)), true,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            ImGui.PushTextWrapPos(0); // every line wraps at the card's edge
            content();
            ImGui.PopTextWrapPos();
            if (visible) cardHeights[id] = MathF.Ceiling(ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + ImGui.GetStyle().WindowPadding.Y);
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    /// <summary>The card at the top of a view: one of the cats, a heading and a line.</summary>
    private void PictureCard(string id, Cat cat, string heading, string line) => Card(id, () =>
    {
        var size = 84 * Theme.Scale;
        mascots.Draw(cat, size);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(1, size * 0.08f));
        ImGui.SetWindowFontScale(1.3f);
        ImGui.TextColored(Theme.Accent, heading);
        ImGui.SetWindowFontScale(1f);
        ImGui.TextWrapped(line);
        ImGui.EndGroup();
    });

    /// <summary>A dialog whose text wraps, so no warning is ever cut off. End it with <see cref="EndDialog"/>.</summary>
    private static bool BeginDialog(string title, float width)
    {
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(width * Theme.Scale, 0), ImGuiCond.Always);
        if (!ImGui.BeginPopupModal(title, ref open, ImGuiWindowFlags.NoResize)) return false;
        ImGui.PushTextWrapPos(0);
        return true;
    }

    private static void EndDialog()
    {
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }

    /// <summary>Stays on the line when a button with this label still fits, else starts a new one.</summary>
    private static void NextOnLine(string label)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < ButtonWidth(label)) ImGui.NewLine();
    }

    private static float ButtonWidth(string label) => ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
}
