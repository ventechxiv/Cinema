using Cinema.Plugin.UI;
using Cinema.Shared.Live;
using Cinema.Shared.Screens;
using Dalamud.Game.Chat;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text;
using Dalamud.Plugin.Services;

namespace Cinema.Plugin;

/// <summary>
/// A74: invites from the game itself.
/// <list type="bullet">
/// <item>Right-click a player → "Invite to Cinema": a short invite is put on the clipboard as a ready
/// "/tell Name@World code" line. The player pastes it into chat and sends it; Cinema never sends chat.</item>
/// <item>A /tell that contains a short invite opens a prompt with Join and Ignore; nothing joins by itself.</item>
/// </list>
/// </summary>
internal sealed class InviteService : IDisposable
{
    /// <summary>The game's chat input takes at most 500 characters.</summary>
    private const int MaxChatLine = 500;

    private readonly IContextMenu contextMenu;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly MainWindow main;
    private readonly InvitePromptWindow prompt;
    private readonly Configuration config;
    private string? pendingClipboard;
    private string? lastOffered;

    public InviteService(IContextMenu contextMenu, IChatGui chat, IPluginLog log, MainWindow main, InvitePromptWindow prompt, Configuration config)
    {
        this.config = config;
        this.contextMenu = contextMenu;
        this.chat = chat;
        this.log = log;
        this.main = main;
        this.prompt = prompt;
        contextMenu.OnMenuOpened += OnMenuOpened;
        chat.ChatMessageUnhandled += OnChatMessage;
    }

    /// <summary>Called from the draw loop: the clipboard is set inside an ImGui frame.</summary>
    public void Draw()
    {
        if (pendingClipboard is null) return;
        Dalamud.Bindings.ImGui.ImGui.SetClipboardText(pendingClipboard);
        pendingClipboard = null;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.MenuType != ContextMenuType.Default || args.Target is not MenuTargetDefault target) return;
        var name = target.TargetName;
        var world = target.TargetHomeWorld.ValueNullable?.Name.ExtractText();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(world) || target.TargetHomeWorld.RowId == 0) return;
        if (!main.CanInvite) return; // no server or room set up: nothing to invite to
        args.AddMenuItem(new MenuItem
        {
            Name = "Invite to KittyCast",
            UseDefaultPrefix = true,
            OnClicked = _ => Invite(name, world),
        });
    }

    private void Invite(string name, string world)
    {
        // A97: "Guest" unless the player opted in to the first name (then it goes to the server in the pass).
        var guest = LiveText.RightClickGuestName(name, config.InviteUsesFirstName);
        var code = main.CreateInvite(guest, out var problem, out var validUntil);
        if (code is null)
        {
            chat.PrintError($"[KittyCast] Could not make an invite: {problem}");
            return;
        }
        var line = $"/tell {name}@{world} {code}";
        if (line.Length > MaxChatLine)
        {
            chat.PrintError($"[KittyCast] The invite is too long for chat ({line.Length} characters). Use a shorter server address or room name.");
            return;
        }
        pendingClipboard = line;
        chat.Print($"[KittyCast] Invite for {name} to room \"{main.InviteRoom}\" copied (valid until {validUntil:g}). Click the chat box, paste (Ctrl+V) and press Enter to send it.");
        log.Information($"Invite made by right-click for a player on {world}, room {main.InviteRoom}.");
    }

    private static readonly HashSet<XivChatType> RoomChannels =
    [
        XivChatType.TellIncoming, XivChatType.FreeCompany, XivChatType.Party, XivChatType.CrossParty, XivChatType.Alliance,
        XivChatType.Ls1, XivChatType.Ls2, XivChatType.Ls3, XivChatType.Ls4, XivChatType.Ls5, XivChatType.Ls6, XivChatType.Ls7, XivChatType.Ls8,
        XivChatType.CrossLinkShell1, XivChatType.CrossLinkShell2, XivChatType.CrossLinkShell3, XivChatType.CrossLinkShell4,
        XivChatType.CrossLinkShell5, XivChatType.CrossLinkShell6, XivChatType.CrossLinkShell7, XivChatType.CrossLinkShell8,
    ];

    private void OnChatMessage(IChatMessage message)
    {
        // A81: room codes are meant for groups, so they are also picked up in FC, party and linkshell chat.
        if (RoomChannels.Contains(message.LogKind) && RoomCode.Find(message.Message.TextValue) is { } roomCode && roomCode != lastOffered)
        {
            lastOffered = roomCode;
            var poster = message.Sender.TextValue;
            if (main.IsOwnRoomCode(roomCode)) return; // the host posting their own code
            if (RoomCode.TryParse(roomCode, out var info, out var roomProblem))
            {
                prompt.OfferRoom(roomCode, string.IsNullOrWhiteSpace(poster) ? "Someone" : poster, info!);
                log.Information("A KittyCast room code arrived in chat; asking the player.");
            }
            else chat.PrintError($"[KittyCast] A KittyCast room code from {poster} could not be used: {roomProblem}");
            return;
        }
        // A89: a shared screen layout, from the same group channels.
        if (RoomChannels.Contains(message.LogKind) && ScreenCode.Find(message.Message.TextValue) is { } screenCode && screenCode != lastOffered)
        {
            lastOffered = screenCode;
            if (main.IsOwnScreenCode(screenCode)) return; // the player posting their own layout
            var poster = message.Sender.TextValue;
            if (ScreenCode.TryParse(screenCode, out var layout, out var layoutProblem))
            {
                prompt.OfferScreens(screenCode, string.IsNullOrWhiteSpace(poster) ? "Someone" : poster, layout!);
                log.Information("A KittyCast screen code arrived in chat; asking the player.");
            }
            else chat.PrintError($"[KittyCast] A KittyCast screen code from {poster} could not be used: {layoutProblem}");
            return;
        }
        if (message.LogKind != XivChatType.TellIncoming) return;
        var code = InviteCode.FindShortCode(message.Message.TextValue);
        if (code is null || code == lastOffered) return;
        lastOffered = code;
        var from = message.Sender.TextValue;
        if (InviteCode.TryParse(code, DateTimeOffset.UtcNow, out var invite, out var problem))
        {
            prompt.Offer(code, string.IsNullOrWhiteSpace(from) ? "Someone" : from, invite!);
            log.Information("A KittyCast invite arrived by tell; asking the player.");
        }
        else
        {
            chat.PrintError($"[KittyCast] A KittyCast invite from {from} could not be used: {problem}");
        }
    }

    public void Dispose()
    {
        contextMenu.OnMenuOpened -= OnMenuOpened;
        chat.ChatMessageUnhandled -= OnChatMessage;
    }
}
