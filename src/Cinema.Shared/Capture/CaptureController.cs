using Cinema.Shared.Audio;
using Cinema.Shared.Ipc;

namespace Cinema.Shared.Capture;

public enum CaptureState
{
    /// <summary>The companion process is not running.</summary>
    Offline,
    /// <summary>Companion launched, handshake pending.</summary>
    Connecting,
    /// <summary>Connected, nothing captured.</summary>
    Idle,
    /// <summary>StartCapture sent, waiting for the first surface.</summary>
    Starting,
    /// <summary>Frames are flowing into the shared surface.</summary>
    Capturing,
}

public enum StartResult
{
    Sent,
    NotConnected,
    AlreadyCapturing,
    NoSourceSelected,
    SourceUnavailable,
    ConsentRequired,
    InvalidOptions,
    /// <summary>The options include the microphone but the user has not consented to it separately.</summary>
    MicConsentRequired,
    /// <summary>A111: the other kind of media session is running; stop it first (the UI asks).</summary>
    OtherMediaRunning,
}

/// <summary>
/// Plugin-side capture state. Pure logic (no Dalamud, no Win32) so it can be unit-tested.
/// All methods are thread-safe. Capture can only start through <see cref="RequestStart"/> with
/// explicit consent and an explicitly selected source.
/// </summary>
public sealed class CaptureController
{
    private readonly object gate = new();
    private readonly Action<IpcMessage> send;
    private readonly TimeProvider time;
    private readonly MediaSessionIds? ids;
    private readonly Func<bool> otherMediaRunning;

    private IReadOnlyList<CaptureSourceInfo> sources = [];
    private CaptureState state = CaptureState.Offline;
    private CaptureSurface? surface;
    private CaptureStats? stats;
    private DateTimeOffset? startedAt;
    private string? selectedSourceId;
    private string? activeSourceId;
    private CaptureSourceInfo? activeSource; // A136: as confirmed, kept even when a refresh no longer lists it
    private int sessionCounter;
    private int activeSession;
    private string? lastStop;
    private string? warning;
    private CaptureOptions options = CaptureOptions.Default;
    private IReadOnlyList<AudioAppInfo> audioApps = [];
    private IReadOnlyList<AudioDeviceInfo> mics = [];
    private AudioLevels? audioLevels;
    private readonly PendingStop stopping; // A134

    /// <param name="ids">A110: the id sequence shared with audio-only sessions (one per controller when null).</param>
    /// <param name="otherMediaRunning">A111: true while an audio-only session runs; a screen capture then does not start.</param>
    public CaptureController(Action<IpcMessage> send, TimeProvider? time = null, MediaSessionIds? ids = null, Func<bool>? otherMediaRunning = null)
    {
        this.send = send;
        this.time = time ?? TimeProvider.System;
        stopping = new PendingStop(this.time);
        this.ids = ids;
        this.otherMediaRunning = otherMediaRunning ?? (() => false);
    }

    /// <summary>Raised (outside the lock) when capture stops for any reason other than the user pressing stop in the UI.</summary>
    public event Action<StopReason, string?>? Stopped;

    public CaptureState State { get { lock (gate) return state; } }
    public IReadOnlyList<CaptureSourceInfo> Sources { get { lock (gate) return sources; } }
    public CaptureSurface? Surface { get { lock (gate) return surface; } }
    public CaptureStats? Stats { get { lock (gate) return stats; } }
    public string? SelectedSourceId { get { lock (gate) return selectedSourceId; } }
    public string? ActiveSourceId { get { lock (gate) return activeSourceId; } }
    public string? LastStopMessage { get { lock (gate) return stopping.Active ? "Stopping…" : lastStop; } }
    /// <summary>A134: stop was asked for, but the companion has not confirmed that the capture ended.</summary>
    public bool IsStopping { get { lock (gate) return stopping.Active; } }
    /// <summary>How long the unconfirmed stop has been waiting; zero when there is none.</summary>
    public TimeSpan StoppingFor { get { lock (gate) return stopping.Waiting; } }
    /// <summary>Latest non-fatal problem reported by the companion (e.g. crop region outside the source). Cleared on start.</summary>
    public string? Warning { get { lock (gate) return warning; } }
    public CaptureOptions Options { get { lock (gate) return options; } }
    public bool IsActive { get { lock (gate) return state is CaptureState.Starting or CaptureState.Capturing; } }
    /// <summary>Id of the running capture session (what a broadcast is tied to), or null when nothing is captured.</summary>
    public int? ActiveSessionId { get { lock (gate) return state is CaptureState.Starting or CaptureState.Capturing && activeSession > 0 ? activeSession : null; } }
    public IReadOnlyList<AudioAppInfo> AudioApps { get { lock (gate) return audioApps; } }
    public IReadOnlyList<AudioDeviceInfo> Microphones { get { lock (gate) return mics; } }
    /// <summary>Latest meters for the active session; null when no audio is captured.</summary>
    public AudioLevels? Levels { get { lock (gate) return audioLevels; } }
    /// <summary>True while a capture is running with the microphone on.</summary>
    public bool MicLive { get { lock (gate) return state is CaptureState.Starting or CaptureState.Capturing && options.Audio?.MicEnabled == true; } }

    /// <summary>
    /// What is being captured, or null when nothing is. A136: it stays known while the capture runs, even if a refresh leaves it
    /// out (a minimised window is not listed): the saved region and "sound of this window" depend on it.
    /// </summary>
    public CaptureSourceInfo? ActiveSource { get { lock (gate) return activeSource; } }

    public TimeSpan Duration
    {
        get { lock (gate) return startedAt is { } s ? time.GetUtcNow() - s : TimeSpan.Zero; }
    }

    public void OnConnecting() { lock (gate) state = CaptureState.Connecting; }

    public void OnConnected()
    {
        lock (gate) state = CaptureState.Idle;
        send(new ListSources());
        send(new ListAudioSources());
    }

    public void RefreshAudioSources()
    {
        if (State != CaptureState.Offline && State != CaptureState.Connecting) send(new ListAudioSources());
    }

    /// <summary>Companion exited or the pipe broke. Any capture is necessarily over.</summary>
    public void OnDisconnected(string? reason)
    {
        bool wasActive;
        lock (gate)
        {
            wasActive = state is CaptureState.Starting or CaptureState.Capturing;
            stopping.Clear(); // its process is gone, and the capture with it
            ResetCaptureLocked(reason ?? "The capture companion stopped.");
            state = CaptureState.Offline;
        }
        if (wasActive) Stopped?.Invoke(StopReason.Error, reason);
    }

    public void RefreshSources()
    {
        if (State != CaptureState.Offline && State != CaptureState.Connecting) send(new ListSources());
    }

    public void Select(string? sourceId) { lock (gate) selectedSourceId = sourceId; }

    /// <param name="userConsented">The user confirmed capturing the selected source.</param>
    /// <param name="micConsented">The user separately confirmed the microphone (required when the options include it).</param>
    public StartResult RequestStart(bool userConsented, bool micConsented = false)
    {
        if (otherMediaRunning()) return StartResult.OtherMediaRunning; // A111, asked outside our lock
        CaptureOptions opts;
        string id;
        int session;
        lock (gate)
        {
            if (state is CaptureState.Offline or CaptureState.Connecting) return StartResult.NotConnected;
            if (state is CaptureState.Starting or CaptureState.Capturing) return StartResult.AlreadyCapturing;
            if (selectedSourceId is null) return StartResult.NoSourceSelected;
            if (sources.FirstOrDefault(s => s.Id == selectedSourceId) is not { } source) return StartResult.SourceUnavailable;
            if (!userConsented) return StartResult.ConsentRequired;
            if (IpcValidator.ValidateOptions(options) is not null) return StartResult.InvalidOptions;
            if (options.Audio?.MicEnabled == true && !micConsented) return StartResult.MicConsentRequired;
            opts = options;
            id = selectedSourceId;
            state = CaptureState.Starting;
            activeSourceId = id;
            activeSource = source;
            session = activeSession = ids?.Next() ?? ++sessionCounter;
            lastStop = null;
            warning = null;
            stats = null;
            startedAt = time.GetUtcNow();
        }
        send(new StartCapture(session, id, opts));
        return StartResult.Sent;
    }

    public void RequestStop()
    {
        bool wasActive;
        lock (gate)
        {
            wasActive = state is CaptureState.Starting or CaptureState.Capturing;
            if (!wasActive) return;
            stopping.Begin(activeSession);
            ResetCaptureLocked("Stopped.");
            state = CaptureState.Idle;
        }
        send(new StopCapture());
    }

    /// <summary>
    /// Change options. If capturing, they are applied live without restarting. Turning the microphone
    /// on during a capture needs <paramref name="micConsented"/>; otherwise the change is refused.
    /// </summary>
    public bool SetOptions(CaptureOptions newOptions, bool micConsented = false)
    {
        if (IpcValidator.ValidateOptions(newOptions) is not null) return false;
        bool live;
        lock (gate)
        {
            if (newOptions == options) return true;
            var turningMicOn = newOptions.Audio?.MicEnabled == true && options.Audio?.MicEnabled != true;
            if (turningMicOn && !micConsented && state is CaptureState.Starting or CaptureState.Capturing) return false;
            options = newOptions;
            warning = null;
            live = state is CaptureState.Starting or CaptureState.Capturing;
        }
        if (live) send(new UpdateCaptureOptions(newOptions));
        return true;
    }

    /// <summary>Apply a message received from the companion (already validated by the framing layer).</summary>
    public void Handle(IpcMessage message)
    {
        (StopReason Reason, string? Detail)? stopped = null;
        var stopLateStart = false;
        lock (gate)
        {
            switch (message)
            {
                case SourceList list:
                    sources = list.Sources;
                    if (activeSource is not null) activeSource = sources.FirstOrDefault(s => s.Id == activeSourceId) ?? activeSource; // a new title or size
                    if (selectedSourceId is not null && sources.All(s => s.Id != selectedSourceId) && activeSourceId != selectedSourceId)
                        selectedSourceId = null;
                    break;

                case CaptureSurface s when state is CaptureState.Starting or CaptureState.Capturing && s.SessionId == activeSession && s.SourceId == activeSourceId:
                    if (surface is null || s.Generation > surface.Generation)
                        surface = s;
                    state = CaptureState.Capturing;
                    break;

                case IpcError e:
                    warning = e.Message;
                    break;

                case AudioSourceList list:
                    audioApps = list.Apps;
                    mics = list.Mics;
                    break;

                case AudioLevels l when state is CaptureState.Capturing or CaptureState.Starting && l.SessionId == activeSession:
                    audioLevels = l;
                    break;

                case CaptureStats s when state is CaptureState.Capturing or CaptureState.Starting && s.SessionId == activeSession:
                    stats = s;
                    break;

                case CaptureStopped s:
                    stopping.Confirm(s.SessionId, s.Reason);
                    if (PendingStop.IsNothingRunning(s.SessionId, s.Reason)) break;
                    if (state is CaptureState.Starting or CaptureState.Capturing && (s.SessionId == activeSession || s.SessionId is null))
                    {
                        // A138: the companion found nothing to stop, so our start may still be on its way to it: stop that too.
                        if (s.SessionId is null)
                        {
                            stopLateStart = true;
                            stopping.Begin(activeSession);
                        }
                        ResetCaptureLocked(Describe(s.Reason, s.Detail));
                        state = CaptureState.Idle;
                        stopped = (s.Reason, s.Detail);
                    }
                    else if (s.Reason == StopReason.EmergencyStop)
                    {
                        lastStop = Describe(s.Reason, s.Detail);
                        stopped = (s.Reason, s.Detail);
                    }
                    break;
            }
        }
        if (stopLateStart) send(new StopCapture()); // sent after the start, so it arrives after it
        if (stopped is { } st) Stopped?.Invoke(st.Reason, st.Detail);
    }

    private void ResetCaptureLocked(string stopMessage)
    {
        surface = null;
        stats = null;
        audioLevels = null;
        // The microphone never carries over to the next capture: it needs fresh consent each time.
        if (options.Audio is { MicEnabled: true } audio) options = options with { Audio = audio with { MicEnabled = false } };
        startedAt = null;
        activeSourceId = null;
        activeSource = null;
        activeSession = 0;
        lastStop = stopMessage;
    }

    public static string Describe(StopReason reason, string? detail) => reason switch
    {
        StopReason.UserRequested => "Stopped.",
        StopReason.EmergencyStop => "Stopped by the emergency hotkey.",
        StopReason.SourceClosed => "Stopped: the captured window or monitor went away.",
        StopReason.DeviceLost => "Stopped: the graphics device was reset. Start again to continue.",
        StopReason.Shutdown => "Stopped: KittyCast is shutting down.",
        _ => "Stopped: " + (string.IsNullOrWhiteSpace(detail) ? "an error occurred." : detail),
    };
}
