using Cinema.Shared.Live;

namespace Cinema.Shared.Community;

/// <summary>A116: what a player pasted on Home: a room code (for everyone) or an invite (for one person, expires).</summary>
public sealed record PastedCode(string Code, RoomCodeInfo? RoomCode, Invite? Invite)
{
    public string Room => RoomCode?.Room ?? Invite!.Room;
    public string ServerUrl => RoomCode?.ServerUrl ?? Invite!.ServerUrl;
    /// <summary>"server|room", the same for a room code and an invite to one room.</summary>
    public string Key => SavedRooms.KeyOf(ServerUrl, Room);

    /// <summary>Accepts the bare code, one wrapped over several lines, or a chat message that contains one.</summary>
    public static bool TryParse(string? text, DateTimeOffset now, out PastedCode? pasted, out string? problem)
    {
        pasted = null;
        problem = null;
        if (string.IsNullOrWhiteSpace(text)) { problem = "Paste a room code or an invite first."; return false; }
        if (text.Length > InviteCode.MaxLength) { problem = "That is too long to be a room code or an invite."; return false; }
        var joined = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());

        if (joined.Contains(Live.RoomCode.Prefix, StringComparison.Ordinal))
        {
            foreach (var candidate in new[] { Live.RoomCode.Find(text), Live.RoomCode.Find(joined) })
            {
                if (!Live.RoomCode.TryParse(candidate, out var info, out var roomProblem)) { problem ??= roomProblem; continue; }
                pasted = new PastedCode(candidate!, info, null);
                problem = null;
                return true;
            }
            return false;
        }

        if (joined.Contains(InviteCode.ShortPrefix, StringComparison.Ordinal) || joined.StartsWith(InviteCode.Prefix, StringComparison.Ordinal))
        {
            foreach (var candidate in new[] { joined, InviteCode.FindShortCode(text), InviteCode.FindShortCode(joined) })
            {
                if (candidate is null) continue;
                if (!InviteCode.TryParse(candidate, now, out var invite, out var inviteProblem)) { problem = inviteProblem; continue; }
                pasted = new PastedCode(candidate, null, invite);
                problem = null;
                return true;
            }
            return false;
        }
        problem = "That is not a KittyCast room code or invite.";
        return false;
    }
}
