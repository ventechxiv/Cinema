using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

/// <summary>
/// A130: this PC's own room code was posted in a group channel. Says once per code what that means;
/// nothing is blocked or changed unless the player presses New room code.
/// </summary>
internal sealed class HomeCodeNoticeWindow : Window
{
    private readonly MainWindow main;
    private readonly Theme.Scope theme = new();
    private bool replaced;

    public HomeCodeNoticeWindow(MainWindow main)
        : base("KittyCast: room code posted###CinemaHomeCode",
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing)
    {
        this.main = main;
        IsOpen = false;
    }

    public void Show()
    {
        replaced = false;
        IsOpen = true;
    }

    public override void PreDraw() => theme.Push();

    public override void PostDraw() => theme.Pop();

    public override void Draw()
    {
        if (replaced)
        {
            ImGui.TextUnformatted("New room code made: the old one no longer works. Copy the new one under Share.");
            ImGui.TextColored(Theme.Muted, "People who saw the old code may still have your IP address.");
        }
        else
        {
            ImGui.TextUnformatted("Your room code was posted in chat.");
            ImGui.TextUnformatted(HomeIpNotice.InChannel);
        }
        ImGui.Spacing();
        if (!replaced)
        {
            if (Theme.Button("New room code##homeCodeNew"))
            {
                main.NewRoomCode();
                replaced = true;
            }
            ImGui.SameLine();
        }
        if (Theme.Button("OK##homeCodeOk")) IsOpen = false;
    }
}
