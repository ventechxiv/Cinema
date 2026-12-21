using System.Numerics;
using Cinema.Shared.Audio;
using Cinema.Shared.Ipc;

namespace Cinema.Shared.Player;

/// <summary>Who the player window is for right now. One window: a listener gets no buttons (Radio Part 2 adds theirs).</summary>
public enum PlayerRole { Host, Listener }

/// <summary>A129: when the player window opens and closes by itself, and for whom it draws the buttons.</summary>
public sealed class PlayerWindowRules
{
    private int? session;       // the capture this applies to
    private bool openedBySelf;
    private bool handled;       // already opened, or the player closed or opened it by hand, during this capture

    /// <summary>Sharing wins: someone who captures while also watching is a host. Watching only: a listener.</summary>
    public static PlayerRole RoleOf(bool capturing, bool watching) => watching && !capturing ? PlayerRole.Listener : PlayerRole.Host;

    /// <summary>Whether the media apps need watching while the window is closed.</summary>
    public bool WantsStatus(bool enabled, int? captureId) => enabled && captureId is not null && !(captureId == session && handled);

    /// <summary>The player opened or closed the window: it doesn't open or close by itself again during this capture.</summary>
    public void ByHand()
    {
        handled = true;
        openedBySelf = false;
    }

    /// <summary>Once a frame. True = open now, false = close now, null = leave it.</summary>
    /// <param name="captureId">The running screen capture or audio-only session, or null.</param>
    /// <param name="audio">What that capture's sound is.</param>
    public bool? Update(bool enabled, int? captureId, AudioCaptureMode audio, bool isOpen, PlayerStatus? status)
    {
        if (captureId != session)
        {
            var close = openedBySelf && isOpen && captureId is null;
            // Straight into another capture: keep it, and it still closes at the end.
            if (captureId is null || !openedBySelf) (openedBySelf, handled) = (false, isOpen && captureId is not null);
            session = captureId;
            if (close) return false;
        }
        if (captureId is null || handled || isOpen || !enabled || status is not { Available: true }) return null;
        // "Everything" shares whatever is playing; one app or window opens it only for that app's own controls.
        if (!status.Captured && audio != AudioCaptureMode.Desktop) return null;
        handled = openedBySelf = true;
        return true;
    }

    /// <summary>Moves a window that would hang off the screen (the larger size opened near an edge) back onto it.</summary>
    public static Vector2 KeepOnScreen(Vector2 position, Vector2 size, Vector2 screenPosition, Vector2 screenSize) =>
        Vector2.Max(screenPosition, Vector2.Min(position, screenPosition + screenSize - size));
}
