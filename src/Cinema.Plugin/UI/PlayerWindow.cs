using System.Numerics;
using Cinema.Shared.Ipc;
using Cinema.Shared.Player;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

/// <summary>
/// A129: the media player. For whoever is sharing: Previous, Play/Pause and Next for the app being shared, large with
/// the song's name or as a small pill. Drag it anywhere that isn't a button. Someone who only watches a room gets no
/// buttons here (their volume and the now-playing line come to this same window with Radio Part 2).
/// </summary>
internal sealed class PlayerWindow : Window
{
    private const ImGuiWindowFlags BaseFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoResize
        | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking
        | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;

    private const string AppsPopup = "##playerApps";
    private const string ListenerText = "The buttons are for whoever is sharing.";

    private readonly Configuration config;
    private readonly Action save;
    private readonly PlayerController player;
    private readonly Func<PlayerRole> role;
    private readonly Theme.Scope theme = new();
    private Vector2 lastSize;
    private Vector2 position;
    private (Vector2 Position, Vector2 Size) screen;

    public PlayerWindow(Configuration config, Action save, PlayerController player, Func<PlayerRole> role)
        : base("KittyCast player###CinemaPlayer", BaseFlags)
    {
        this.config = config;
        this.save = save;
        this.player = player;
        this.role = role;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
        AllowPinning = false;
        AllowClickthrough = false;
    }

    private bool HasButtons => role() == PlayerRole.Host && player.Status is { Available: true };

    /// <summary>What to say instead of the buttons, so there are never dead ones.</summary>
    private string Message => role() == PlayerRole.Listener ? ListenerText
        : player.Status is not null ? PlayerController.NoControls
        : "Looking for media controls…";

    private static float PillHeight => 48 * Theme.Scale;

    private Vector2 WindowSize()
    {
        var s = Theme.Scale;
        if (!config.PlayerMinimised) return new Vector2(300, 138) * s;
        var content = HasButtons ? (30 + 8 + 38 + 8 + 30) * s : ImGui.CalcTextSize(Message).X;
        return new Vector2(content + (16 + 8 + 20 + 12) * s, PillHeight);
    }

    public override void PreDraw()
    {
        var size = WindowSize();
        var viewport = ImGui.GetMainViewport();
        if (lastSize == Vector2.Zero)
            ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * new Vector2(0.5f, 0.72f) - size / 2, ImGuiCond.FirstUseEver);
        else if (size != lastSize)
        {
            // Grown near an edge: back onto the screen.
            var kept = PlayerWindowRules.KeepOnScreen(position, size, screen.Position, screen.Size);
            if (kept != position) ImGui.SetNextWindowPos(kept);
        }
        lastSize = size;
        ImGui.SetNextWindowSize(size);
        Flags = config.PlayerLocked ? BaseFlags | ImGuiWindowFlags.NoMove : BaseFlags;
        theme.Push();
        theme.Var(ImGuiStyleVar.WindowMinSize, Vector2.One);
        theme.Var(ImGuiStyleVar.WindowPadding, new Vector2(14, 10) * Theme.Scale);
        if (config.PlayerMinimised) theme.Var(ImGuiStyleVar.WindowRounding, PillHeight / 2);
    }

    public override void PostDraw() => theme.Pop();

    public override void Draw()
    {
        position = ImGui.GetWindowPos();
        screen = ScreenAround(position + ImGui.GetWindowSize() / 2);
        if (config.CatEars) Theme.CatEars(position, lastSize.X, (config.PlayerMinimised ? PillHeight / 2 : 16 * Theme.Scale) + 4 * Theme.Scale);
        if (config.PlayerMinimised) DrawPill();
        else DrawFull();
    }

    /// <summary>
    /// The area to stay inside: the game window, or (A174) the monitor when the player was dragged out of the game.
    /// Out there the window's own viewport is only as large as the window, so it says nothing about the edges.
    /// </summary>
    private static unsafe (Vector2 Position, Vector2 Size) ScreenAround(Vector2 middle)
    {
        var game = ImGui.GetMainViewport();
        var own = ImGui.GetWindowViewport();
        if (own.ID == game.ID) return (game.Pos, game.Size);
        ref var monitors = ref ImGui.GetPlatformIO().Monitors;
        for (var i = 0; i < monitors.Size; i++)
        {
            var m = monitors.Data[i];
            var end = m.WorkPos + m.WorkSize;
            if (middle.X >= m.WorkPos.X && middle.Y >= m.WorkPos.Y && middle.X < end.X && middle.Y < end.Y) return (m.WorkPos, m.WorkSize);
        }
        return (own.Pos, own.Size);
    }

    private void DrawPill()
    {
        var s = Theme.Scale;
        if (HasButtons)
        {
            DrawButtons(16 * s, PillHeight / 2, 8 * s);
        }
        else
        {
            var text = Message;
            ImGui.SetCursorPos(new Vector2(16 * s, (PillHeight - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextColored(Theme.Muted, text);
        }
        ImGui.SetCursorPos(new Vector2(lastSize.X - 32 * s, PillHeight / 2 - 10 * s));
        if (Theme.IconButton("expand", FontAwesomeIcon.ChevronDown, 20 * s)) SetMinimised(false);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Show the app and song");
    }

    private void DrawFull()
    {
        var s = Theme.Scale;
        var small = 22 * s;
        var right = lastSize.X - 12 * s;
        var status = role() == PlayerRole.Host ? player.Status : null;

        ImGui.SetCursorPos(new Vector2(right - small, 10 * s));
        if (Theme.IconButton("minimise", FontAwesomeIcon.ChevronUp, small)) SetMinimised(true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Shrink to just the buttons");
        ImGui.SetCursorPos(new Vector2(right - 2 * small - 6 * s, 10 * s));
        if (Theme.IconButton("lock", config.PlayerLocked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen, small))
        {
            config.PlayerLocked = !config.PlayerLocked;
            save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(config.PlayerLocked ? "Locked in place. Click to unlock." : "Lock it in place. The buttons keep working.");

        var left = 16 * s;
        var room = right - 2 * small - 12 * s - left;
        if (status is not { Available: true })
        {
            ImGui.SetCursorPos(new Vector2(left, 12 * s));
            ImGui.TextColored(Theme.Accent, "KittyCast player");
            ImGui.SetCursorPos(new Vector2(left, 48 * s));
            ImGui.PushTextWrapPos(right);
            ImGui.TextColored(Theme.Text, Message);
            ImGui.SetCursorPosX(left);
            if (role() == PlayerRole.Listener) ImGui.TextColored(Theme.Muted, "Volume and Leave are on Home.");
            else if (player.Status is not null) ImGui.TextColored(Theme.Muted, "Start something in your music app or browser.");
            ImGui.PopTextWrapPos();
            return;
        }

        // Which app, and the list when there is more than one.
        ImGui.SetCursorPos(new Vector2(left, 12 * s));
        if (status.Apps.Count > 1)
        {
            ImGui.SetCursorPosY(10 * s);
            if (Theme.IconButton("apps", FontAwesomeIcon.Bars, small)) ImGui.OpenPopup(AppsPopup);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Choose which app the buttons control");
            ImGui.SetCursorPos(new Vector2(left + small + 6 * s, 12 * s));
            room -= small + 6 * s;
        }
        ImGui.TextColored(Theme.Accent, Theme.Ellipsis(MainWindow.SafeLabel(status.AppName ?? ""), room));
        DrawAppList(status);

        var width = right - left;
        ImGui.SetCursorPos(new Vector2(left, 38 * s));
        ImGui.TextColored(Theme.Text, Theme.Ellipsis(MainWindow.SafeLabel(status.Title ?? (status.State == PlayerPlayState.Playing ? "Playing" : "Paused")), width));
        if (status.Title is not null && ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(status.Title);
            ImGui.EndTooltip();
        }
        if (status.Artist is not null)
        {
            ImGui.SetCursorPos(new Vector2(left, 58 * s));
            ImGui.TextColored(Theme.Muted, Theme.Ellipsis(MainWindow.SafeLabel(status.Artist), width));
        }
        const float row = 34 + 14 + 42 + 14 + 34;
        DrawButtons((lastSize.X - row * s) / 2, 108 * s, 14 * s, 34 * s, 42 * s);
    }

    private void DrawAppList(PlayerStatus status)
    {
        if (!ImGui.BeginPopup(AppsPopup)) return;
        ImGui.TextColored(Theme.Muted, "Control");
        if (ImGui.Selectable("Automatic (the app you share)##playerAuto", player.Chosen is null)) player.Choose(null);
        for (var i = 0; i < status.Apps.Count; i++)
        {
            var app = status.Apps[i];
            if (ImGui.Selectable($"{MainWindow.SafeLabel(app.Name)}##playerApp{i}", player.Chosen == app.Id)) player.Choose(app.Id);
        }
        ImGui.EndPopup();
    }

    /// <summary>Previous, Play/Pause, Next, centred on <paramref name="centreY"/>. Greyed out when the app doesn't have them.</summary>
    private void DrawButtons(float x, float centreY, float gap, float side = 0, float middle = 0)
    {
        if (player.Status is not { } status) return;
        if (side == 0) (side, middle) = (30 * Theme.Scale, 38 * Theme.Scale);
        var playing = status.State == PlayerPlayState.Playing;
        Button("previous", FontAwesomeIcon.StepBackward, side, status.CanPrevious, false, PlayerButton.Previous, "Previous");
        Button("play", playing ? FontAwesomeIcon.Pause : FontAwesomeIcon.Play, middle, playing ? status.CanPause : status.CanPlay, true,
            playing ? PlayerButton.Pause : PlayerButton.Play, playing ? "Pause" : "Play");
        Button("next", FontAwesomeIcon.StepForward, side, status.CanNext, false, PlayerButton.Next, "Next");

        void Button(string id, FontAwesomeIcon icon, float size, bool enabled, bool main, PlayerButton press, string tip)
        {
            ImGui.SetCursorPos(new Vector2(x, centreY - size / 2));
            x += size + gap;
            if (Theme.RoundButton(id, icon, size, main, enabled)) player.Press(press, command: false);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(enabled ? tip : $"{tip}: {MainWindow.SafeLabel(status.AppName ?? "this app")} doesn't offer this now");
        }
    }

    private void SetMinimised(bool on)
    {
        config.PlayerMinimised = on;
        save();
    }
}
