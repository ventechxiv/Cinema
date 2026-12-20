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
    private Hosting.HostEngine Host => host;
    // A71: once the game has refused a shared texture, later capture sessions start in shared-memory mode.
    private volatile bool captureMemory;

    private NamedPipeClientStream? pipe;
    private D3DContext? d3d;
    private CaptureSession? session;
    private AudioSession? audio; // belongs to `session`; guarded by sessionGate
    private LiveBroadcaster? broadcaster; // publishes `session`; guarded by sessionGate
    private readonly SemaphoreSlim watchLock = new(1, 1);
    private LiveViewer? viewer; // guarded by watchLock
    private EmergencyHotkey? hotkey;

    public CompanionHost(string pipeName, string token, int parentPid)
    {
        this.pipeName = pipeName;
        this.token = token;
        this.parentPid = parentPid;
        host = new Hosting.HostEngine(Hosting.HostEngine.DefaultDir, m => _ = SendAsync(m));
        roomJoins = new Hosting.RoomJoinService(m => _ = SendAsync(m), LiveFor);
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
        Log.Info($"Capture device ready on {d3d.AdapterName}{(D3DContext.IsWine ? " (Wine/Proton: watching only, pictures through shared memory)" : "")}.");
        _ = Task.Run(Host.ReportNow); // A76: tell the plugin whether hosting is set up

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

        StopSession(null);
        await StopViewerAsync();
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
                return true;

            case StartLive startLive:
                await StartLiveAsync(startLive);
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
                if (ending is not null) await ending.DisposeAsync();
                return true;

            case StartWatch startWatch:
                await StopViewerAsync();
                await watchLock.WaitAsync();
                LiveViewer created2;
                try
                {
                    created2 = new LiveViewer(d3d!, startWatch, m => _ = SendAsync(m));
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
                _ = Task.Run(() => Host.StartAsync(cts.Token));
                return true;
            case HostStop:
                _ = Task.Run(Host.StopAsync);
                return true;
            // A81: room codes.
            case RoomCodeOpen roomOpen:
                roomJoins.Open(roomOpen);
                return true;
            case RoomCodeClose:
                await roomJoins.CloseAsync();
                return true;

            case Shutdown:
                return false;

            default:
                Log.Warn($"Ignoring unexpected message {message.GetType().Name}.");
                return true;
        }
    }

    /// <summary>Publishes the running capture. Refused unless it is the capture the plugin named.</summary>
    private async Task StartLiveAsync(StartLive request)
    {
        LiveBroadcaster? previous;
        LiveBroadcaster created;
        lock (sessionGate)
        {
            if (session is null || session.SessionId != request.CaptureSessionId)
            {
                previous = null;
                created = null!;
            }
            else
            {
                previous = DetachBroadcasterLocked();
                created = new LiveBroadcaster(d3d!, request, m => _ = SendAsync(m));
                broadcaster = created;
                session.Broadcaster = created;
                if (audio is not null) audio.Broadcaster = created;
            }
        }
        if (previous is not null) await previous.DisposeAsync();
        if (created is null)
        {
            await SendAsync(new LiveStatus(request.LiveId, Cinema.Shared.Live.LiveState.Failed, "The capture it was meant to broadcast is no longer running.", 0, 0, 0, 0));
            return;
        }
        Log.Info($"Live {request.LiveId}: going live with capture {request.CaptureSessionId}.");
        _ = created.StartAsync();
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
        await old.DisposeAsync();
    }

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
        // Always notify, even when idle, so the plugin can also stop anything it owns.
        var stopped = StopSession(StopReason.EmergencyStop, "Emergency stop hotkey (Ctrl+Shift+F12).")
                      ?? new CaptureStopped(null, StopReason.EmergencyStop, "Emergency stop hotkey (Ctrl+Shift+F12).");
        await SendAsync(stopped);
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
            oldLive = DetachBroadcasterLocked();
            old = session;
            oldAudio = audio;
            session = null;
            audio = null;
        }
        // Stop publishing first and synchronously: viewers must stop receiving before we report "stopped".
        if (oldLive is not null)
        {
            try
            {
                if (!oldLive.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5)))
                    Log.Warn("The broadcast did not stop within 5 s.");
            }
            catch (Exception ex)
            {
                Log.Error("Stopping the broadcast failed", ex);
            }
        }
        // Audio first, and synchronously: the microphone must be closed before we report "stopped".
        if (oldAudio is not null)
        {
            try
            {
                if (!oldAudio.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)))
                    Log.Warn("Audio did not stop within 3 s.");
            }
            catch (Exception ex)
            {
                Log.Error("Stopping audio failed", ex);
            }
        }
        if (old is null) return null;
        old.Dispose();
        return reason is { } r ? new CaptureStopped(old.SessionId, r, detail) : null;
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
            lock (sessionGate)
            {
                current = session;
                currentAudio = audio;
            }
            if (current is null || currentAudio is null) continue;
            while (currentAudio.TryTakeProblem(out var problem))
                await SendAsync(new IpcError(problem.Code, problem.Message));
            if (!currentAudio.IsSilent)
                await SendAsync(currentAudio.TakeLevels(current.TakeVideoLatencyMs()));
        }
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
        await StopViewerAsync();
        hotkey?.Dispose();
        d3d?.Dispose();
        if (pipe is not null) await pipe.DisposeAsync();
        cts.Dispose();
        writeLock.Dispose();
        watchLock.Dispose();
    }
}
