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
    private readonly HomeCodeNoticeWindow homeCodeNotice;
    private readonly Action save;
    private string? pendingClipboard;
    private string? postedHomeCode; // A130: own room code seen in a group channel, waiting to be mentioned
    private readonly ICondition condition;
    private readonly ChatOfferGate<Action> offers = new(); // A100

    public InviteService(IContextMenu contextMenu, IChatGui chat, IPluginLog log, MainWindow main, InvitePromptWindow prompt,
        HomeCodeNoticeWindow homeCodeNotice, Configuration config, Action save,
        ICondition condition)
    {
        this.config = config;
        this.save = save;
        this.homeCodeNotice = homeCodeNotice;
        this.condition = condition;
        prompt.Dismissed = who => offers.Dismissed(who, DateTime.UtcNow);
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
        if (offers.HasHeld && offers.TakeWhenFree(PlayState.Busy(condition)) is { } held) held(); // A100
        MentionHomeCode(); // A130
        if (pendingClipboard is null) return;
        Dalamud.Bindings.ImGui.ImGui.SetClipboardText(pendingClipboard);
        pendingClipboard = null;
    }

    /// <summary>A130: once per code, and only once the player is out of combat or the duty.</summary>
    private void MentionHomeCode()
    {
        if (postedHomeCode is not { } code || PlayState.Busy(condition)) return;
        postedHomeCode = null;
        // Replaced meanwhile: the posted code no longer lets anyone in.
        if (!main.IsOwnHomeCode(code) || !HomeIpNotice.MarkShown(config.HomeCodesMentioned, code)) return;
        save();
        homeCodeNotice.Show();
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
        var fromTell = message.LogKind == XivChatType.TellIncoming;
        // A130: before the switches below, which are about other people's codes. Never in tells.
        if (!fromTell && RoomChannels.Contains(message.LogKind)
            && RoomCode.Find(message.Message.TextValue) is { } posted && main.IsOwnHomeCode(posted)
            && !HomeIpNotice.WasShown(config.HomeCodesMentioned, posted)) postedHomeCode = posted;
        // A100: each kind of chat can be turned off in Settings.
        if (fromTell ? !config.OfferCodesFromTells : !config.OfferCodesFromGroups) return;
        var text = message.Message.TextValue;
        var poster = message.Sender.TextValue;
        var who = string.IsNullOrWhiteSpace(poster) ? "Someone" : poster;
        // A81: room codes are meant for groups, so they are also picked up in FC, party and linkshell chat.
        if (RoomChannels.Contains(message.LogKind) && RoomCode.Find(text) is { } roomCode)
        {
            if (main.IsOwnRoomCode(roomCode)) return; // the host posting their own code
            // A158: a room the player marked, only if the setting is on and nothing else is going on; otherwise ask as usual.
            if (!PlayState.Busy(condition) && RoomCode.TryParse(roomCode, out var trusted, out _) && main.TryAutoJoin(roomCode, trusted!))
            {
                chat.Print($"[KittyCast] Joining \"{trusted!.Room}\", a room you trust. Turn this off in KittyCast's Settings or under My rooms.");
                log.Information("A trusted room's code arrived in chat; joining it.");
                return;
            }
            if (!offers.ShouldOffer(who, roomCode, DateTime.UtcNow)) return;
            if (RoomCode.TryParse(roomCode, out var info, out var roomProblem))
            {
                Show(() => prompt.OfferRoom(roomCode, who, info!));
                log.Information("A KittyCast room code arrived in chat; asking the player.");
            }
            else chat.PrintError($"[KittyCast] A KittyCast room code from {poster} could not be used: {roomProblem}");
            return;
        }
        // A89: a shared screen layout, from the same group channels.
        if (RoomChannels.Contains(message.LogKind) && ScreenCode.Find(text) is { } screenCode)
        {
            if (main.IsOwnScreenCode(screenCode)) return; // the player posting their own layout
            if (!offers.ShouldOffer(who, screenCode, DateTime.UtcNow)) return;
            if (ScreenCode.TryParse(screenCode, out var layout, out var layoutProblem))
            {
                Show(() => prompt.OfferScreens(screenCode, who, layout!));
                log.Information("A KittyCast screen code arrived in chat; asking the player.");
            }
            else chat.PrintError($"[KittyCast] A KittyCast screen code from {poster} could not be used: {layoutProblem}");
            return;
        }
        if (!fromTell) return;
        var code = InviteCode.FindShortCode(text);
        if (code is null || !offers.ShouldOffer(who, code, DateTime.UtcNow)) return;
        if (InviteCode.TryParse(code, DateTimeOffset.UtcNow, out var invite, out var problem))
        {
            Show(() => prompt.Offer(code, who, invite!));
            log.Information("A KittyCast invite arrived by tell; asking the player.");
        }
        else
        {
            chat.PrintError($"[KittyCast] A KittyCast invite from {poster} could not be used: {problem}");
        }
    }

    /// <summary>A100: opens the prompt now, or keeps only the newest offer until combat or the duty is over.</summary>
    private void Show(Action offer)
    {
        if (PlayState.Busy(condition))
        {
            offers.Hold(offer);
            log.Information("Holding a KittyCast offer until combat or the duty is over.");
            return;
        }
        offer();
    }

    public void Dispose()
    {
        contextMenu.OnMenuOpened -= OnMenuOpened;
        chat.ChatMessageUnhandled -= OnChatMessage;
    }
}
