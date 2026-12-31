using Cinema.Shared.Ipc;

namespace Cinema.Shared.Hosting;

/// <summary>
/// A76: Go live through this PC. Starts hosting when the player goes live, says when to send the
/// broadcast (once hosting runs), and stops hosting after a broadcast it started for ends.
/// Hosting already running (started with "Test hosting now") is taken over and stopped the same way.
/// </summary>
public sealed class HostAutoRun
{
    /// <summary>A first certificate takes seconds; a router that never answers is given up on.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(3);

    public enum Step { None, GoLiveNow, Failed }

    private readonly HostController host;
    private readonly Func<DateTimeOffset> now;
    private bool pending;
    private LiveMode mode;
    private int? confirmed; // A137
    private bool startedByUs;
    private bool seenLive;
    private DateTimeOffset since;

    public HostAutoRun(HostController host, Func<DateTimeOffset>? now = null)
    {
        this.host = host;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Waiting for hosting to start before going live.</summary>
    public bool IsWaiting => pending;

    /// <summary>The player confirmed Go live with this media session (A137: only that one may go live later). True = hosting already runs, go live now; false = wait for <see cref="Update"/>.</summary>
    public bool Begin(LiveMode mode, int? sessionId)
    {
        confirmed = sessionId;
        this.mode = mode;
        startedByUs = true; // hosting only serves broadcasts, so it stops when this one ends, even if it was started by hand (A79)
        seenLive = false;
        if (host.IsRunning) return true;
        pending = true;
        since = now();
        host.Start();
        return false;
    }

    /// <summary>The broadcast could not be sent: stop the hosting started for it.</summary>
    public void GoLiveFailed() => StopIfOurs();

    /// <summary>The player stopped hosting by hand.</summary>
    public void Forget()
    {
        pending = false;
        startedByUs = seenLive = false;
    }

    /// <summary>
    /// Once per frame. <paramref name="captureSession"/> and <paramref name="audioSession"/> are the running screen capture
    /// and audio-only session (null = none): only the one that was confirmed goes live (A118, A122, A137).
    /// <paramref name="failure"/> explains <see cref="Step.Failed"/>.
    /// </summary>
    public Step Update(bool isLive, int? captureSession, int? audioSession, out string? failure)
    {
        failure = null;
        if (pending)
        {
            var state = host.State;
            if (state == HostState.Running)
            {
                pending = false;
                var running = mode == LiveMode.AudioOnly ? audioSession : captureSession;
                if (running is null || running != confirmed)
                {
                    failure = $"The {(mode == LiveMode.AudioOnly ? "audio" : "capture")} you confirmed stopped before hosting was ready. Press Go live again.";
                    StopIfOurs();
                    return Step.Failed;
                }
                return Step.GoLiveNow;
            }
            var timedOut = now() - since > StartTimeout;
            if (state == HostState.Starting && !timedOut) return Step.None;
            pending = false;
            var why = host.Status?.Detail;
            failure = "Hosting could not start" + (state == HostState.Starting ? " in time." : why is null ? "." : ": " + why);
            StopIfOurs();
            return Step.Failed;
        }

        if (!startedByUs) return Step.None;
        if (isLive) seenLive = true;
        else if (seenLive) StopIfOurs(); // the broadcast ended: close the server and the router ports
        return Step.None;
    }

    private void StopIfOurs()
    {
        if (!startedByUs) return;
        startedByUs = seenLive = false;
        host.Stop();
    }
}
