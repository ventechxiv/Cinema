using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;

namespace Cinema.Shared.Live;

public enum GoLiveResult
{
    Sent,
    NotConnected,
    /// <summary>Going live publishes the running capture: there must be one.</summary>
    NotCapturing,
    AlreadyLive,
    ConsentRequired,
    InvalidSettings,
}

public enum WatchResult
{
    Sent,
    NotConnected,
    AlreadyWatching,
    InvalidSettings,
}

/// <summary>
/// Plugin-side state for broadcasting (going live) and watching. Pure logic, thread-safe, unit-tested.
/// Rules enforced here rather than only in the UI: going live needs explicit consent and a running
/// capture; a broadcast always ends when its capture ends or the companion disconnects; nothing
/// reconnects or restarts on its own.
/// </summary>
public sealed class LiveController
{
    private readonly object gate = new();
    private readonly Action<IpcMessage> send;

    private bool connected;
    private int idCounter;

    private int liveId;
    private int liveCaptureSession;
    private LiveState liveState = LiveState.Off;
    private string? liveRoom;
    private LiveStatus? liveStatus;
    private CaptureRegion? liveRegion;

    private int watchId;
    private LiveState watchState = LiveState.Off;
    private string? watchRoom;
    private WatchStatus? watchStatus;
    private WatchSurface? watchSurface;

    public LiveController(Action<IpcMessage> send) => this.send = send;

    /// <summary>Raised (outside the lock) when a broadcast or watch session ends without the user asking, with a reason to show.</summary>
    public event Action<string>? Notice;

    public LiveState BroadcastState { get { lock (gate) return liveState; } }
    public bool IsLive { get { lock (gate) return liveState is LiveState.Connecting or LiveState.Live or LiveState.Reconnecting; } }
    public string? BroadcastRoom { get { lock (gate) return liveRoom; } }
    public LiveStatus? BroadcastStatus { get { lock (gate) return liveStatus; } }

    public LiveState WatchState { get { lock (gate) return watchState; } }
    public bool IsWatching { get { lock (gate) return watchState is LiveState.Connecting or LiveState.Live or LiveState.Reconnecting; } }
    public string? WatchRoom { get { lock (gate) return watchRoom; } }
    public WatchStatus? WatchStatus { get { lock (gate) return watchStatus; } }
    /// <summary>The shared texture with the broadcast being watched, once a picture arrives.</summary>
    public WatchSurface? WatchSurface { get { lock (gate) return watchSurface; } }
    /// <summary>The capture session the broadcast is tied to, or null when not live.</summary>
    public int? LiveCaptureSession { get { lock (gate) return IsLiveLocked ? liveCaptureSession : null; } }

    public void OnConnected() { lock (gate) connected = true; }

    /// <summary>The companion went away: everything it was doing has ended.</summary>
    public void OnDisconnected()
    {
        string? notice = null;
        lock (gate)
        {
            connected = false;
            if (IsLiveLocked) notice = "Broadcast ended: the capture companion stopped.";
            else if (IsWatchingLocked) notice = "Stopped watching: the capture companion stopped.";
            ResetLiveLocked();
            ResetWatchLocked();
        }
        if (notice is not null) Notice?.Invoke(notice);
    }

    // ---------------- Broadcasting ----------------

    public GoLiveResult RequestGoLive(bool consented, int? captureSessionId, string serverUrl, string accessToken, string room,
        LiveVideoSettings video, CaptureRegion? region, bool audio)
    {
        StartLive message;
        lock (gate)
        {
            if (!connected) return GoLiveResult.NotConnected;
            if (IsLiveLocked) return GoLiveResult.AlreadyLive;
            if (captureSessionId is not > 0) return GoLiveResult.NotCapturing;
            if (!consented) return GoLiveResult.ConsentRequired;
            if (!LiveText.IsRoomName(room)) return GoLiveResult.InvalidSettings;
            message = new StartLive(++idCounter, captureSessionId.Value, serverUrl.Trim(), accessToken, video, region, audio);
            if (IpcValidator.Validate(message) is not null) return GoLiveResult.InvalidSettings;
            liveId = message.LiveId;
            liveCaptureSession = message.CaptureSessionId;
            liveState = LiveState.Connecting;
            liveRoom = room;
            liveStatus = null;
            liveRegion = region;
        }
        send(message);
        return GoLiveResult.Sent;
    }

    /// <summary>Applies a new crop for viewers. Ignored when not live or unchanged.</summary>
    public void UpdateRegion(CaptureRegion? region)
    {
        UpdateLive? message = null;
        lock (gate)
        {
            if (!IsLiveLocked || Equals(region, liveRegion)) return;
            liveRegion = region;
            message = new UpdateLive(liveId, region);
        }
        send(message);
    }

    public void StopLive()
    {
        int id;
        lock (gate)
        {
            if (!IsLiveLocked) return;
            id = liveId;
            ResetLiveLocked();
        }
        send(new StopLive(id));
    }

    /// <summary>The capture ended (any reason): a broadcast of it must end too.</summary>
    public void OnCaptureEnded(int captureSessionId)
    {
        int id;
        lock (gate)
        {
            if (!IsLiveLocked || liveCaptureSession != captureSessionId) return;
            id = liveId;
            ResetLiveLocked();
        }
        send(new StopLive(id));
        Notice?.Invoke("Broadcast ended because the capture stopped.");
    }

    // ---------------- Watching ----------------

    public WatchResult RequestWatch(string serverUrl, string accessToken, string room, float volume, bool muted)
    {
        StartWatch message;
        lock (gate)
        {
            if (!connected) return WatchResult.NotConnected;
            if (IsWatchingLocked) return WatchResult.AlreadyWatching;
            if (!LiveText.IsRoomName(room)) return WatchResult.InvalidSettings;
            message = new StartWatch(++idCounter, serverUrl.Trim(), accessToken, volume, muted);
            if (IpcValidator.Validate(message) is not null) return WatchResult.InvalidSettings;
            watchId = message.WatchId;
            watchState = LiveState.Connecting;
            watchRoom = room;
            watchStatus = null;
            watchSurface = null;
        }
        send(message);
        return WatchResult.Sent;
    }

    public void SetWatchVolume(float volume, bool muted)
    {
        SetWatchVolume message;
        lock (gate)
        {
            if (!IsWatchingLocked) return;
            message = new SetWatchVolume(watchId, volume, muted);
            if (IpcValidator.Validate(message) is not null) return;
        }
        send(message);
    }

    private int frameMemoryRequestedFor;

    /// <summary>
    /// A70: the game could not open the watched picture's shared texture; asks the companion to send this
    /// watch's pictures through shared memory. Once per watch; true when the request was sent.
    /// </summary>
    public bool RequestFrameMemory()
    {
        int id;
        lock (gate)
        {
            if (!IsWatchingLocked || frameMemoryRequestedFor == watchId) return false;
            id = frameMemoryRequestedFor = watchId;
        }
        send(new UseFrameMemory(id));
        return true;
    }

    public void StopWatch()
    {
        int id;
        lock (gate)
        {
            if (!IsWatchingLocked) return;
            id = watchId;
            ResetWatchLocked();
        }
        send(new StopWatch(id));
    }

    // ---------------- Companion messages ----------------

    /// <summary>Returns true when the message was a live/watch message (handled or ignored as stale).</summary>
    public bool Handle(IpcMessage message)
    {
        string? notice = null;
        switch (message)
        {
            case LiveStatus s:
                lock (gate)
                {
                    if (!IsLiveLocked || s.LiveId != liveId) return true; // stale
                    if (s.State is LiveState.Off or LiveState.Failed)
                    {
                        notice = "Broadcast ended" + (string.IsNullOrEmpty(s.Detail) ? "." : ": " + LiveText.Explain(s.Detail, watching: false));
                        ResetLiveLocked();
                    }
                    else
                    {
                        liveState = s.State;
                        liveStatus = s;
                    }
                }
                break;
            case WatchStatus s:
                lock (gate)
                {
                    if (!IsWatchingLocked || s.WatchId != watchId) return true;
                    if (s.State is LiveState.Off or LiveState.Failed)
                    {
                        notice = "Stopped watching" + (string.IsNullOrEmpty(s.Detail) ? "." : ": " + LiveText.Explain(s.Detail, watching: true));
                        ResetWatchLocked();
                    }
                    else
                    {
                        watchState = s.State;
                        watchStatus = s;
                    }
                }
                break;
            case WatchSurface w:
                lock (gate)
                {
                    if (IsWatchingLocked && w.WatchId == watchId && (watchSurface is null || w.Generation >= watchSurface.Generation))
                        watchSurface = w;
                }
                return true;
            default:
                return false;
        }
        if (notice is not null) Notice?.Invoke(notice);
        return true;
    }

    private bool IsLiveLocked => liveState is LiveState.Connecting or LiveState.Live or LiveState.Reconnecting;
    private bool IsWatchingLocked => watchState is LiveState.Connecting or LiveState.Live or LiveState.Reconnecting;

    private void ResetLiveLocked()
    {
        liveState = LiveState.Off;
        liveRoom = null;
        liveStatus = null;
        liveRegion = null;
        liveCaptureSession = 0;
    }

    private void ResetWatchLocked()
    {
        watchState = LiveState.Off;
        watchRoom = null;
        watchStatus = null;
        watchSurface = null;
    }
}
