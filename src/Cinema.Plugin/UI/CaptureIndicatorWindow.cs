using System.Numerics;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

/// <summary>
/// Persistent "you are capturing" indicator. Shown whenever capture is active, even with the
/// main window closed; it has no close button.
/// </summary>
internal sealed class CaptureIndicatorWindow : Window
{
    private readonly CaptureController controller;
    private readonly LiveController live;
    private readonly Configuration config;
    private readonly Action stop;

    public CaptureIndicatorWindow(CaptureController controller, LiveController live, Configuration config, Action stop)
        : base("KittyCast capture indicator###CinemaIndicator",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse)
    {
        this.controller = controller;
        this.live = live;
        this.config = config;
        this.stop = stop;
        IsOpen = true;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
    }

    public override bool DrawConditions() => controller.IsActive || live.IsLive;

    private bool positioned;

    public override void PreDraw()
    {
        // ImGui may only be queried during a frame, so the default position is set here, not in the constructor.
        if (!positioned)
        {
            Position = new Vector2(ImGui.GetMainViewport().Size.X / 2 - 180, 12);
            PositionCondition = ImGuiCond.FirstUseEver;
            positioned = true;
        }
        Flags = config.IndicatorLocked ? Flags | ImGuiWindowFlags.NoMove : Flags & ~ImGuiWindowFlags.NoMove;
    }

    public override void Draw()
    {
        var pulse = 0.55f + 0.45f * MathF.Abs(MathF.Sin((float)ImGui.GetTime() * 2.5f));
        ImGui.TextColored(Theme.Live with { W = pulse }, "●");
        ImGui.SameLine();
        var source = controller.ActiveSource?.Name ?? "a source";
        source = MainWindow.SafeLabel(source);
        if (source.Length > 40) source = source[..40] + "…";
        ImGui.TextUnformatted($"KittyCast is capturing {source} · {Theme.FormatDuration(controller.Duration)}");
        if (controller.MicLive)
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.Live, "· MIC ON");
        }
        if (live.IsLive)
        {
            ImGui.SameLine();
            var status = live.BroadcastStatus;
            var text = live.BroadcastState switch
            {
                LiveState.Live => $"· LIVE ({status?.Viewers ?? 0} in room)",
                LiveState.Reconnecting => "· LIVE (reconnecting…)",
                _ => "· GOING LIVE…",
            };
            ImGui.TextColored(Theme.Live, text);
        }
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.StopButton);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.StopButtonHover);
        if (ImGui.SmallButton("Stop##indicator")) stop();
        ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stop capturing now (also: /kittycast stop, or Ctrl+Shift+F12 anywhere).");
    }
}
