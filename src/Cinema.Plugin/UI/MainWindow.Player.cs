using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>A129: the media player's card in Settings.</summary>
internal sealed partial class MainWindow
{
    /// <summary>The player window, set by the plugin after construction: whether it is open, and opening or closing it.</summary>
    public Func<bool>? PlayerOpen { get; set; }
    public Action? TogglePlayer { get; set; }

    private void DrawPlayerSettings()
    {
        ImGui.TextColored(Theme.Accent, "Media player");
        ImGui.TextWrapped("A small window with Previous, Play/Pause and Next for the app you share, such as Spotify or YouTube in your browser. Only you see it, and only you can press its buttons.");
        if (Theme.Button(PlayerOpen?.Invoke() == true ? "Hide the player##player" : "Show the player##player")) TogglePlayer?.Invoke();
        var auto = config.PlayerAutoOpen;
        if (ImGui.Checkbox("Open it when I share an app with media controls##playerAuto", ref auto)) { config.PlayerAutoOpen = auto; save(); }
        var locked = config.PlayerLocked;
        if (ImGui.Checkbox("Lock it in place##playerLock", ref locked)) { config.PlayerLocked = locked; save(); }
        var hidden = config.PlayerWithHiddenUi;
        if (ImGui.Checkbox("Keep it visible when the game UI is hidden##playerHidden", ref hidden)) { config.PlayerWithHiddenUi = hidden; save(); }
        var ears = config.CatEars;
        if (ImGui.Checkbox("Cat ears##catEars", ref ears)) { config.CatEars = ears; save(); }
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "For macros and hotbars: /kittycast player, play, pause, playpause, next, prev.");
        ImGui.PopTextWrapPos();
    }
}
