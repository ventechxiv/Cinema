using LiveKit.Rtc;

namespace Cinema.Capture;

/// <summary>
/// A142: leaving a LiveKit room, also one still being joined. Giving up on a join does not stop the library's own attempt:
/// if that went through later, a guest nobody could see or end stayed in the room.
/// </summary>
internal static class RoomExit
{
    /// <summary>True when the room was left and can be disposed now; false when that happens later, once the join is over.</summary>
    public static async Task<bool> LeaveAsync(Room room, Task? connecting, string name)
    {
        if (connecting is { IsCompleted: false })
        {
            Log.Info($"{name}: still joining; it leaves as soon as that is over.");
            _ = Task.Run(async () =>
            {
                try { await connecting; } catch (Exception) { /* it never got in */ }
                await DisconnectAsync(room, name);
                try { room.Dispose(); } catch (Exception ex) { Log.Warn($"{name}: {ex.Message}"); }
            });
            return false;
        }
        await DisconnectAsync(room, name);
        return true;
    }

    private static async Task DisconnectAsync(Room room, string name)
    {
        try { await room.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { Log.Warn($"{name}: leaving the room did not finish cleanly: {ex.Message}"); }
    }
}
