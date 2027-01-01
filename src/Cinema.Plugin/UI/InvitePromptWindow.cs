using Cinema.Shared.Live;
using Cinema.Shared.Screens;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Cinema.Plugin.UI;

/// <summary>
/// A74: an invite arrived by /tell. Shows who sent it and where it leads; nothing happens until the player
/// presses Join (joining connects to the sender's server, which then sees this PC's IP address).
/// </summary>
internal sealed class InvitePromptWindow : Window
{
    private readonly MainWindow main;
    private readonly Theme.Scope theme = new();
    private string? code;
    private string sender = "";
    private Invite? invite;
    private RoomCodeInfo? room;
    private ScreenCodeInfo? layout;  // A89: a screen code posted in chat
    private string? layoutResult;    // what using it did, shown until closed

    /// <summary>A100: the player ignored or closed an offer from this sender (quiets them for a while).</summary>
    public Action<string>? Dismissed { get; set; }

    /// <summary>A151: a newer offer replaces the one shown; its buttons wait a moment, so a click meant for the old one does nothing.</summary>
    private const long SettleMs = 1000;
    private long shownAt;
    private bool trustRoom; // A158

    private void Appear()
    {
        layoutResult = null; // A152: what the last screen code did must not cover this offer
        trustRoom = false;
        shownAt = Environment.TickCount64;
        IsOpen = true;
    }

    private bool Settling => Environment.TickCount64 - shownAt < SettleMs;

    public InvitePromptWindow(MainWindow main)
        : base("KittyCast invite###CinemaInvite", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.main = main;
        IsOpen = false;
    }

    /// <summary>Shows the invite (the newest one replaces an unanswered older one).</summary>
    public void Offer(string inviteCode, string from, Invite parsed)
    {
        code = inviteCode;
        sender = from;
        invite = parsed;
        room = null;
        layout = null;
        Appear();
    }

    /// <summary>A81: a room code posted in chat.</summary>
    public void OfferRoom(string roomCode, string from, RoomCodeInfo parsed)
    {
        code = roomCode;
        sender = from;
        room = parsed;
        invite = null;
        layout = null;
        Appear();
    }

    /// <summary>A89: a screen code posted in chat. Nothing changes until the player presses Use.</summary>
    public void OfferScreens(string screenCode, string from, ScreenCodeInfo parsed)
    {
        code = screenCode;
        sender = from;
        layout = parsed;
        room = null;
        invite = null;
        Appear();
    }

    /// <summary>A100: closing the window without answering counts as dismissing it.</summary>
    public override void OnClose()
    {
        if (code is not null) Dismissed?.Invoke(sender);
        code = null;
        layoutResult = null;
    }

    public override void PreDraw() => theme.Push();

    public override void PostDraw() => theme.Pop();

    public override void Draw()
    {
        if (layoutResult is not null)
        {
            ImGui.TextUnformatted(layoutResult);
            if (Theme.BigButton("Close", 140 * Theme.Scale)) { layoutResult = null; IsOpen = false; }
            return;
        }
        if (code is not null && layout is not null)
        {
            DrawScreens(layout);
            return;
        }
        if (code is not null && room is not null)
        {
            DrawRoom(room);
            return;
        }
        if (code is null || invite is null)
        {
            IsOpen = false;
            return;
        }
        var host = LiveText.ServerLabel(invite.ServerUrl, "their own PC"); // A140
        ImGui.TextColored(Theme.Good, $"{MainWindow.SafeLabel(sender)} invited you to watch.");
        ImGui.Text($"Room \"{MainWindow.SafeLabel(invite.Room)}\" on {MainWindow.SafeLabel(host)}");
        ImGui.TextColored(Theme.Muted, $"You would appear as \"{MainWindow.SafeLabel(invite.GuestName)}\". Valid until {invite.Expires.ToLocalTime():g}.");
        ImGui.TextColored(Theme.Muted, "Joining connects you to their server, which sees your IP address.");
        ImGui.Spacing();
        ImGui.BeginDisabled(Settling);
        if (Theme.MainButton("Join", 160 * Theme.Scale))
        {
            main.AcceptInvite(code);
            code = null;
            IsOpen = false;
        }
        ImGui.SameLine();
        if (Theme.BigButton("Ignore", 140 * Theme.Scale))
        {
            Dismissed?.Invoke(sender);
            code = null;
            IsOpen = false;
        }
        ImGui.EndDisabled();
    }

    private void DrawScreens(ScreenCodeInfo info)
    {
        var (label, note) = main.DescribeScreenCode(info);
        ImGui.TextColored(Theme.Good, $"{MainWindow.SafeLabel(sender)} shared a KittyCast screen layout.");
        ImGui.Text(label);
        ImGui.TextColored(Theme.Muted, note);
        ImGui.Spacing();
        ImGui.BeginDisabled(Settling);
        if (Theme.MainButton("Use these screens", 180 * Theme.Scale))
        {
            layoutResult = main.UseScreenCode(info);
            code = null;
            layout = null;
        }
        ImGui.SameLine();
        if (Theme.BigButton("Ignore", 140 * Theme.Scale))
        {
            Dismissed?.Invoke(sender);
            code = null;
            layout = null;
            IsOpen = false;
        }
        ImGui.EndDisabled();
    }

    private void DrawRoom(RoomCodeInfo info)
    {
        var host = LiveText.ServerLabel(info.ServerUrl, "their own PC"); // A140
        ImGui.TextColored(Theme.Good, $"{MainWindow.SafeLabel(sender)} posted a KittyCast room code.");
        ImGui.Text($"Room \"{MainWindow.SafeLabel(info.Room)}\" on {MainWindow.SafeLabel(host)}");
        ImGui.TextColored(Theme.Muted, $"You would appear as \"{MainWindow.SafeLabel(main.DisplayNameForRooms)}\" (you can change your name in Settings).");
        ImGui.TextColored(Theme.Muted, "Joining connects you to their server, which sees your IP address.");
        if (main.OffersTrust)
        {
            ImGui.Checkbox("Join this room by itself next time##trust", ref trustRoom);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("When this room goes live, or this code is posted in chat again, you join without being asked.\nTurn it off under My rooms, or for all rooms in Settings.");
        }
        ImGui.Spacing();
        ImGui.BeginDisabled(Settling);
        if (Theme.MainButton("Join", 160 * Theme.Scale))
        {
            main.AcceptInvite(code!, trustRoom && main.OffersTrust);
            code = null;
            room = null;
            IsOpen = false;
        }
        ImGui.SameLine();
        if (Theme.BigButton("Ignore", 140 * Theme.Scale))
        {
            Dismissed?.Invoke(sender);
            code = null;
            room = null;
            IsOpen = false;
        }
        ImGui.EndDisabled();
    }
}
