using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;

namespace Cinema.Shared.Live;

public enum GoLiveResult
{
    Sent,
    NotConnected,
    /// <summary>Going live publishes the running media session (screen capture or audio only): there must be one.</summary>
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
/// media session; a broadcast always ends when its media session (screen capture or, A110, audio-only session)
/// ends or the companion disconnects; nothing reconnects or restarts on its own.
/// </summary>
public sealed class LiveController
{
    private readonly object gate = new();
    private readonly Action<IpcMessage> send;

    private bool connected;
    private int idCounter;

    private int liveId;
    private int liveMediaSession;
    private LiveMode liveMode;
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
    /// <summary>The media session (screen capture or audio only) the broadcast is tied to, or null when not live.</summary>
    public int? LiveMediaSession { get { lock (gate) return IsLiveLocked ? liveMediaSession : null; } }
    /// <summary>A110: what the running broadcast publishes.</summary>
    public LiveMode? LiveMode { get { lock (gate) return IsLiveLocked ? liveMode : null; } }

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

    /// <param name="mediaSessionId">The running screen capture (<see cref="Ipc.LiveMode.Video"/>) or audio-only session.</param>
    /// <param name="audioBitrateKbps">A108: Radio's preset for audio-only broadcasts; 0 for video.</param>
    public GoLiveResult RequestGoLive(bool consented, int? mediaSessionId, string serverUrl, string accessToken, string room,
        LiveVideoSettings video, CaptureRegion? region, bool audio, LiveMode mode = Ipc.LiveMode.Video, int audioBitrateKbps = 0, bool audioRed = true)
    {
        StartLive message;
        lock (gate)
        {
            if (!connected) return GoLiveResult.NotConnected;
            if (IsLiveLocked) return GoLiveResult.AlreadyLive;
            if (mediaSessionId is not > 0) return GoLiveResult.NotCapturing;
            if (!consented) return GoLiveResult.ConsentRequired;
            if (!LiveText.IsRoomName(room)) return GoLiveResult.InvalidSettings;
            message = new StartLive(++idCounter, mediaSessionId.Value, serverUrl.Trim(), accessToken, video,
                mode == Ipc.LiveMode.AudioOnly ? null : region, audio, mode, mode == Ipc.LiveMode.AudioOnly ? audioBitrateKbps : 0,
                mode != Ipc.LiveMode.AudioOnly || audioRed);
            if (IpcValidator.Validate(message) is not null) return GoLiveResult.InvalidSettings;
            liveId = message.LiveId;
            liveMediaSession = message.MediaSessionId;
            liveMode = mode;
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
            if (!IsLiveLocked || liveMode != Ipc.LiveMode.Video || Equals(region, liveRegion)) return;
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

    /// <summary>
    /// A110: the one rule for both kinds of media session. Called every frame with the sessions that are running now
    /// (the screen capture's and the audio-only session's ids); a broadcast whose session is not among them ends.
    /// </summary>
    public void EndIfMediaGone(params int?[] running)
    {
        int id;
        LiveMode mode;
        lock (gate)
        {
            if (!IsLiveLocked || running.Contains(liveMediaSession)) return;
            id = liveId;
            mode = liveMode;
            ResetLiveLocked();
        }
        send(new StopLive(id));
        Notice?.Invoke(mode == Ipc.LiveMode.AudioOnly ? "Broadcast ended because the audio capture stopped." : "Broadcast ended because the capture stopped.");
    }

    /// <summary>The media session ended (any reason): a broadcast of it must end too.</summary>
    public void OnMediaEnded(int mediaSessionId)
    {
        bool ours;
        lock (gate) ours = IsLiveLocked && liveMediaSession == mediaSessionId;
        if (ours) EndIfMediaGone();
    }

    // ---------------- Watching ----------------

    /// <summary>A169: what the server calls this player in the room being watched (null = not watching), so a host watching their own room is not offered to ban themselves.</summary>
    public string? WatchIdentity { get; private set; }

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
            WatchIdentity = DevToken.IdentityOf(accessToken);
            removedByHost = false;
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
    private bool removedByHost;

    /// <summary>A167: true once after the host took this player out of the room.</summary>
    public bool TakeRemovedByHost()
    {
        lock (gate)
        {
            var was = removedByHost;
            removedByHost = false;
            return was;
        }
    }

    /// <summary>A167: takes a guest out of the room being broadcast to. False when not live.</summary>
    public bool RemoveGuest(string identity, string name, bool ban)
    {
        RemoveGuest message;
        lock (gate)
        {
            if (!IsLiveLocked) return false;
            message = new RemoveGuest(liveId, identity, name, ban);
            if (IpcValidator.Validate(message) is not null) return false;
        }
        send(message);
        return true;
    }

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
                        removedByHost = s.Detail == LiveText.RemovedByHost;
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
        liveMediaSession = 0;
    }

    private void ResetWatchLocked()
    {
        WatchIdentity = null;
        watchState = LiveState.Off;
        watchRoom = null;
        watchStatus = null;
        watchSurface = null;
    }
}
