using Cinema.Shared.Ipc;

namespace Cinema.Shared.Capture;

/// <summary>
/// A134: a stop the player asked for that the companion has not confirmed yet. Until then the UI says "Stopping…",
/// never "stopped". Not thread-safe: the owning controller's lock guards it.
/// </summary>
internal sealed class PendingStop(TimeProvider time)
{
    private int session;
    private DateTimeOffset since;

    public bool Active => session > 0;
    public TimeSpan Waiting => Active ? time.GetUtcNow() - since : TimeSpan.Zero;

    public void Begin(int sessionId) => (session, since) = (sessionId, time.GetUtcNow());
    public void Clear() => session = 0;

    /// <summary>The companion's answer: it names our session, or says nothing was running any more.</summary>
    public void Confirm(int? sessionId, StopReason reason)
    {
        if (sessionId == session || IsNothingRunning(sessionId, reason)) Clear();
    }

    /// <summary>The answer to a stop when nothing runs: it confirms a stop but never ends a newer session.</summary>
    public static bool IsNothingRunning(int? sessionId, StopReason reason) => sessionId is null && reason == StopReason.UserRequested;
}

public static class StopLimits
{
    /// <summary>
    /// A134: a stop not confirmed by then is stuck, and the plugin ends the companion. A healthy stop takes well under
    /// a second; the companion's own waits (network, sound) add up to about 10 s.
    /// </summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(15);
}
