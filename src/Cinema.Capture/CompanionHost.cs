using System.Diagnostics;
using System.IO.Pipes;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;

namespace Cinema.Capture;

/// <summary>Connects to the plugin's pipe, authenticates, and serves capture requests until told to stop.</summary>
internal sealed class CompanionHost : IAsyncDisposable
{
    private readonly string pipeName;
    private readonly string token;
    private readonly int parentPid;
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly object sessionGate = new();
    private readonly Hosting.HostEngine host;
    private readonly Hosting.RoomJoinService roomJoins;
    private readonly Cinema.Shared.Live.GuestBans bans = new(); // A167
    private Hosting.HostEngine Host => host;
    // A71: once the game has refused a shared texture, later capture sessions start in shared-memory mode.
    private volatile bool captureMemory;

    private NamedPipeClientStream? pipe;
    private D3DContext? d3d;
    private CaptureSession? session;
    private AudioSession? audio; // belongs to `session`; guarded by sessionGate
    private LiveBroadcaster? broadcaster; // publishes `session` or `audioOnly`; guarded by sessionGate
    // A110: an audio-only session (Radio): sound with no screen capture. Never runs together with `session` (A111).
    private AudioSession? audioOnly; // guarded by sessionGate
    private int audioOnlyId;
    private readonly SemaphoreSlim watchLock = new(1, 1);
    private LiveViewer? viewer; // guarded by watchLock
    private EmergencyHotkey? hotkey;
    private readonly MediaControls media; // A129

    public CompanionHost(string pipeName, string token, int parentPid)
    {
        this.pipeName = pipeName;
        this.token = token;
        this.parentPid = parentPid;
        host = new Hosting.HostEngine(Hosting.HostEngine.DefaultDir, m => _ = SendAsync(m));
        roomJoins = new Hosting.RoomJoinService(m => _ = SendAsync(m), LiveFor, bans);
        media = new MediaControls(SendAsync, CapturedProcess, !D3DContext.IsWine);
        cts.Token.Register(LimitExit);
    }

    public async Task<int> RunAsync()
    {
        var ct = cts.Token;
        WatchParent();

        pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            await pipe.ConnectAsync(connectTimeout.Token);
        }

        await SendAsync(new Hello(IpcConstants.ProtocolVersion, token, Environment.ProcessId));

        IpcMessage? first;
        using (var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            helloTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            first = await IpcFraming.ReadAsync(pipe, helloTimeout.Token);
        }
        if (first is not Welcome welcome || welcome.ProtocolVersion != IpcConstants.ProtocolVersion)
        {
            Log.Error("Plugin did not accept the handshake.");
            return 3;
        }

        d3d = new D3DContext(welcome.AdapterLuid);
        d3d.WatchGate(() => _ = SendAsync(new IpcError("graphicsStuck", "The picture froze: the graphics card stopped answering KittyCast. Here is how to clear it:")),
            () => _ = Task.Run(OnGraphicsLostAsync));
        Log.Info($"Capture device ready on {d3d.AdapterName}{(D3DContext.IsWine ? " (Wine/Proton: watching only, pictures through shared memory)" : "")}.");
        _ = Task.Run(Host.ReportNow); // A76: tell the plugin whether hosting is set up
        CheckDesktopAudioExclusion();

        hotkey = new EmergencyHotkey(() => _ = EmergencyStopAsync());
        if (!await hotkey.Registered)
            await SendAsync(new IpcError("hotkeyUnavailable", "Ctrl+Shift+F12 is already used by another application; use the in-game stop button or /cinema stop."));

        using var statsTimer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var statsLoop = StatsLoopAsync(statsTimer, ct);
        using var levelsTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(66));
        var levelsLoop = LevelsLoopAsync(levelsTimer, ct);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var message = await IpcFraming.ReadAsync(pipe, ct);
                if (message is null) break; // plugin went away
                if (!await HandleAsync(message)) break;
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { Log.Info("Pipe closed."); }
        catch (InvalidDataException ex) { Log.Error("Protocol error from plugin", ex); }

        LimitExit();
        StopSession(null);
        await StopAudioOnlyAsync(null);
        await StopViewerAsync();
        await WaitBrieflyAsync(Task.WhenAll(endingLive, endingWatch));
        await media.DisposeAsync();
        await cts.CancelAsync();
        try { await statsLoop; } catch (OperationCanceledException) { }
        try { await levelsLoop; } catch (OperationCanceledException) { }
        return 0;
    }

    private async Task<bool> HandleAsync(IpcMessage message)
    {
        switch (message)
        {
            case ListSources:
                List<CaptureSourceInfo> sources;
                try
                {
                    sources = SourceEnumerator.Enumerate(parentPid);
                }
                catch (Exception ex)
                {
                    Log.Error("Source enumeration failed", ex);
                    sources = [];
                }
                await SendAsync(new SourceList(sources.Take(IpcConstants.MaxSources).ToList()));
                return true;

            case StartCapture start:
                if (StopSession(null) is { } previous) await SendAsync(previous);
                // A111: one media session at a time: a screen capture ends an audio-only session.
                if (await StopAudioOnlyAsync(StopReason.UserRequested, "A screen capture started.") is { } replaced) await SendAsync(replaced);
                CaptureSession? created = null;
                created = CaptureSession.TryCreate(d3d!, start.SessionId, start.SourceId, start.Options,
                    surface => _ = SendAsync(surface),
                    // Bound to this session: a late stop from an old session must never end a newer one.
                    (reason, detail) => _ = Task.Run(() => OnSessionStopped(created!, reason, detail)),
                    out var error);
                if (created is null)
                {
                    await SendAsync(new IpcError("startFailed", error ?? "Capture could not start."));
                    await SendAsync(new CaptureStopped(start.SessionId, StopReason.Error, error));
                    return true;
                }
                lock (sessionGate) session = created;
                try
                {
                    if (captureMemory) created.UseFrameMemory();
                    created.Start();
                    Log.Info($"Capture session {start.SessionId} started.");
                    await ApplyAudioAsync(created, start.Options.Audio);
                }
                catch (Exception ex)
                {
                    Log.Error("StartCapture failed", ex);
                    StopSession(null);
                    await SendAsync(new CaptureStopped(start.SessionId, StopReason.Error, ex.Message));
                }
                return true;

            case UseCaptureFrameMemory useCaptureMemory:
                captureMemory = true;
                CaptureSession? current;
                lock (sessionGate) current = session;
                if (current?.SessionId == useCaptureMemory.SessionId) current.UseFrameMemory();
                return true;

            case UpdateCaptureOptions update:
                CaptureSession? live;
                lock (sessionGate) live = session;
                if (live is not null)
                {
                    live.UpdateOptions(update.Options);
                    await ApplyAudioAsync(live, update.Options.Audio);
                }
                return true;

            case ListAudioSources:
                List<AudioAppInfo> apps;
                List<AudioDeviceInfo> mics;
                try
                {
                    (apps, mics) = await Task.Run(() => AudioEnumerator.Enumerate(parentPid));
                }
                catch (Exception ex)
                {
                    Log.Error("Audio source enumeration failed", ex);
                    (apps, mics) = ([], []);
                }
                await SendAsync(new AudioSourceList(apps, mics));
                return true;

            case StopCapture:
                if (StopSession(StopReason.UserRequested) is { } stopped) await SendAsync(stopped);
                // A134: always answered, so the plugin can wait for it. (A stop still under way answers for itself.)
                else if (Volatile.Read(ref closing) == 0) await SendAsync(new CaptureStopped(null, StopReason.UserRequested, null));
                return true;

            case StartLive startLive:
                await StartLiveAsync(startLive);
                return true;

            case StartAudioOnly startAudio:
                await StartAudioOnlyAsync(startAudio);
                return true;

            case UpdateAudioOnly updateAudio:
                AudioSession? running;
                lock (sessionGate) running = audioOnlyId == updateAudio.SessionId ? audioOnly : null;
                if (running is not null) await ApplyAudioOnlyAsync(running, updateAudio.Audio);
                return true;

            case StopAudioOnly stopAudio:
                if (await StopAudioOnlyAsync(StopReason.UserRequested, null, stopAudio.SessionId) is { } ended) await SendAsync(ended);
                else if (Volatile.Read(ref closing) == 0) await SendAsync(new AudioOnlyStopped(stopAudio.SessionId, StopReason.UserRequested, null));
                return true;

            case UpdateLive updateLive:
                lock (sessionGate)
                    if (broadcaster?.LiveId == updateLive.LiveId) broadcaster.UpdateRegion(updateLive.Region);
                return true;

            case StopLive stopLive:
                LiveBroadcaster? ending = null;
                lock (sessionGate)
                {
                    if (broadcaster?.LiveId == stopLive.LiveId) ending = DetachBroadcasterLocked();
                }
                // A134: it gets no more pictures or sound from here on. Leaving the room can take seconds, so it must not
                // hold up the next message, which may well be "stop capture".
                if (ending is not null) endingLive = EndAsync(ending, "The broadcast");
                return true;

            case StartWatch startWatch:
                await StopViewerAsync();
                await WaitBrieflyAsync(endingWatch);
                await watchLock.WaitAsync();
                LiveViewer created2;
                try
                {
                    created2 = new LiveViewer(d3d!, startWatch, OnWatchMessage);
                    viewer = created2;
                }
                finally
                {
                    watchLock.Release();
                }
                _ = created2.StartAsync();
                return true;

            case SetWatchVolume setVolume:
                await watchLock.WaitAsync();
                try
                {
                    if (viewer?.WatchId == setVolume.WatchId) viewer.SetVolume(setVolume.Volume, setVolume.Muted);
                }
                finally
                {
                    watchLock.Release();
                }
                return true;

            case UseFrameMemory useMemory:
                await watchLock.WaitAsync();
                try
                {
                    if (viewer?.WatchId == useMemory.WatchId) viewer.UseFrameMemory();
                }
                finally
                {
                    watchLock.Release();
                }
                return true;

            case StopWatch stopWatch:
                await StopViewerAsync(stopWatch.WatchId);
                return true;

            // A76: easy hosting. Long steps (downloads, the certificate) run off the message loop.
            case HostPrepare:
                _ = Task.Run(() => Host.PrepareAsync(cts.Token));
                return true;
            case HostAllowFirewall:
                _ = Task.Run(Host.AllowFirewallAsync);
                return true;
            case HostStart:
                _ = Host.StartAsync(cts.Token);
                return true;
            case HostStop:
                _ = Host.StopAsync();
                return true;
            // A81: room codes.
            case RoomCodeOpen roomOpen:
                roomJoins.Open(roomOpen);
                return true;
            // A167: removing and banning guests.
            case RoomBans roomBans:
                bans.Set(roomBans.Salt, roomBans.Keys);
                return true;
            case RemoveGuest removeGuest:
                _ = Task.Run(() => RemoveGuestAsync(removeGuest)); // the server may take a moment; "stop" must not wait for it
                return true;
            case RoomCodeClose:
                await roomJoins.CloseAsync();
                return true;

            // A129: media buttons. The only way in is this pipe, and the plugin sends them only for the player's own presses.
            case WatchPlayer watchPlayer:
                media.Watch(watchPlayer);
                return true;
            case PlayerCommand playerCommand:
                _ = Task.Run(() => media.RunAsync(playerCommand));
                return true;

            case Shutdown:
                return false;

            default:
                Log.Warn($"Ignoring unexpected message {message.GetType().Name}.");
                return true;
        }
    }

    /// <summary>A167: a ban counts at once, also when taking them out fails (the broadcaster then keeps trying).</summary>
    private async Task RemoveGuestAsync(RemoveGuest request)
    {
        var passOnly = false;
        var keys = request.Ban ? bans.Ban(request.Identity, out passOnly) : [];
        // A169: the host's list is saved before the server is asked, which can take seconds.
        if (request.Ban) await SendAsync(new GuestRemoved(request.Name, true, null, keys, passOnly));
        LiveBroadcaster? from;
        lock (sessionGate) from = broadcaster?.LiveId == request.LiveId ? broadcaster : null;
        var problem = from is null ? "The broadcast has ended." : await from.RemoveAsync(request.Identity);
        Log.Info($"Guest {(request.Ban ? "banned" : "removed")} by the host{(problem is null ? "" : ": " + problem)}.");
        if (!request.Ban || problem is not null) await SendAsync(new GuestRemoved(request.Name, request.Ban, problem, keys, passOnly));
    }

    /// <summary>
    /// Publishes the running media session: the screen capture (video) or the audio-only session (A110).
    /// Refused unless it is the session the plugin named.
    /// </summary>
    private async Task StartLiveAsync(StartLive request)
    {
        LiveBroadcaster? previous = null;
        LiveBroadcaster? created = null;
        lock (sessionGate)
        {
            if (request.Mode == LiveMode.AudioOnly)
            {
                if (audioOnly is not null && audioOnlyId == request.MediaSessionId)
                {
                    previous = DetachBroadcasterLocked();
                    created = new LiveBroadcaster(d3d!, request, OnLiveStatus, bans);
                    broadcaster = created;
                    audioOnly.Broadcaster = created;
                }
            }
            else if (session is not null && session.SessionId == request.MediaSessionId)
            {
                previous = DetachBroadcasterLocked();
                created = new LiveBroadcaster(d3d!, request, OnLiveStatus, bans);
                broadcaster = created;
                session.Broadcaster = created;
                if (audio is not null) audio.Broadcaster = created;
            }
        }
        if (previous is not null) endingLive = EndAsync(previous, "The previous broadcast");
        await WaitBrieflyAsync(endingLive); // the same name joins again: let the old one leave first
        if (created is null)
        {
            await SendAsync(new LiveStatus(request.LiveId, Cinema.Shared.Live.LiveState.Failed,
                request.Mode == LiveMode.AudioOnly ? "The audio it was meant to broadcast is no longer being captured." : "The capture it was meant to broadcast is no longer running.", 0, 0, 0, 0));
            return;
        }
        Log.Info($"Live {request.LiveId}: going live with {(request.Mode == LiveMode.AudioOnly ? "audio-only session" : "capture")} {request.MediaSessionId}.");
        _ = created.StartAsync();
    }

    /// <summary>A110: starts sound capture with no screen. Ends a running screen capture first (A111).</summary>
    private async Task StartAudioOnlyAsync(StartAudioOnly request)
    {
        if (D3DContext.IsWine)
        {
            // A112: like screen broadcasting, audio-only broadcasting stays off under Wine/Proton (watching only).
            await SendAsync(new IpcError("startFailed", MediaSessions.WineBroadcastBlocked));
            await SendAsync(new AudioOnlyStopped(request.SessionId, StopReason.Error, MediaSessions.WineBroadcastBlocked));
            return;
        }
        if (StopSession(StopReason.UserRequested, "Audio only started.") is { } screenEnded) await SendAsync(screenEnded);
        if (await StopAudioOnlyAsync(null) is { } old) await SendAsync(old);
        var created = new AudioSession(request.SessionId, parentPid, "");
        lock (sessionGate)
        {
            audioOnly = created;
            audioOnlyId = request.SessionId;
        }
        Log.Info($"Audio-only session {request.SessionId} started ({request.Audio.Mode}{(request.Audio.MicEnabled ? " + microphone" : "")}).");
        await ApplyAudioOnlyAsync(created, request.Audio);
        bool stillOurs;
        lock (sessionGate) stillOurs = ReferenceEquals(audioOnly, created);
        if (stillOurs) await SendAsync(new AudioOnlyStarted(request.SessionId));
    }

    private async Task ApplyAudioOnlyAsync(AudioSession target, AudioOptions options)
    {
        // Never the "captured window" mode (there is no window); the validator already refused it.
        try
        {
            await target.ApplyAsync(options);
        }
        catch (Exception ex)
        {
            Log.Error("Applying audio-only options failed", ex);
            await SendAsync(new IpcError("audioUnavailable", $"Audio could not be set up ({ex.Message})."));
        }
    }

    /// <summary>
    /// Ends the audio-only session (only <paramref name="expectedId"/>, when given) and a broadcast of it.
    /// Returns an AudioOnlyStopped to send, or null if none ran or no reason was given.
    /// </summary>
    private async Task<AudioOnlyStopped?> StopAudioOnlyAsync(StopReason? reason, string? detail = null, int? expectedId = null)
    {
        AudioSession? old;
        int id;
        LiveBroadcaster? oldLive = null;
        lock (sessionGate)
        {
            if (audioOnly is null || (expectedId is { } e && audioOnlyId != e)) return null;
            if (broadcaster?.Mode == LiveMode.AudioOnly) oldLive = DetachBroadcasterLocked();
            old = audioOnly;
            id = audioOnlyId;
            audioOnly = null;
            audioOnlyId = 0;
            Interlocked.Increment(ref closing);
        }
        try
        {
            // A134: the recorders first (the broadcast already gets nothing more), then the broadcast.
            if (oldLive is not null) endingLive = EndAsync(oldLive, "The audio-only broadcast");
            await EndAsync(old, "Sound capture"); // the microphone is closed before we report "stopped"
            if (oldLive is not null) await WaitBrieflyAsync(endingLive);
        }
        finally
        {
            Interlocked.Decrement(ref closing);
        }
        Log.Info($"Audio-only session {id} stopped{(reason is { } r ? $": {r}" : "")}.");
        return reason is { } why ? new AudioOnlyStopped(id, why, detail) : null;
    }

    /// <summary>A129: the process whose sound (else whose window) is captured; 0 when nothing is, or a whole monitor.</summary>
    private int CapturedProcess()
    {
        string? sourceId;
        AudioOptions? sound;
        lock (sessionGate)
        {
            sourceId = session?.SourceId;
            sound = (audioOnly ?? audio)?.Current;
        }
        if (sound is { Mode: AudioCaptureMode.Application }) return sound.ProcessId;
        return sourceId is null ? 0 : SourceEnumerator.ProcessIdOf(sourceId);
    }

    /// <summary>A103: whether this PC is broadcasting live to <paramref name="room"/>, and how many watch.</summary>
    private (bool Live, int Viewers) LiveFor(string room)
    {
        LiveBroadcaster? b;
        lock (sessionGate) b = broadcaster;
        return b?.StatusFor(room) ?? (false, 0);
    }

    /// <summary>Unhooks the broadcaster from capture and audio. Caller holds sessionGate and disposes the result.</summary>
    private LiveBroadcaster? DetachBroadcasterLocked()
    {
        var old = broadcaster;
        broadcaster = null;
        if (session is not null) session.Broadcaster = null;
        if (audio is not null) audio.Broadcaster = null;
        if (audioOnly is not null) audioOnly.Broadcaster = null;
        return old;
    }

    private async Task StopViewerAsync(int? watchId = null)
    {
        LiveViewer? old;
        await watchLock.WaitAsync();
        try
        {
            if (viewer is null || (watchId is { } id && viewer.WatchId != id)) return;
            old = viewer;
            viewer = null;
        }
        finally
        {
            watchLock.Release();
        }
        endingWatch = EndAsync(old, "Watching"); // A134: must not hold up the next message
    }

    // A134: broadcasts and viewers end beside the message loop; starting the next one waits for them briefly.
    private Task endingLive = Task.CompletedTask;
    private Task endingWatch = Task.CompletedTask;
    private int closing; // captures being closed right now
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(20);

    private static async Task EndAsync(IAsyncDisposable what, string name)
    {
        try
        {
            await Task.Run(() => what.DisposeAsync().AsTask()).WaitAsync(StuckAfter);
        }
        catch (TimeoutException)
        {
            EndStuckProcess($"{name} did not end within {StuckAfter.TotalSeconds:0} s");
        }
        catch (Exception ex)
        {
            Log.Error($"{name} did not end cleanly", ex);
        }
    }

    private static async Task WaitBrieflyAsync(Task ending)
    {
        try { await ending.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { Log.Warn("Going on although the last session has not left its room yet."); }
    }

    /// <summary>A134: something is stuck beyond repair. Ending this process ends everything it captures and sends; the plugin starts a new one.</summary>
    private static void EndStuckProcess(string why)
    {
        Log.Error($"{why}. Ending the capture companion so nothing keeps running.");
        Log.Flush(500);
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        self.Kill();
    }

    /// <summary>A142: a broadcast that failed is over for the plugin, so it must also leave its room and free what it holds.</summary>
    private void OnLiveStatus(LiveStatus status)
    {
        _ = SendAsync(status);
        if (status.State != Cinema.Shared.Live.LiveState.Failed) return;
        _ = Task.Run(() =>
        {
            LiveBroadcaster? failed = null;
            lock (sessionGate)
            {
                if (broadcaster?.LiveId == status.LiveId) failed = DetachBroadcasterLocked();
                if (failed is not null) endingLive = EndAsync(failed, "The failed broadcast");
            }
        });
    }

    /// <summary>A142: the same for watching.</summary>
    private void OnWatchMessage(IpcMessage message)
    {
        _ = SendAsync(message);
        if (message is WatchStatus { State: Cinema.Shared.Live.LiveState.Failed } failed) _ = Task.Run(() => StopViewerAsync(failed.WatchId));
    }

    /// <summary>A148: the graphics driver was reset or updated. Nothing here can draw any more; a new companion can.</summary>
    private async Task OnGraphicsLostAsync()
    {
        await Task.WhenAny(SendAsync(new IpcError("graphicsLost",
            "Your graphics card was reset, so sharing, watching and hosting stopped. Close the KittyCast window and open it again to carry on.")), Task.Delay(1000));
        try { await cts.CancelAsync(); } catch (ObjectDisposedException) { }
    }

    private int exitLimited;

    /// <summary>
    /// A149: the companion is ending (the game closed or crashed). It normally takes a second or two; if something hangs, it
    /// must not live on without the game, still capturing or hosting.
    /// </summary>
    private void LimitExit()
    {
        if (Interlocked.Exchange(ref exitLimited, 1) != 0) return;
        new Thread(() =>
        {
            Thread.Sleep(ExitLimit);
            EndStuckProcess($"Still not closed after {ExitLimit.TotalSeconds:0} s");
        }) { IsBackground = true, Name = "KittyCast exit limit" }.Start();
    }

    /// <summary>Closing the router's ports alone may take 15 s when it answers slowly.</summary>
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(35);

    private async Task OnSessionStopped(CaptureSession origin, StopReason reason, string? detail)
    {
        lock (sessionGate)
        {
            if (!ReferenceEquals(session, origin)) return; // already replaced or stopped
        }
        Log.Info($"Capture session {origin.SessionId} stopped: {reason}.");
        if (StopSession(reason, detail, origin) is { } stopped) await SendAsync(stopped);
    }

    private async Task EmergencyStopAsync()
    {
        Log.Warn("Emergency stop hotkey pressed.");
        // A134: in a freeze there is nothing left to end cleanly, and an earlier Stop may already be waiting on it.
        if (d3d is { IsStuck: true }) EndStuckProcess("Emergency stop while the graphics work is stuck");
        // Always notify, even when idle, so the plugin can also stop anything it owns.
        var stopped = StopSession(StopReason.EmergencyStop, "Emergency stop hotkey (Ctrl+Shift+F12).")
                      ?? new CaptureStopped(null, StopReason.EmergencyStop, "Emergency stop hotkey (Ctrl+Shift+F12).");
        // A110: the hotkey ends audio-only sessions (and their broadcast) too; always notify, like captures.
        var audioStopped = await StopAudioOnlyAsync(StopReason.EmergencyStop, "Emergency stop hotkey (Ctrl+Shift+F12).")
                           ?? new AudioOnlyStopped(null, StopReason.EmergencyStop, "Emergency stop hotkey (Ctrl+Shift+F12).");
        await SendAsync(stopped);
        await SendAsync(audioStopped);
    }

    /// <summary>
    /// Disposes the active session (only if it is <paramref name="expected"/>, when given).
    /// Returns a CaptureStopped to send, or null if nothing was running or no reason was given.
    /// </summary>
    private CaptureStopped? StopSession(StopReason? reason, string? detail = null, CaptureSession? expected = null)
    {
        CaptureSession? old;
        AudioSession? oldAudio;
        LiveBroadcaster? oldLive;
        lock (sessionGate)
        {
            if (expected is not null && !ReferenceEquals(session, expected)) return null;
            // A110: only a broadcast of the screen capture ends with it; an audio-only broadcast has its own session.
            oldLive = broadcaster?.Mode == LiveMode.AudioOnly ? null : DetachBroadcasterLocked();
            old = session;
            oldAudio = audio;
            session = null;
            audio = null;
            if (old is not null) Interlocked.Increment(ref closing);
        }
        try
        {
            // The broadcast was unhooked above, so viewers get nothing new from here on.
            if (oldLive is not null) endingLive = EndAsync(oldLive, "The broadcast");
            // A134: the capture first: nothing below can keep it running.
            old?.Dispose();
            if (old is { CleanedUp: false }) EndStuckProcess("The capture was closed but a picture is still being handled");
            // The microphone must be closed before we report "stopped".
            if (oldAudio is not null)
            {
                EndAsync(oldAudio, "Sound capture").Wait(); // ends, or ends the process
            }
            if (oldLive is not null && !endingLive.Wait(TimeSpan.FromSeconds(5)))
                Log.Warn("The broadcast is still leaving its room.");
        }
        finally
        {
            if (old is not null) Interlocked.Decrement(ref closing);
        }
        return old is not null && reason is { } r ? new CaptureStopped(old.SessionId, r, detail) : null;
    }

    /// <summary>Starts, changes or stops audio for <paramref name="owner"/> (ignored if it is no longer the active session).</summary>
    private async Task ApplyAudioAsync(CaptureSession owner, AudioOptions? options)
    {
        options ??= AudioOptions.Off;
        AudioSession? target;
        lock (sessionGate)
        {
            if (!ReferenceEquals(session, owner)) return;
            if (audio is null && !options.IsSilent)
                audio = new AudioSession(owner.SessionId, parentPid, owner.SourceId) { Broadcaster = broadcaster };
            target = audio;
        }
        if (target is null) return;
        try
        {
            await target.ApplyAsync(options);
        }
        catch (Exception ex)
        {
            Log.Error("Applying audio options failed", ex);
            await SendAsync(new IpcError("audioUnavailable", $"Audio could not be set up ({ex.Message})."));
        }
    }

    /// <summary>Meters at ~15 Hz while audio is captured, plus any audio problems.</summary>
    private async Task LevelsLoopAsync(PeriodicTimer timer, CancellationToken ct)
    {
        while (await timer.WaitForNextTickAsync(ct))
        {
            CaptureSession? current;
            AudioSession? currentAudio;
            AudioSession? radio;
            lock (sessionGate)
            {
                current = session;
                currentAudio = audio;
                radio = audioOnly;
            }
            if (radio is not null)
            {
                // A110: audio-only sessions have meters too (no picture, so no video latency).
                while (radio.TryTakeProblem(out var problem))
                    await SendAsync(new IpcError(problem.Code, problem.Message));
                if (!radio.IsSilent) await SendAsync(radio.TakeLevels(0));
            }
            if (current is null || currentAudio is null) continue;
            while (currentAudio.TryTakeProblem(out var problem))
                await SendAsync(new IpcError(problem.Code, problem.Message));
            if (!currentAudio.IsSilent)
                await SendAsync(currentAudio.TakeLevels(current.TakeVideoLatencyMs()));
        }
    }

    /// <summary>
    /// A110 (no feedback): desktop audio is "every process except the game's process tree". KittyCast's companion plays
    /// watched broadcasts, so it must be inside that tree: it is, because the plugin starts it from the game. Checked
    /// here so a different launch (a debugger, a wrapper) is visible in the log and to the player instead of looping back.
    /// </summary>
    private void CheckDesktopAudioExclusion()
    {
        var parent = ParentProcessId.Of(Environment.ProcessId);
        if (parent == parentPid)
        {
            Log.Info($"Desktop audio excludes the game (process {parentPid}) and its children, which include this companion.");
            return;
        }
        Log.Warn($"The companion's parent is process {parent}, not the game ({parentPid}): desktop audio would include KittyCast's own playback.");
        _ = SendAsync(new IpcError("audioLoopback", "KittyCast's helper was not started by the game, so desktop audio could include what you are watching. Pick one application's audio instead."));
    }

    private async Task StatsLoopAsync(PeriodicTimer timer, CancellationToken ct)
    {
        var warnedRegion = false;
        while (await timer.WaitForNextTickAsync(ct))
        {
            host.CheckAlive();
            CaptureSession? current;
            lock (sessionGate) current = session;
            if (current is null) continue;
            current.CheckSourceAlive();
            if (current.RegionOutsideSource && !warnedRegion)
                await SendAsync(new IpcError("regionOutsideSource", "The capture region is outside the source, so nothing is shown. Adjust the region."));
            warnedRegion = current.RegionOutsideSource;
            await SendAsync(current.TakeStats());
        }
    }

    private async Task SendAsync(IpcMessage message)
    {
        try
        {
            if (pipe is null || !pipe.IsConnected) return;
            // The plugin drops the whole connection on an invalid message, so never send one: one bad
            // status (e.g. a long error text) must not stop every capture.
            if (IpcValidator.Validate(message) is { } problem)
            {
                Log.Warn($"Not sending an invalid {message.GetType().Name} ({problem}).");
                return;
            }
            await writeLock.WaitAsync(cts.Token);
            try
            {
                await IpcFraming.WriteAsync(pipe, message, cts.Token);
            }
            finally
            {
                writeLock.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Exit when FFXIV exits, even if the pipe somehow stays open.</summary>
    private void WatchParent()
    {
        try
        {
            var parent = Process.GetProcessById(parentPid);
            parent.EnableRaisingEvents = true;
            parent.Exited += (_, _) =>
            {
                Log.Info("Game process exited.");
                cts.Cancel();
            };
            if (parent.HasExited) cts.Cancel();
        }
        catch (ArgumentException)
        {
            cts.Cancel();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Some setups lock the game process down so no other process may open it, not even its own child
            // (A62: "Access is denied" on a tester's PC killed the companion at every start). Watching the game
            // is only a backup: when the game goes away its end of the pipe closes and the run loop ends anyway.
            Log.Warn($"Cannot watch the game process ({ex.Message}); relying on the pipe closing when the game exits.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await host.DisposeAsync(); // ends the server programs and closes the router ports
        await roomJoins.DisposeAsync();
        StopSession(null);
        await StopAudioOnlyAsync(null);
        await StopViewerAsync();
        hotkey?.Dispose();
        d3d?.Dispose();
        if (pipe is not null) await pipe.DisposeAsync();
        cts.Dispose();
        writeLock.Dispose();
        watchLock.Dispose();
    }
}
