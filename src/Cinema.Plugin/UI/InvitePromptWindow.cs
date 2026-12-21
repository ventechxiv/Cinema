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
        IsOpen = true;
    }

    /// <summary>A81: a room code posted in chat.</summary>
    public void OfferRoom(string roomCode, string from, RoomCodeInfo parsed)
    {
        code = roomCode;
        sender = from;
        room = parsed;
        invite = null;
        layout = null;
        IsOpen = true;
    }

    /// <summary>A89: a screen code posted in chat. Nothing changes until the player presses Use.</summary>
    public void OfferScreens(string screenCode, string from, ScreenCodeInfo parsed)
    {
        code = screenCode;
        sender = from;
        layout = parsed;
        layoutResult = null;
        room = null;
        invite = null;
        IsOpen = true;
    }

    /// <summary>A100: closing the window without answering counts as dismissing it.</summary>
    public override void OnClose()
    {
        if (code is not null) Dismissed?.Invoke(sender);
        code = null;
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
        var host = Uri.TryCreate(invite.ServerUrl, UriKind.Absolute, out var uri) ? uri.Host : "?";
        ImGui.TextColored(Theme.Good, $"{MainWindow.SafeLabel(sender)} invited you to watch.");
        ImGui.Text($"Room \"{MainWindow.SafeLabel(invite.Room)}\" on {MainWindow.SafeLabel(host)}");
        ImGui.TextColored(Theme.Muted, $"You would appear as \"{MainWindow.SafeLabel(invite.GuestName)}\". Valid until {invite.Expires.ToLocalTime():g}.");
        ImGui.TextColored(Theme.Muted, "Joining connects you to their server, which sees your IP address.");
        ImGui.Spacing();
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
    }

    private void DrawScreens(ScreenCodeInfo info)
    {
        var (label, note) = main.DescribeScreenCode(info);
        ImGui.TextColored(Theme.Good, $"{MainWindow.SafeLabel(sender)} shared a KittyCast screen layout.");
        ImGui.Text(label);
        ImGui.TextColored(Theme.Muted, note);
        ImGui.Spacing();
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
    }

    private void DrawRoom(RoomCodeInfo info)
    {
        var host = Uri.TryCreate(info.ServerUrl, UriKind.Absolute, out var uri) ? uri.Host : "?";
        ImGui.TextColored(Theme.Good, $"{MainWindow.SafeLabel(sender)} posted a KittyCast room code.");
        ImGui.Text($"Room \"{MainWindow.SafeLabel(info.Room)}\" on {MainWindow.SafeLabel(host)}");
        ImGui.TextColored(Theme.Muted, $"You would appear as \"{MainWindow.SafeLabel(main.DisplayNameForRooms)}\" (your display name in Settings).");
        ImGui.TextColored(Theme.Muted, "Joining connects you to their server, which sees your IP address.");
        ImGui.Spacing();
        if (Theme.MainButton("Join", 160 * Theme.Scale))
        {
            main.AcceptInvite(code!);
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
    }
}
