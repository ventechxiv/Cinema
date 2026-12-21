using System.Runtime.InteropServices;
using Cinema.Shared.Ipc;
using Cinema.Shared.Player;
using Windows.Media.Control;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Cinema.Capture;

/// <summary>
/// A129: Windows' media controls (the ones behind the keyboard's media keys). Reports the app to control while the
/// plugin asks for it, and presses its buttons only for a <see cref="PlayerCommand"/>. Track titles stay on this PC.
/// </summary>
/// <param name="capturedProcess">The process of the app being captured, or 0.</param>
/// <param name="supported">False under Wine/Proton, which has no media controls.</param>
internal sealed class MediaControls(Func<IpcMessage, Task> send, Func<int> capturedProcess, bool supported) : IAsyncDisposable
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3); // the app answers these calls, and it may hang
    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(2);     // also notices a capture starting or changing

    private readonly object gate = new();
    private readonly SemaphoreSlim commandLock = new(1, 1);
    private SessionManager? manager;
    private CancellationTokenSource? watch; // guarded by gate
    private Task watchTask = Task.CompletedTask;
    private volatile string? chosen;
    private volatile SemaphoreSlim? wake;
    private (int Pid, string? Process, string? Packaged) lastCaptured;

    /// <summary>Starts, changes or stops the reports.</summary>
    public void Watch(WatchPlayer request)
    {
        chosen = request.ChosenId;
        lock (gate)
        {
            if (!request.On)
            {
                watch?.Cancel();
                watch = null;
                return;
            }
            if (watch is not null) { Wake(); return; }
            var cts = watch = new CancellationTokenSource();
            var previous = watchTask;
            watchTask = Task.Run(async () =>
            {
                await previous;
                try { await WatchLoopAsync(cts.Token); }
                catch (OperationCanceledException) { }
                finally { cts.Dispose(); }
            });
        }
    }

    public async Task RunAsync(PlayerCommand command)
    {
        await commandLock.WaitAsync();
        try
        {
            var ok = false;
            try
            {
                ok = await PressAsync(command);
            }
            catch (Exception ex)
            {
                Log.Warn($"Media controls: {command.Button} failed ({ex.GetType().Name}: {ex.Message}).");
            }
            await send(new PlayerCommandResult(command.CommandId, ok, ok ? null : PlayerController.NoControls));
            Wake();
        }
        finally
        {
            commandLock.Release();
        }
    }

    private async Task<bool> PressAsync(PlayerCommand command)
    {
        if (await ManagerAsync() is not { } m) return false;
        var (session, _, _) = Find(m, command.ChosenId);
        if (session is null) return false;
        var info = session.GetPlaybackInfo();
        var controls = info.Controls;
        var playing = info.PlaybackStatus == PlaybackStatus.Playing;
        var button = command.Button == PlayerButton.PlayPause ? (playing ? PlayerButton.Pause : PlayerButton.Play) : command.Button;
        switch (button)
        {
            case PlayerButton.Play when playing:
            case PlayerButton.Pause when !playing:
                return true; // already so
            case PlayerButton.Play when controls.IsPlayEnabled:
                return await session.TryPlayAsync().AsTask().WaitAsync(CallTimeout);
            case PlayerButton.Pause when controls.IsPauseEnabled:
                return await session.TryPauseAsync().AsTask().WaitAsync(CallTimeout);
            case PlayerButton.Play or PlayerButton.Pause when controls.IsPlayPauseToggleEnabled:
                return await session.TryTogglePlayPauseAsync().AsTask().WaitAsync(CallTimeout);
            case PlayerButton.Next when controls.IsNextEnabled:
                return await session.TrySkipNextAsync().AsTask().WaitAsync(CallTimeout);
            case PlayerButton.Previous when controls.IsPreviousEnabled:
                return await session.TrySkipPreviousAsync().AsTask().WaitAsync(CallTimeout);
            default:
                return false;
        }
    }

    private async Task<SessionManager?> ManagerAsync()
    {
        if (!supported) return null;
        return manager ??= await SessionManager.RequestAsync().AsTask().WaitAsync(CallTimeout);
    }

    private async Task WatchLoopAsync(CancellationToken ct)
    {
        using var signal = new SemaphoreSlim(0, 1);
        wake = signal;
        SessionManager? m = null;
        try
        {
            m = await ManagerAsync();
        }
        catch (Exception ex)
        {
            Log.Warn($"Media controls are not available ({ex.GetType().Name}: {ex.Message}).");
        }
        if (m is null)
        {
            wake = null;
            await send(PlayerStatus.None);
            return;
        }

        Session? followed = null;
        PlayerStatus? sent = null;
        m.SessionsChanged += OnSessions;
        m.CurrentSessionChanged += OnCurrent;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                PlayerStatus status;
                try
                {
                    var (session, captured, apps) = Find(m, chosen);
                    Follow(session);
                    status = session is null ? PlayerStatus.None : await DescribeAsync(session, captured, apps);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // An app that closes while it is being read; the next look sees the new state.
                    Log.Warn($"Media controls: could not read the media app ({ex.GetType().Name}).");
                    status = PlayerStatus.None;
                }
                if (ct.IsCancellationRequested) break;
                if (!Same(status, sent)) await send(sent = status);
                await signal.WaitAsync(Recheck, ct);
                await Task.Delay(50, ct); // a track change raises several events at once
            }
        }
        finally
        {
            wake = null;
            Follow(null);
            m.SessionsChanged -= OnSessions;
            m.CurrentSessionChanged -= OnCurrent;
        }

        void Follow(Session? next)
        {
            if (ReferenceEquals(followed, next)) return;
            if (followed is not null)
            {
                followed.PlaybackInfoChanged -= OnPlayback;
                followed.MediaPropertiesChanged -= OnTrack;
            }
            followed = next;
            if (next is null) return;
            next.PlaybackInfoChanged += OnPlayback;
            next.MediaPropertiesChanged += OnTrack;
        }
        void OnSessions(SessionManager s, SessionsChangedEventArgs e) => Wake();
        void OnCurrent(SessionManager s, CurrentSessionChangedEventArgs e) => Wake();
        void OnPlayback(Session s, PlaybackInfoChangedEventArgs e) => Wake();
        void OnTrack(Session s, MediaPropertiesChangedEventArgs e) => Wake();
    }

    private void Wake()
    {
        try { if (wake is { CurrentCount: 0 } w) w.Release(); }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException) { } // already awake, or just stopped
    }

    /// <summary>The app to control, whether it is the captured one, and all apps to choose from.</summary>
    private (Session? Session, bool Captured, List<PlayerApp> Apps) Find(SessionManager m, string? chosenId)
    {
        var (process, packaged) = CapturedApp();
        var currentId = m.GetCurrentSession()?.SourceAppUserModelId;
        var sessions = new List<Session>();
        var candidates = new List<PlayerApps.Candidate>();
        foreach (var s in m.GetSessions())
        {
            var id = s.SourceAppUserModelId;
            if (!PlayerLimits.IsAppId(id)) continue;
            sessions.Add(s);
            candidates.Add(new(id, PlayerApps.BelongsTo(id, process, packaged), id == currentId, s.GetPlaybackInfo().PlaybackStatus == PlaybackStatus.Playing));
        }
        var picked = PlayerApps.Pick(candidates, chosenId);
        if (picked < 0) return (null, false, []);
        var apps = candidates.Select(c => c.Id).Distinct().Take(PlayerLimits.MaxApps).Select(id => new PlayerApp(id, PlayerApps.Label(id))).ToList();
        return (sessions[picked], candidates[picked].Captured, apps);
    }

    private static async Task<PlayerStatus> DescribeAsync(Session session, bool captured, List<PlayerApp> apps)
    {
        var id = session.SourceAppUserModelId;
        var info = session.GetPlaybackInfo();
        var c = info.Controls;
        string? title = null, artist = null;
        try
        {
            var track = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CallTimeout);
            title = PlayerText.Clean(track?.Title, PlayerLimits.MaxTextLength);
            artist = PlayerText.Clean(track?.Artist, PlayerLimits.MaxTextLength);
        }
        catch (Exception)
        {
            // Some apps don't give a title; the buttons work without one.
        }
        var state = info.PlaybackStatus switch
        {
            PlaybackStatus.Playing => PlayerPlayState.Playing,
            PlaybackStatus.Paused => PlayerPlayState.Paused,
            _ => PlayerPlayState.Stopped,
        };
        return new PlayerStatus(true, id, PlayerApps.Label(id), captured, state,
            c.IsPlayEnabled || c.IsPlayPauseToggleEnabled, c.IsPauseEnabled || c.IsPlayPauseToggleEnabled, c.IsNextEnabled, c.IsPreviousEnabled, title, artist, apps);
    }

    /// <summary>Records compare lists by reference, so the app lists are compared apart.</summary>
    private static bool Same(PlayerStatus a, PlayerStatus? b) => b is not null && a.Apps.SequenceEqual(b.Apps) && a with { Apps = b.Apps } == b;

    private (string? Process, string? Packaged) CapturedApp()
    {
        var pid = capturedProcess();
        var last = lastCaptured;
        if (pid == last.Pid) return (last.Process, last.Packaged);
        string? name = null, packaged = null;
        if (pid > 0)
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                name = p.ProcessName;
                packaged = PackagedId(pid);
            }
            catch (Exception)
            {
                // Exited: no captured app.
            }
        }
        lastCaptured = (pid, name, packaged);
        return (name, packaged);
    }

    /// <summary>A Store app's own AppUserModelId, or null for an ordinary program.</summary>
    private static unsafe string? PackagedId(int pid)
    {
        const uint queryLimitedInformation = 0x1000;
        var handle = OpenProcess(queryLimitedInformation, 0, (uint)pid);
        if (handle == 0) return null;
        try
        {
            var buffer = stackalloc char[512];
            uint length = 512;
            return GetApplicationUserModelId(handle, &length, buffer) == 0 && length > 1 ? new string(buffer, 0, (int)length - 1) : null;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint OpenProcess(uint access, int inherit, uint pid);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int CloseHandle(nint handle);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern unsafe int GetApplicationUserModelId(nint process, uint* length, char* id);

    public async ValueTask DisposeAsync()
    {
        Task running;
        lock (gate)
        {
            watch?.Cancel();
            watch = null;
            running = watchTask;
        }
        try { await running.WaitAsync(CallTimeout); }
        catch (Exception ex) { Log.Warn($"Media controls did not stop cleanly ({ex.GetType().Name})."); }
    }
}
