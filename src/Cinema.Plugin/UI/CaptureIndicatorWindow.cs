using System.Numerics;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

/// <summary>
/// Persistent "you are capturing" indicator. Shown whenever capture is active, even with the
/// main window closed; it has no close button. A180: it can be small, never hidden (<see cref="SmallIndicator"/>).
/// </summary>
internal sealed class CaptureIndicatorWindow : Window
{
    private readonly CaptureController controller;
    private readonly AudioOnlyController audioOnly;
    private readonly LiveController live;
    private readonly Configuration config;
    private readonly Action stop;

    public CaptureIndicatorWindow(CaptureController controller, AudioOnlyController audioOnly, LiveController live, Configuration config, Action stop)
        : base("KittyCast capture indicator###CinemaIndicator",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse)
    {
        this.controller = controller;
        this.audioOnly = audioOnly;
        this.live = live;
        this.config = config;
        this.stop = stop;
        IsOpen = true;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
    }

    public override bool DrawConditions()
    {
        var shown = controller.IsActive || audioOnly.IsActive || live.IsLive || controller.IsStopping || audioOnly.IsStopping;
        if (!shown) small.Reset();
        return shown;
    }

    private readonly SmallIndicator small = new();

    /// <summary>A180: whether to draw the small form now. Also keeps the bar's right end, with Stop, on the screen.</summary>
    private bool DrawSmall()
    {
        var active = controller.IsActive || audioOnly.IsActive || live.IsLive;
        var label = SmallIndicator.Label(live.IsLive, live.BroadcastState, live.IsLive ? live.LiveMode == Cinema.Shared.Ipc.LiveMode.AudioOnly : audioOnly.IsActive,
            audioOnly.IsActive ? audioOnly.MicLive : controller.MicLive);
        // Also while a button in it is held down, or pressing Stop would close the bar before the click counts.
        var pointed = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem | ImGuiHoveredFlags.AllowWhenBlockedByPopup);
        var isSmall = small.IsSmall(config.IndicatorSmall, label, !active || live.BroadcastState == LiveState.Reconnecting, pointed, Environment.TickCount64);

        var pos = ImGui.GetWindowPos();
        var width = ImGui.GetWindowWidth();
        var row = ImGui.GetWindowHeight() / 2; // the row Stop is on (A188)
        // The screen under its right end, where Stop is: a bar left across two screens stays there.
        // If that end is on no screen, the screen its left end is on (A187), so it is pulled back there.
        var (screenPos, screenSize) = PlayerWindow.ScreenAround(pos + new Vector2(width - 1, row), pos + new Vector2(1, row));
        var x = small.PlaceX(pos.X, width, isSmall, ImGui.IsMouseDown(ImGuiMouseButton.Left), screenPos.X, screenPos.X + screenSize.X);
        if (x != pos.X) ImGui.SetWindowPos(pos with { X = x });

        if (isSmall) ImGui.TextColored(Theme.Live, label);
        return isSmall;
    }

    private bool positioned;
    private readonly Theme.Scope theme = new();

    public override void PreDraw()
    {
        // ImGui may only be queried during a frame, so the default position is set here, not in the constructor.
        if (!positioned)
        {
            var game = ImGui.GetMainViewport();
            Position = game.Pos + new Vector2(game.Size.X / 2 - 180, 12); // A171: on the game window, wherever it is
            PositionCondition = ImGuiCond.FirstUseEver;
            positioned = true;
        }
        Flags = config.IndicatorLocked ? Flags | ImGuiWindowFlags.NoMove : Flags & ~ImGuiWindowFlags.NoMove;
        theme.Push();
    }

    public override void PostDraw() => theme.Pop();

    public override void Draw()
    {
        var pulse = 0.55f + 0.45f * MathF.Abs(MathF.Sin((float)ImGui.GetTime() * 2.5f));
        ImGui.TextColored(Theme.Live with { W = pulse }, "●");
        ImGui.SameLine();
        if (DrawSmall()) return;
        if (!controller.IsActive && !audioOnly.IsActive && !live.IsLive)
        {
            ImGui.TextUnformatted("KittyCast is stopping the capture…"); // A134: stays until it is confirmed
            if (controller.StoppingFor > FreezeHelp.ShowAfter || audioOnly.StoppingFor > FreezeHelp.ShowAfter)
                foreach (var step in FreezeHelp.Steps.Skip(1)) ImGui.TextUnformatted(step);
            return;
        }
        var audioOnlyActive = audioOnly.IsActive;
        var source = audioOnlyActive ? audioOnly.SourceLabel ?? "audio" : controller.ActiveSource?.Name ?? "a source";
        source = MainWindow.SafeLabel(source);
        if (source.Length > 40) source = source[..40] + "…";
        // A110: an audio-only session says so: "Capturing audio: <source>".
        ImGui.TextUnformatted(audioOnlyActive
            ? $"KittyCast · Capturing audio: {source} · {Theme.FormatDuration(audioOnly.Duration)}"
            : $"KittyCast is capturing {source} · {Theme.FormatDuration(controller.Duration)}");
        if (audioOnlyActive ? audioOnly.MicLive : controller.MicLive)
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.Live, "· MIC ON");
        }
        if (live.IsLive)
        {
            ImGui.SameLine();
            var status = live.BroadcastStatus;
            var audioOnlyLive = live.LiveMode == Cinema.Shared.Ipc.LiveMode.AudioOnly;
            var text = live.BroadcastState switch
            {
                LiveState.Live when audioOnlyLive => $"· ON AIR (audio) ({status?.Viewers ?? 0} in room)",
                LiveState.Live => $"· LIVE ({status?.Viewers ?? 0} in room)",
                LiveState.Reconnecting => "· LIVE (reconnecting…)",
                _ => "· GOING LIVE…",
            };
            ImGui.TextColored(Theme.Live, text);
        }
        ImGui.SameLine();
        if (Theme.StopSmallButton("Stop##indicator") && small.StopReady(Environment.TickCount64)) stop();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stop capturing now (also: /kittycast stop, or Ctrl+Shift+F12 anywhere).");
    }
}
