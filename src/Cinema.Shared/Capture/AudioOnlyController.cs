using Cinema.Shared.Audio;
using Cinema.Shared.Ipc;

namespace Cinema.Shared.Capture;

public enum AudioOnlyState
{
    Offline,
    Idle,
    Starting,
    Running,
}

/// <summary>
/// A110: plugin-side state of an audio-only session (Radio). The same rules as screen capture
/// (<see cref="CaptureController"/>): it starts only through <see cref="RequestStart"/> with a picked source and the
/// user's consent; the microphone needs its own consent every time and never carries over; every session has an id
/// from the shared <see cref="MediaSessionIds"/>, so a late stop from an old session never ends a newer one; and it
/// never starts while a screen capture runs (A111). Pure logic, thread-safe, unit-tested.
/// </summary>
public sealed class AudioOnlyController
{
    private readonly object gate = new();
    private readonly Action<IpcMessage> send;
    private readonly MediaSessionIds ids;
    private readonly Func<bool> otherMediaRunning;
    private readonly TimeProvider time;

    private AudioOnlyState state = AudioOnlyState.Offline;
    private AudioOptions options = AudioOptions.Off;
    private int activeSession;
    private string? sourceLabel;
    private DateTimeOffset? startedAt;
    private AudioLevels? levels;
    private string? lastStop;
    private readonly PendingStop stopping; // A134

    public AudioOnlyController(Action<IpcMessage> send, MediaSessionIds ids, Func<bool>? otherMediaRunning = null, TimeProvider? time = null)
    {
        this.send = send;
        this.ids = ids;
        this.otherMediaRunning = otherMediaRunning ?? (() => false);
        this.time = time ?? TimeProvider.System;
        stopping = new PendingStop(this.time);
    }

    /// <summary>Raised (outside the lock) when the session ends for any reason other than <see cref="RequestStop"/>.</summary>
    public event Action<StopReason, string?>? Stopped;

    public AudioOnlyState State { get { lock (gate) return state; } }
    public bool IsActive { get { lock (gate) return IsActiveLocked; } }
    public int? ActiveSessionId { get { lock (gate) return IsActiveLocked ? activeSession : null; } }
    public AudioOptions Options { get { lock (gate) return options; } }
    /// <summary>What is recorded, for the indicator ("Desktop audio", an app name, "Microphone").</summary>
    public string? SourceLabel { get { lock (gate) return IsActiveLocked ? sourceLabel : null; } }
    public AudioLevels? Levels { get { lock (gate) return levels; } }
    public string? LastStopMessage { get { lock (gate) return stopping.Active ? "Stopping…" : lastStop; } }
    /// <summary>A134: see <see cref="CaptureController.IsStopping"/>.</summary>
    public bool IsStopping { get { lock (gate) return stopping.Active; } }
    public TimeSpan StoppingFor { get { lock (gate) return stopping.Waiting; } }
    public bool MicLive { get { lock (gate) return IsActiveLocked && options.MicEnabled; } }

    public TimeSpan Duration
    {
        get { lock (gate) return startedAt is { } s ? time.GetUtcNow() - s : TimeSpan.Zero; }
    }

    private bool IsActiveLocked => state is AudioOnlyState.Starting or AudioOnlyState.Running;

    public void OnConnected() { lock (gate) if (state == AudioOnlyState.Offline) state = AudioOnlyState.Idle; }

    public void OnDisconnected(string? reason)
    {
        bool was;
        lock (gate)
        {
            was = IsActiveLocked;
            stopping.Clear();
            ResetLocked(reason ?? "The capture companion stopped.");
            state = AudioOnlyState.Offline;
        }
        if (was) Stopped?.Invoke(StopReason.Error, reason);
    }

    /// <summary>Options for the next session, or new volumes/talk-over for the running one (the mic needs consent to be turned on).</summary>
    /// <param name="label">What is captured with these options, for the indicator of a running session (A155).</param>
    public bool SetOptions(AudioOptions newOptions, bool micConsented = false, string? label = null)
    {
        if (IpcValidator.ValidateAudio(newOptions) is not null || newOptions.Mode == AudioCaptureMode.CapturedWindow) return false;
        UpdateAudioOnly? update = null;
        lock (gate)
        {
            if (newOptions == options) return true;
            var turningMicOn = newOptions.MicEnabled && !options.MicEnabled;
            if (turningMicOn && !micConsented && IsActiveLocked) return false;
            if (IsActiveLocked && newOptions.IsSilent) return false; // stop instead
            options = newOptions;
            if (IsActiveLocked && !string.IsNullOrWhiteSpace(label)) sourceLabel = label;
            if (IsActiveLocked) update = new UpdateAudioOnly(activeSession, newOptions);
        }
        if (update is not null) send(update);
        return true;
    }

    /// <param name="userConsented">The user confirmed recording and broadcasting this sound.</param>
    /// <param name="micConsented">The user separately confirmed the microphone this time.</param>
    /// <param name="label">What is recorded, shown on the indicator.</param>
    public StartResult RequestStart(bool userConsented, bool micConsented, string label)
    {
        // Asked outside our lock: the screen controller has its own.
        if (otherMediaRunning()) return StartResult.OtherMediaRunning;
        StartAudioOnly message;
        lock (gate)
        {
            if (state == AudioOnlyState.Offline) return StartResult.NotConnected;
            if (IsActiveLocked) return StartResult.AlreadyCapturing;
            if (options.IsSilent) return StartResult.NoSourceSelected;
            if (IpcValidator.ValidateAudioOnly(options) is not null) return StartResult.InvalidOptions;
            if (!userConsented) return StartResult.ConsentRequired;
            if (options.MicEnabled && !micConsented) return StartResult.MicConsentRequired;
            activeSession = ids.Next();
            message = new StartAudioOnly(activeSession, options);
            state = AudioOnlyState.Starting;
            sourceLabel = string.IsNullOrWhiteSpace(label) ? "Audio" : label;
            startedAt = time.GetUtcNow();
            levels = null;
            lastStop = null;
        }
        send(message);
        return StartResult.Sent;
    }

    public void RequestStop()
    {
        int id;
        lock (gate)
        {
            if (!IsActiveLocked) return;
            id = activeSession;
            stopping.Begin(id);
            ResetLocked("Stopped.");
            state = AudioOnlyState.Idle;
        }
        send(new StopAudioOnly(id));
    }

    /// <summary>Returns true when the message belonged to audio-only sessions (handled or ignored as stale).</summary>
    public bool Handle(IpcMessage message)
    {
        (StopReason Reason, string? Detail)? stopped = null;
        var lateStart = 0;
        lock (gate)
        {
            switch (message)
            {
                case AudioOnlyStarted s:
                    if (state == AudioOnlyState.Starting && s.SessionId == activeSession) state = AudioOnlyState.Running;
                    break;
                case AudioOnlyStopped s:
                    stopping.Confirm(s.SessionId, s.Reason);
                    if (PendingStop.IsNothingRunning(s.SessionId, s.Reason)) break;
                    if (IsActiveLocked && (s.SessionId == activeSession || s.SessionId is null))
                    {
                        // A138: nothing was found to stop, so our start may still be on its way: stop that too.
                        if (s.SessionId is null)
                        {
                            lateStart = activeSession;
                            stopping.Begin(lateStart);
                        }
                        ResetLocked(CaptureController.Describe(s.Reason, s.Detail));
                        state = AudioOnlyState.Idle;
                        stopped = (s.Reason, s.Detail);
                    }
                    break;
                case AudioLevels l:
                    // Levels share the message with screen captures: only ours are taken here.
                    if (!IsActiveLocked || l.SessionId != activeSession) return false;
                    levels = l;
                    break;
                default:
                    return false;
            }
        }
        if (lateStart > 0) send(new StopAudioOnly(lateStart)); // sent after the start, so it arrives after it
        if (stopped is { } st) Stopped?.Invoke(st.Reason, st.Detail);
        return true;
    }

    private void ResetLocked(string stopMessage)
    {
        // The microphone never carries over: the next session needs fresh consent for it.
        if (options.MicEnabled) options = options with { MicEnabled = false };
        activeSession = 0;
        sourceLabel = null;
        startedAt = null;
        levels = null;
        lastStop = stopMessage;
    }
}
