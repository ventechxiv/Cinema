using System.Net.Http.Json;
using System.Numerics;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using Cinema.Shared.Community;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A81 room codes. Host: one reusable code for the room (Copy / New), answered by the companion while
/// Cinema runs. Joiner: paste it (or Join from a chat prompt) and Cinema asks the host's server for a
/// watch-only pass under the joiner's own display name from Settings.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>A83/A86: see <see cref="SafeHttp"/>.</summary>
    private static readonly HttpClient JoinHttp = SafeHttp.Create(TimeSpan.FromSeconds(15), "Room code join", m => DiagnosticLog?.Invoke(m));

    /// <summary>Set by the plugin: writes to Dalamud's log.</summary>
    internal static Action<string>? DiagnosticLog;

    private RoomCodeOpen? roomCodeSent;   // what the companion was last told (null = closed / not told)
    private bool roomCodeClosedSent;
    private RoomCodeStatus? roomCodeStatus;
    private string? roomCodeMessage;

    private Task<(string? Token, string? Error, bool Refused)>? roomJoinTask;
    private RoomCodeInfo? roomJoinFor;

    /// <summary>The name room-code joins use (the Settings display name, the first name or the generic one; A166).</summary>
    public string DisplayNameForRooms => DisplayName;

    /// <summary>True for this PC's own current room code (the host posting it should not be prompted).</summary>
    public bool IsOwnRoomCode(string code) =>
        RoomCode.TryParse(code, out var info, out _) && info!.Password == config.LiveRoomPassword;

    /// <summary>Companion messages for room codes.</summary>
    public bool HandleRoomCode(IpcMessage message)
    {
        if (message is GuestRemoved removed) { guestResults.Enqueue(removed); return true; } // A167
        if (message is not RoomCodeStatus s) return false;
        roomCodeStatus = s;
        return true;
    }

    /// <summary>This PC's current room code, or null when it cannot have one (no password yet, server or room not set).</summary>
    private string? CurrentRoomCode(out string? problem)
    {
        problem = null;
        if (!RoomCode.IsPassword(config.LiveRoomPassword)) return null;
        if (UsesCloud) { problem = "Room codes don't work with an online server. Send invites instead."; return null; } // A175
        if (!ServerReady(out problem)) return null;
        if (!LiveText.IsRoomName(config.LiveRoom)) { problem = "Enter a room name first."; return null; }
        if (!LiveText.IsServerUrl(InviteServerUrl, out _))
        {
            problem = config.LiveEasyHost ? "Go live once so KittyCast learns your internet address; then you can copy the room code." : "Set the address for invites in Settings, under Advanced.";
            return null;
        }
        try { return RoomCode.Create(InviteServerUrl, config.LiveRoom, config.LiveRoomPassword); }
        catch (ArgumentException e) { problem = e.Message; return null; }
    }

    /// <summary>Once per frame: keeps the companion's join service in step with the room code; finishes joins.</summary>
    private void UpdateRoomCodes()
    {
        UpdateGuests(); // A167: before the room code opens, so a banned guest is never let in
        var online = controller.State is not (CaptureState.Offline or CaptureState.Connecting);
        if (!online)
        {
            roomCodeSent = null;
            roomCodeClosedSent = false;
            roomCodeStatus = null;
        }
        else
        {
            RoomCodeOpen? want = null;
            if (!UsesCloud && RoomCode.IsPassword(config.LiveRoomPassword) && LiveText.IsRoomName(config.LiveRoom)
                && ServerReady(out _) && TryGetKeys(fresh: false, out var key, out var secret, out _))
                want = new RoomCodeOpen(config.LiveRoom, config.LiveRoomPassword, key, secret);
            if (want is not null && want != roomCodeSent)
            {
                companion.Send(want);
                roomCodeSent = want;
                roomCodeClosedSent = false;
            }
            else if (want is null && (roomCodeSent is not null || !roomCodeClosedSent))
            {
                companion.Send(new RoomCodeClose());
                roomCodeSent = null;
                roomCodeClosedSent = true;
            }
        }

        // A joiner's request to the host finished: join with the pass, or say why not.
        if (roomJoinTask is { IsCompleted: true } done && roomJoinFor is { } info)
        {
            roomJoinTask = null;
            roomJoinFor = null;
            var switching = switchingRooms;
            switchingRooms = false;
            var (token, error, refused) = done.Result;
            var joinedCode = RoomCode.Create(info.ServerUrl, info.Room, info.Password);
            var key = SavedRooms.KeyOf(info);
            if (token is null)
            {
                staleRoomKey = refused && SavedRooms.Find(config.SavedRooms, key) is not null ? key : null;
                watchMessage = error;
            }
            else
            {
                // A102: the host let us in with this code: save (or refresh) the room under My rooms.
                if (switching) live.StopWatch(); // A159: only now, so a refused join costs nothing
                var result = live.RequestWatch(info.ServerUrl, token, info.Room, AudioResolver.ClampVolume(config.WatchVolume), config.WatchMuted);
                if (result == WatchResult.Sent) RememberJoined(joinedCode, key);
                watchMessage = Describe(result);
            }
        }
    }

    /// <summary>Asks the host's server for a watch-only pass under this player's display name.</summary>
    private void StartRoomJoin(RoomCodeInfo info)
    {
        if (roomJoinTask is not null) return;
        watchMessage = LiveText.IsDisplayName(config.LiveDisplayName.Trim())
            ? "Asking the host to let you in…"
            : $"Joining as \"{SafeLabel(DisplayName)}\". You can change your name in Settings.";
        roomJoinFor = info;
        roomJoinTask = RequestRoomPassAsync(info, DisplayName, GuestBans.GuestId(GuestSecret(), info.ServerUrl));
    }

    private static async Task<(string? Token, string? Error, bool Refused)> RequestRoomPassAsync(RoomCodeInfo info, string name, string guest)
    {
        try
        {
            // A plain body with a length (not chunked): the companion's small server reads it at once.
            using var content = new ByteArrayContent(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new RoomJoinRequest(info.Room, info.Password, name, guest)));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var response = await JoinHttp.PostAsync(RoomCode.JoinUri(info.ServerUrl), content);
            RoomJoinReply? reply = null;
            try { reply = await response.Content.ReadFromJsonAsync<RoomJoinReply>(); }
            catch (Exception) { /* not Cinema's answer */ }
            if (response.IsSuccessStatusCode && DevToken.LooksLikeToken(reply?.Token)) return (reply!.Token, null, false);
            var refused = (int)response.StatusCode == 403; // A102: wrong password = the host made a new code
            if (reply?.Error is { Length: > 0 and <= 200 } error) return (null, SafeLabel(error), refused);
            return (null, (int)response.StatusCode switch
            {
                403 => "This room code no longer works. Ask the host for the current one.",
                404 => "The host's server does not take room codes yet (it needs updating), or the host is not hosting right now.",
                502 or 503 or 504 => "The host's KittyCast is not answering: they may not be in game, or not hosting right now.",
                _ => $"The host's server refused the room code ({(int)response.StatusCode}).",
            }, refused);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // A83: say why in the log; a certificate problem is not "not hosting".
            DiagnosticLog?.Invoke("Room code join failed: " + IpCertificate.Describe(e));
            if (e is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
                return (null, "The host's server was reached, but this PC refused its secure connection. Please send your dalamud.log to the plugin author.", false);
            return (null, "Could not reach the host's server. They may not be hosting right now.", false);
        }
        catch (Exception e)
        {
            // A86: anything else (a strange answer, an oversized reply) must not reach the draw loop.
            DiagnosticLog?.Invoke("Room code join failed: " + IpCertificate.Describe(e));
            return (null, "The host's server gave an answer KittyCast could not use.", false);
        }
    }

    private void CopyRoomCode(string code)
    {
        ImGui.SetClipboardText(code);
        roomCodeMessage = $"Room code for \"{config.LiveRoom}\" copied ({code.Length} characters). Anyone with it can watch this room.";
    }

    /// <summary>Share: the reusable room code for everyone.</summary>
    private void DrawRoomCode()
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "Room code (for everyone)");
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "One code for the whole group. Everyone joins under their own name (each can change it in their Settings).");
        ImGui.PopTextWrapPos();

        if (!RoomCode.IsPassword(config.LiveRoomPassword))
        {
            if (Theme.Button("Make a room code##roomCodeMake"))
            {
                config.LiveRoomPassword = RoomCode.NewPassword();
                save();
            }
            return;
        }

        var code = CurrentRoomCode(out var problem);
        if (code is null) ImGui.TextColored(Theme.Muted, problem ?? "The room code is not available.");
        if (code is null) ImGui.BeginDisabled();
        if (Theme.Button("Copy room code##roomCodeCopy"))
        {
            CopyRoomCode(code!);
        }
        if (code is null) ImGui.EndDisabled();
        ImGui.SameLine();
        if (Theme.Button("New room code##roomCodeNew")) NewRoomCode();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Makes a new code. People already watching stay; the old code can no longer be used to join.");
        DrawHomeIpLine(); // A130

        // A82: with Host from this PC, joins reach this PC only while hosting runs (it starts on Go live);
        // before that, joiners get "could not reach the host's server".
        if (config.LiveEasyHost && !hosting.IsRunning)
            ImGui.TextColored(Theme.Warn, "Not joinable yet: go live first. Hosting from this PC starts when you go live, and room-code joins need it.");
        else if (roomCodeStatus is { Open: true } s)
            ImGui.TextColored(Theme.Good, s.Joined > 0 ? $"Room code works · {s.Joined} joined with it (last: {SafeLabel(s.LastJoiner ?? "?")})" : "Room code works: people can join with it now.");
        else if (roomCodeStatus is { Detail: { } detail }) ImGui.TextColored(Theme.Warn, SafeLabel(detail));
        ImGui.TextColored(Theme.Muted, config.LiveEasyHost
            ? "Joining works while you are hosting (live), with KittyCast open."
            : "Joining works while KittyCast is open on this PC and your server runs.");
        if (roomCodeMessage is not null) ImGui.TextColored(Theme.Muted, roomCodeMessage);
    }
}
