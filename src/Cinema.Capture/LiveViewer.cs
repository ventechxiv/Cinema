using System.Diagnostics;
using Cinema.Shared.Audio;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using LiveKit.Proto;
using LiveKit.Rtc;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using TerraFX.Interop.DirectX;
using RoomOptions = LiveKit.Rtc.RoomOptions;

namespace Cinema.Capture;

/// <summary>
/// Watches a LiveKit room: the first broadcaster's screen-share video is written into a shared
/// texture for the plugin (same keyed-mutex protocol as the local capture), and its audio is played
/// on the default output device. One broadcaster per room in this milestone; others are ignored.
/// </summary>
internal sealed class LiveViewer : IAsyncDisposable
{
    /// <summary>Audio older than this in the playback buffer is dropped, so delay can't build up.</summary>
    // Playback buffer bounds (A63): skip incoming audio above the high mark until back at the low mark.
    private const double AudioHighWaterMs = 80;
    private const double AudioLowWaterMs = 40;
    private bool trimmingAudio;
    private long audioBufferedSumMs, audioBufferedSamples, audioBufferedMaxMs, audioFramesSkipped;
    private Track? audioTrack;

    // Lip sync (A66): pictures are held back by the extra time the sound spends on its way.
    private const double OutputDeviceMs = 60;   // the WASAPI player's latency (EnsurePlayer)
    private const double GameDisplayMs = 20;    // hand-off to the game and its next frame (estimate)
    // Held pictures are bounded by memory (A68): 1.5 s at 30 FPS is 45 frames, ~165 MB at 720p but
    // ~375 MB at 1080p, so the queue keeps at most 256 MB (about 1 s of 1080p) and 60 frames.
    private const int MaxHeldFrames = 60;
    private const long MaxHeldBytes = 256L * 1024 * 1024;
    private readonly LipSync lipSync = new();
    private readonly JitterDelayMeter audioJitter = new();
    private readonly JitterDelayMeter videoJitter = new();
    private readonly Queue<HeldFrame> held = new(); // under heldGate
    private readonly object heldGate = new();
    private readonly AutoResetEvent heldSignal = new(false);
    private Thread? releaser;
    private long holdTicks;        // current hold in Stopwatch ticks (read by the releaser)
    private long heldDropped;      // held frames dropped because the queue was full
    private string lipSyncSummary = "lip sync: not measured yet";

    private sealed record HeldFrame(byte[] Pixels, int Width, int Height, long ArrivedTicks);

    // A70: pictures through shared memory instead of a shared texture (written under heldGate).
    private volatile bool useMemory = D3DContext.IsWine; // A73: cross-process shared textures are unreliable under Wine/Proton
    private FrameMemory? memory;

    private readonly D3DContext d3d;
    private readonly StartWatch start;
    private readonly Action<IpcMessage> send;
    private readonly Room room = new();
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();

    private LiveState state = LiveState.Connecting;
    private string? detail;
    private string? broadcaster;
    private string? broadcasterIdentity;
    private string? videoTrackSid;
    private string? audioTrackSid;
    private CancellationTokenSource? videoCts;
    private CancellationTokenSource? audioCts;
    private SharedSurface? surface; // used under d3d.Gate
    private int generation;
    private long framesShown;
    private long framesReceived;  // from LiveKit, before the hand-off to the game
    private long framesReplaced;  // replaced by a newer frame before the game had taken the previous one
    private nint staged;             // ID3D11Texture2D*: the newest frame, waiting for the game (under d3d.Gate)
    private bool pending;            // staged holds a frame the game has not been given (under d3d.Gate)
    private readonly AutoResetEvent framePending = new(false);
    private Thread? presenter;
    private long handleTicks;     // time spent converting and copying received frames (Stopwatch ticks)
    private long handleMaxTicks;
    private long gapMaxTicks;     // longest wait between two frames from LiveKit
    private volatile Track? videoTrack;
    private volatile float volume;
    private volatile bool muted;
    private WasapiPlayer? player;
    private BufferedWaveProvider? buffer;
    private Task? connecting; // A142
    private Task? statusWorker;
    private int disposed;

    public LiveViewer(D3DContext d3d, StartWatch start, Action<IpcMessage> send)
    {
        this.d3d = d3d;
        this.start = start;
        this.send = send;
        volume = start.Volume;
        muted = start.Muted;
    }

    public int WatchId => start.WatchId;

    public async Task StartAsync()
    {
        room.TrackSubscribed += (_, e) => OnTrackSubscribed(e.Track, e.Participant);
        room.TrackUnsubscribed += (_, e) => OnTrackUnsubscribed(e.Track);
        room.ParticipantDisconnected += (_, p) => { if (p.Identity == broadcasterIdentity) ClearBroadcaster("The broadcaster left."); else Report(); };
        room.ParticipantConnected += (_, _) => Report(); // A80: the name list follows who comes and goes
        room.Reconnecting += (_, _) => SetState(LiveState.Reconnecting, "Connection lost; reconnecting…");
        room.Reconnected += (_, _) => SetState(LiveState.Live, null);
        room.Disconnected += (_, reason) => SetState(LiveState.Failed, reason == DisconnectReason.ParticipantRemoved
            ? LiveText.RemovedByHost : $"Disconnected from the server ({reason}).");
        Report();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            connecting = room.ConnectAsync(start.ServerUrl, start.AccessToken, new RoomOptions { AutoSubscribe = true }, CancellationToken.None);
            await connecting.WaitAsync(timeout.Token);
            if (Volatile.Read(ref disposed) != 0) return;
            SetState(LiveState.Live, "Waiting for a broadcast…");
            statusWorker = Task.Run(StatusLoopAsync);
            presenter = new Thread(PresentLoop) { IsBackground = true, Name = "KittyCast watch presenter" };
            presenter.Start();
            releaser = new Thread(ReleaseLoop) { IsBackground = true, Name = "KittyCast watch lip sync" };
            releaser.Start();
            Log.Info($"Watch {start.WatchId}: joined.");
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? "No answer within 15 seconds. The host's server is off, or their router or firewall blocks TCP 7881 and UDP 7882." : ex.Message;
            if (stop.IsCancellationRequested) { Log.Info($"Watch {start.WatchId}: joining was cancelled."); return; }
            Log.Error($"Watch {start.WatchId}: could not join", ex);
            SetState(LiveState.Failed, "Could not connect: " + message);
        }
    }

    public void SetVolume(float newVolume, bool newMuted)
    {
        volume = Math.Clamp(newVolume, 0f, AudioLimits.MaxVolume);
        muted = newMuted;
    }

    private void OnTrackSubscribed(Track track, RemoteParticipant participant)
    {
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0) return; // a join that went through after we gave up on it (A142)
            if (broadcasterIdentity is not null && participant.Identity != broadcasterIdentity) return; // one broadcaster
            if (track.Kind == TrackKind.KindVideo && videoTrackSid is null)
            {
                broadcasterIdentity = participant.Identity;
                broadcaster = Clean(participant.Name) ?? Clean(participant.Identity) ?? "Someone";
                videoTrackSid = track.Sid;
                videoTrack = track;
                videoCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var ct = videoCts.Token;
                _ = Task.Run(() => VideoLoopAsync(track, ct));
                detail = null;
            }
            else if (track.Kind == TrackKind.KindAudio && audioTrackSid is null)
            {
                broadcasterIdentity ??= participant.Identity;
                // A108: a Radio broadcast has no picture: its sound names the broadcaster.
                broadcaster ??= Clean(participant.Name) ?? Clean(participant.Identity) ?? "Someone";
                detail = null;
                audioTrackSid = track.Sid;
                audioTrack = track;
                audioCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var ct = audioCts.Token;
                _ = Task.Run(() => AudioLoopAsync(track, ct));
            }
            else return;
        }
        Log.Info($"Watch {start.WatchId}: receiving {track.Kind} ({track.Source}).");
        Report();
    }

    private void OnTrackUnsubscribed(Track track)
    {
        lock (gate)
        {
            if (track.Sid == videoTrackSid)
            {
                videoCts?.Cancel();
                videoTrackSid = null;
                videoTrack = null;
                FlushHeld();
            }
            else if (track.Sid == audioTrackSid)
            {
                audioCts?.Cancel();
                audioTrackSid = null;
                audioTrack = null;
            }
            else return;
            if (videoTrackSid is null && audioTrackSid is null)
            {
                broadcasterIdentity = null;
                broadcaster = null;
                detail = "Waiting for a broadcast…";
            }
        }
        Report();
    }

    private void ClearBroadcaster(string message)
    {
        lock (gate)
        {
            videoCts?.Cancel();
            audioCts?.Cancel();
            videoTrackSid = audioTrackSid = null;
            audioTrack = null;
            videoTrack = null;
            broadcasterIdentity = null;
            broadcaster = null;
            detail = message;
        }
        FlushHeld();
        Report();
    }

    /// <summary>Largest picture accepted from a broadcaster (the sender picks the size; bound GPU memory).</summary>
    private const int MaxWatchDimension = 4096;

    private async Task VideoLoopAsync(Track track, CancellationToken ct)
    {
        try
        {
            using var stream = new VideoStream(track, VideoBufferType.Bgra, 2);
            var tooLarge = false;
            long lastFrameTicks = 0;
            await foreach (var frameEvent in stream.WithCancellation(ct))
            {
                var frame = frameEvent.Frame;
                if (frame.Width < Cinema.Shared.Capture.CaptureLimits.MinDimension || frame.Height < Cinema.Shared.Capture.CaptureLimits.MinDimension) continue;
                if (frame.Width > MaxWatchDimension || frame.Height > MaxWatchDimension)
                {
                    if (!tooLarge)
                    {
                        tooLarge = true;
                        lock (gate) detail = $"The broadcast picture is too large to show ({frame.Width}×{frame.Height}; limit {MaxWatchDimension}).";
                        Report();
                    }
                    continue;
                }
                if (tooLarge)
                {
                    tooLarge = false;
                    lock (gate) detail = null;
                }
                var began = Stopwatch.GetTimestamp();
                if (lastFrameTicks != 0) InterlockedMax(ref gapMaxTicks, began - lastFrameTicks);
                lastFrameTicks = began;
                if (frame.Type != VideoBufferType.Bgra) frame = frame.Convert(VideoBufferType.Bgra, false);
                Interlocked.Increment(ref framesReceived);
                Deliver(frame.Data, frame.Width, frame.Height, began);
                var spent = Stopwatch.GetTimestamp() - began;
                Interlocked.Add(ref handleTicks, spent);
                InterlockedMax(ref handleMaxTicks, spent);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"Watch {start.WatchId}: video failed", ex);
            lock (gate) detail = "The picture stopped: " + ex.Message;
            Report();
        }
    }

    /// <summary>
    /// Lip sync (A66): with no hold, a frame goes straight to <see cref="Write"/>; otherwise a copy waits
    /// in <see cref="held"/> until it is old enough, and <see cref="ReleaseLoop"/> writes it.
    /// </summary>
    private void Deliver(ReadOnlySpan<byte> data, int width, int height, long arrivedTicks)
    {
        var size = width * height * 4;
        if (data.Length < size) return;
        lock (heldGate)
        {
            if (Interlocked.Read(ref holdTicks) <= 0 && held.Count == 0)
            {
                // Nothing held: show it now (outside heldGate would race a frame being queued; this is cheap).
                Write(data, width, height);
                return;
            }
            var pixels = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
            data[..size].CopyTo(pixels);
            held.Enqueue(new HeldFrame(pixels, width, height, arrivedTicks));
            var limit = (int)Math.Clamp(MaxHeldBytes / size, 2, MaxHeldFrames);
            while (held.Count > limit)
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(held.Dequeue().Pixels);
                Interlocked.Increment(ref heldDropped);
            }
        }
        heldSignal.Set();
    }

    /// <summary>Writes held frames once they have waited the current hold (A66).</summary>
    private void ReleaseLoop()
    {
        TimerResolution.Begin();
        try
        {
            while (Volatile.Read(ref disposed) == 0)
            {
                HeldFrame? next;
                lock (heldGate) next = held.Count > 0 ? held.Peek() : null;
                if (next is null)
                {
                    heldSignal.WaitOne(250);
                    continue;
                }
                var waitTicks = next.ArrivedTicks + Interlocked.Read(ref holdTicks) - Stopwatch.GetTimestamp();
                if (waitTicks > 0)
                {
                    // Wake early when a frame arrives or the hold changes, then check again.
                    heldSignal.WaitOne(TimeSpan.FromMilliseconds(Math.Clamp(waitTicks * 1000.0 / Stopwatch.Frequency, 1, 100)));
                    continue;
                }
                lock (heldGate)
                {
                    if (held.Count == 0 || !ReferenceEquals(held.Peek(), next)) continue; // flushed meanwhile
                    held.Dequeue();
                    // Write under heldGate keeps frames in order with Deliver's direct path.
                    Write(next.Pixels.AsSpan(0, next.Width * next.Height * 4), next.Width, next.Height);
                }
                System.Buffers.ArrayPool<byte>.Shared.Return(next.Pixels);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Watch {start.WatchId}: lip sync stopped", ex);
            Interlocked.Exchange(ref holdTicks, 0);
        }
        finally
        {
            TimerResolution.End();
        }
    }

    /// <summary>Drops held frames (the broadcaster changed or left) and starts lip sync over.</summary>
    private void FlushHeld()
    {
        lock (heldGate)
        {
            while (held.Count > 0) System.Buffers.ArrayPool<byte>.Shared.Return(held.Dequeue().Pixels);
        }
        lipSync.Reset();
        audioJitter.Reset();
        videoJitter.Reset();
        Interlocked.Exchange(ref holdTicks, 0);
        heldSignal.Set();
    }

    /// <summary>
    /// Once a second (A66): how long sound and pictures each take from arriving to being heard or seen,
    /// and the hold that lines them up.
    /// </summary>
    private async Task UpdateLipSyncAsync()
    {
        var v = videoTrack;
        var a = audioTrack;
        if (v is null || a is null)
        {
            if (Interlocked.Read(ref holdTicks) != 0) FlushHeld();
            lipSyncSummary = "lip sync: off (needs both picture and sound)";
            return;
        }
        var videoMs = await JitterAsync(v, videoJitter);
        var audioMs = await JitterAsync(a, audioJitter);
        if (videoMs is null || audioMs is null) return;
        var playbackMs = buffer?.BufferedDuration.TotalMilliseconds ?? 0;
        var soundMs = audioMs.Value + playbackMs + OutputDeviceMs;
        var pictureMs = videoMs.Value + GameDisplayMs;
        var hold = lipSync.Update(soundMs, pictureMs);
        Interlocked.Exchange(ref holdTicks, (long)(hold * Stopwatch.Frequency / 1000));
        heldSignal.Set();
        int queued;
        lock (heldGate) queued = held.Count;
        lipSyncSummary = $"lip sync: sound {soundMs:0} ms (jitter {audioMs:0} + playback {playbackMs:0} + device {OutputDeviceMs:0}), "
            + $"picture {pictureMs:0} ms (jitter {videoMs:0} + display {GameDisplayMs:0}), holding pictures {hold:0} ms, "
            + $"{queued} waiting, {Interlocked.Exchange(ref heldDropped, 0)} dropped";
    }

    private async Task<double?> JitterAsync(Track track, JitterDelayMeter meter)
    {
        try
        {
            var stats = await track.GetStatsAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(2), stop.Token);
            foreach (var s in stats)
            {
                if (s.StatsCase != LiveKit.Proto.RtcStats.StatsOneofCase.InboundRtp) continue;
                var i = s.InboundRtp.Inbound;
                return meter.Update(i.JitterBufferDelay, i.JitterBufferEmittedCount);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception) { }
        return meter.CurrentMs;
    }

    /// <summary>
    /// Uploads one frame into the private waiting texture and hands it to the game at once if the game
    /// has taken the previous one; otherwise the presenter thread hands it over as soon as it has (A52:
    /// discarding it instead lost 2–5 frames a second to WebRTC's uneven delivery). Everything happens
    /// under the D3D gate, so disposal can't free the textures mid-write.
    /// </summary>
    private unsafe void Write(ReadOnlySpan<byte> data, int width, int height)
    {
        if (data.Length < (long)width * height * 4) return; // never read past the buffer
        if (useMemory)
        {
            WriteToMemory(data, width, height);
            return;
        }
        WatchSurface? announce = null;
        var waiting = false;
        fixed (byte* p = data)
        {
            lock (d3d.Gate)
            {
                if (Volatile.Read(ref disposed) != 0) return;
                d3d.Step = "watching: uploading a picture";
                if (surface is null || staged == 0 || surface.Width != width || surface.Height != height)
                {
                    surface?.Dispose();
                    surface = null;
                    ReleaseStagedLocked();
                    staged = (nint)CreateStaged(width, height);
                    surface = new SharedSurface(d3d.Device, width, height);
                    generation++;
                    announce = new WatchSurface(start.WatchId, surface.Name, width, height, generation, surface.Handle);
                }
                if (pending) Interlocked.Increment(ref framesReplaced);
                d3d.Context->UpdateSubresource((ID3D11Resource*)staged, 0, null, p, (uint)(width * 4), 0);
                pending = true;
                waiting = TryPresentLocked();
            }
        }
        if (announce is not null) send(announce);
        if (waiting) framePending.Set();
    }

    /// <summary>The plugin could not open shared textures (A70): from the next picture on, use shared memory.</summary>
    public void UseFrameMemory()
    {
        if (useMemory) return;
        useMemory = true;
        Log.Info($"Watch {start.WatchId}: the game cannot open shared textures; sending pictures through shared memory.");
    }

    /// <summary>A70: writes the picture into shared memory (called under heldGate, like <see cref="Write"/>).</summary>
    private void WriteToMemory(ReadOnlySpan<byte> data, int width, int height)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        WatchSurface? announce = null;
        if (memory is null || memory.Width != width || memory.Height != height)
        {
            memory?.Dispose();
            memory = FrameMemory.Create(width, height);
            int gen;
            lock (d3d.Gate) gen = ++generation;
            announce = new WatchSurface(start.WatchId, memory.Name, width, height, gen, 0, memory.Name);
        }
        memory.Write(data);
        Interlocked.Increment(ref framesShown);
        if (announce is not null) send(announce);
    }

    /// <summary>
    /// Under d3d.Gate: copies the waiting frame into the shared texture if the game has taken the last one.
    /// True = a frame is still waiting.
    /// </summary>
    private unsafe bool TryPresentLocked()
    {
        if (!pending || surface is null || staged == 0 || Volatile.Read(ref disposed) != 0) return false;
        d3d.Step = "watching: handing a picture to the game";
        if (!surface.TryBeginWrite()) return true; // timeout 0: never waits
        try
        {
            d3d.Context->CopyResource((ID3D11Resource*)surface.Texture, (ID3D11Resource*)staged);
            d3d.Context->Flush();
        }
        finally
        {
            surface.EndWrite();
        }
        pending = false;
        Interlocked.Increment(ref framesShown);
        return false;
    }

    /// <summary>Hands a waiting frame over as soon as the game has taken the previous one (checked every ~1 ms).</summary>
    private void PresentLoop()
    {
        TimerResolution.Begin(); // Sleep(1) is ~15.6 ms otherwise; per-process on Windows 10 2004 and later
        try
        {
            while (Volatile.Read(ref disposed) == 0)
            {
                framePending.WaitOne(250);
                while (Volatile.Read(ref disposed) == 0)
                {
                    bool waiting;
                    lock (d3d.Gate) waiting = TryPresentLocked();
                    if (!waiting) break;
                    Thread.Sleep(1);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Watch {start.WatchId}: handing frames to the game failed", ex);
        }
        finally
        {
            TimerResolution.End();
        }
    }

    private unsafe ID3D11Texture2D* CreateStaged(int width, int height)
    {
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };
        ID3D11Texture2D* texture;
        System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(d3d.Device->CreateTexture2D(&desc, null, &texture));
        return texture;
    }

    private unsafe void ReleaseStagedLocked()
    {
        if (staged != 0) { ((ID3D11Texture2D*)staged)->Release(); staged = 0; }
        pending = false;
    }

    private async Task AudioLoopAsync(Track track, CancellationToken ct)
    {
        try
        {
            using var stream = new AudioStream(track, (uint)AudioLimits.SampleRate, (uint)AudioLimits.Channels);
            var bytes = Array.Empty<byte>();
            await foreach (var frameEvent in stream.WithCancellation(ct))
            {
                FollowOutput();
                if (buffer is not { } b) continue; // no sound device right now
                var samples = frameEvent.Frame.Data;
                if (bytes.Length != samples.Length * 2) bytes = new byte[samples.Length * 2];
                var gain = muted ? 0f : volume;
                var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
                for (var i = 0; i < samples.Length; i++)
                    output[i] = (short)Math.Clamp(samples[i] * gain, short.MinValue, short.MaxValue);
                // Keep the playback buffer short (A63): it only ever grows when audio arrives in a burst, and
                // a full buffer would then keep that delay for good. Above the high mark, skip incoming
                // 10 ms frames until it has drained to the low mark (a brief skip instead of a lasting lag).
                var bufferedMs = b.BufferedDuration.TotalMilliseconds;
                Interlocked.Add(ref audioBufferedSumMs, (long)bufferedMs);
                Interlocked.Increment(ref audioBufferedSamples);
                InterlockedMax(ref audioBufferedMaxMs, (long)bufferedMs);
                if (bufferedMs > AudioHighWaterMs) trimmingAudio = true;
                else if (bufferedMs <= AudioLowWaterMs) trimmingAudio = false;
                if (trimmingAudio)
                {
                    Interlocked.Increment(ref audioFramesSkipped);
                    continue;
                }
                b.AddSamples(bytes, 0, bytes.Length);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"Watch {start.WatchId}: audio failed", ex);
            lock (gate) detail = "Sound stopped: " + ex.Message;
            Report();
        }
    }

    private const string NoOutput = "No sound: Windows has no working sound output. It starts by itself when there is one.";
    private const string UnknownDevice = "default";
    private readonly OutputFollower follower = new(); // audio loop only
    private long outputCheckedMs = long.MinValue / 2;
    private string? outputProblem;

    /// <summary>
    /// A141: plays on Windows' default output and follows it. Unplugging a headset used to end the sound for good, and a newly
    /// chosen device was ignored. Called for every 10 ms of sound; looks once a second.
    /// </summary>
    private void FollowOutput()
    {
        var now = Environment.TickCount64;
        if (now - outputCheckedMs < 1000) return;
        outputCheckedMs = now;

        var playing = player is { PlaybackState: PlaybackState.Playing };
        MMDevice? device = null;
        string? id;
        try
        {
            using var devices = new MMDeviceEnumerator();
            id = devices.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Console, out device) ? device!.ID : null;
        }
        catch (Exception)
        {
            if (playing) return; // A160: it works; don't reopen it over one failed question
            id = UnknownDevice; // Windows (or Wine) cannot say: leave the choice to the player
        }

        if (!follower.ShouldOpen(playing, id, now))
        {
            device?.Dispose();
            if (!playing && id is null) OutputProblem("there is no output device");
            return;
        }
        WasapiPlayer? opened = null;
        try
        {
            var fresh = new BufferedWaveProvider(new WaveFormat(AudioLimits.SampleRate, 16, AudioLimits.Channels), TimeSpan.FromSeconds(1))
            {
                DiscardOnBufferOverflow = true,
            };
            var builder = new WasapiPlayerBuilder().WithSharedMode().WithLatency(60);
            if (device is not null) builder = builder.WithDevice(device);
            opened = builder.Build();
            opened.Init(fresh);
            opened.Play();
            WasapiPlayer? old;
            lock (gate)
            {
                if (Volatile.Read(ref disposed) != 0) { opened.Dispose(); return; }
                old = player;
                (player, buffer) = (opened, fresh);
                if (detail == NoOutput) detail = null;
            }
            follower.Opened(id!);
            outputProblem = null;
            if (old is not null)
            {
                Log.Info($"Watch {start.WatchId}: the sound moved to another output device.");
                CloseInBackground(old); // closing one that is gone can take a while
                Report();
            }
        }
        catch (Exception ex)
        {
            if (opened is not null) CloseInBackground(opened);
            if (!playing) OutputProblem(ex.Message);
        }
    }

    private static void CloseInBackground(WasapiPlayer old) => _ = Task.Run(() =>
    {
        try { old.Dispose(); } catch (Exception ex) { Log.Warn("Closing a sound output failed: " + ex.Message); }
    });

    private void OutputProblem(string why)
    {
        if (outputProblem == why) return;
        outputProblem = why;
        Log.Warn($"Watch {start.WatchId}: no sound output ({why}); trying again.");
        lock (gate) detail = NoOutput;
        Report();
    }

    private async Task StatusLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var clock = Stopwatch.StartNew();
        long last = 0;
        var tick = 0;
        long lastReceived = 0, lastReplaced = 0, lastShownLogged = 0;
        var logClock = Stopwatch.StartNew();
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                var shown = Interlocked.Read(ref framesShown);
                Report((shown - last) / clock.Elapsed.TotalSeconds);
                last = shown;
                clock.Restart();
                await UpdateLipSyncAsync();
                if (++tick % 5 != 0) continue;

                // Every 5 s: where frames go between the network and the game (see LogDecoderStatsAsync).
                var seconds = logClock.Elapsed.TotalSeconds;
                logClock.Restart();
                var received = Interlocked.Read(ref framesReceived);
                var replaced = Interlocked.Read(ref framesReplaced);
                var frames = Math.Max(1, received - lastReceived);
                var ms = 1000.0 / Stopwatch.Frequency;
                var handling = $"; per frame {Interlocked.Exchange(ref handleTicks, 0) * ms / frames:0.00} ms handling (max {Interlocked.Exchange(ref handleMaxTicks, 0) * ms:0.0}), "
                    + $"longest gap between frames {Interlocked.Exchange(ref gapMaxTicks, 0) * ms:0} ms";
                var line = $"received {(received - lastReceived) / seconds:0.0} FPS from LiveKit, handed to the game {(shown - lastShownLogged) / seconds:0.0} FPS, "
                    + $"replaced {(replaced - lastReplaced) / seconds:0.0} FPS (a newer frame arrived before the game took the waiting one)";
                (lastReceived, lastReplaced, lastShownLogged) = (received, replaced, shown);
                await LogDecoderStatsAsync(line + handling);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static void InterlockedMax(ref long target, long value)
    {
        var current = Interlocked.Read(ref target);
        while (value > current)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current) return;
            current = seen;
        }
    }

    private async Task LogDecoderStatsAsync(string handOff)
    {
        var track = videoTrack;
        var decoder = "no video track";
        if (track is not null)
        {
            try
            {
                var stats = await track.GetStatsAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(2), stop.Token);
                foreach (var s in stats)
                {
                    if (s.StatsCase != LiveKit.Proto.RtcStats.StatsOneofCase.InboundRtp) continue;
                    var i = s.InboundRtp.Inbound;
                    var jitterMs = i.JitterBufferEmittedCount > 0 ? i.JitterBufferDelay * 1000 / i.JitterBufferEmittedCount : 0;
                    decoder = $"decoded {i.FramesPerSecond:0.0} FPS at {i.FrameWidth}x{i.FrameHeight} by {i.DecoderImplementation}, "
                        + $"{i.FramesDropped} dropped, {i.FreezeCount} freezes ({i.TotalFreezeDuration:0.0} s) in total, jitter buffer {jitterMs:0} ms";
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch (Exception ex) { decoder = "stats unavailable: " + ex.Message; }
        }
        Log.Info($"Watch {start.WatchId} stats: {decoder}; {handOff}; {await AudioStatsAsync()}; {lipSyncSummary}");
    }

    /// <summary>Where the sound waits at this end (A63): WebRTC's jitter buffer, then our playback buffer.</summary>
    private async Task<string> AudioStatsAsync()
    {
        var samples = Interlocked.Exchange(ref audioBufferedSamples, 0);
        var sum = Interlocked.Exchange(ref audioBufferedSumMs, 0);
        var max = Interlocked.Exchange(ref audioBufferedMaxMs, 0);
        var skipped = Interlocked.Exchange(ref audioFramesSkipped, 0);
        var playback = $"playback buffer {(samples > 0 ? sum / samples : 0)} ms avg, {max} ms max, {skipped} frames skipped to keep it short";
        var track = audioTrack;
        if (track is null) return "no audio track";
        try
        {
            var stats = await track.GetStatsAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(2), stop.Token);
            foreach (var s in stats)
            {
                if (s.StatsCase != LiveKit.Proto.RtcStats.StatsOneofCase.InboundRtp) continue;
                var i = s.InboundRtp.Inbound;
                var jitterMs = i.JitterBufferEmittedCount > 0 ? i.JitterBufferDelay * 1000 / i.JitterBufferEmittedCount : 0;
                // A108: received audio rate and the share the decoder had to make up, since the last stats.
                var now = Stopwatch.GetTimestamp();
                var (bytes, concealed, total) = (i.BytesReceived, i.ConcealedSamples, i.TotalSamplesReceived);
                if (lastAudioStatsTicks > 0 && bytes >= lastAudioBytes && total >= lastAudioTotal && concealed >= lastAudioConcealed)
                {
                    var seconds = (now - lastAudioStatsTicks) / (double)Stopwatch.Frequency;
                    if (seconds > 0) audioKbps = (int)Math.Clamp((bytes - lastAudioBytes) * 8 / 1000.0 / seconds, 0, 10_000);
                    var dt = total - lastAudioTotal;
                    audioConcealedPercent = dt > 0 ? Math.Clamp((concealed - lastAudioConcealed) * 100.0 / dt, 0, 100) : 0;
                }
                (lastAudioStatsTicks, lastAudioBytes, lastAudioConcealed, lastAudioTotal) = (now, bytes, concealed, total);
                return $"audio jitter buffer {jitterMs:0} ms (average since joining), {audioKbps} kbps, {audioConcealedPercent:0.0}% concealed; {playback}";
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception ex) { return "audio stats unavailable: " + ex.Message + "; " + playback; }
        return "no audio stats; " + playback;
    }

    private void SetState(LiveState newState, string? newDetail)
    {
        lock (gate)
        {
            if (state == LiveState.Failed || Volatile.Read(ref disposed) != 0) return;
            state = newState;
            detail = newDetail;
        }
        Report();
    }

    private double lastFps;
    private volatile int audioKbps;
    private double audioConcealedPercent;
    private long lastAudioStatsTicks;
    private ulong lastAudioBytes, lastAudioConcealed, lastAudioTotal;

    /// <summary>A80: who else is watching (and this viewer), by the names they chose; the broadcaster is shown separately.</summary>
    private List<string> RoomNames()
    {
        try
        {
            if (!room.IsConnected) return [];
            static string Clean(string? n) => n?.Trim() is { } t && LiveText.IsDisplayName(t) ? t : "Guest";
            var names = room.RemoteParticipants.Values.Where(p => p.Identity != broadcasterIdentity).Select(p => Clean(p.Name)).ToList();
            names.Add(Clean(room.LocalParticipant?.Name));
            return names.Order(StringComparer.CurrentCultureIgnoreCase).Take(LiveLimits.MaxListedViewers).ToList();
        }
        catch (Exception) { return []; }
    }

    private void Report(double? fps = null)
    {
        if (Volatile.Read(ref disposed) != 0) return; // the final "Off" is sent by DisposeAsync
        var names = RoomNames();
        WatchStatus status;
        lock (gate)
        {
            if (fps is { } f) lastFps = double.IsFinite(f) ? Math.Max(0, f) : 0;
            status = new WatchStatus(start.WatchId, state, LiveText.ShortDetail(detail), broadcaster, lastFps, audioTrackSid is not null, names,
                HasVideo: videoTrackSid is not null, AudioKbps: audioKbps, AudioConcealedPercent: audioConcealedPercent);
        }
        send(status);
    }

    /// <summary>Names come from other people: keep them short and printable.</summary>
    private static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var printable = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return printable.Length == 0 ? null : printable.Length > LiveLimits.MaxNameLength ? printable[..LiveLimits.MaxNameLength] : printable;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stop.CancelAsync();
        if (statusWorker is not null)
        {
            try { await statusWorker.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }
        if (await RoomExit.LeaveAsync(room, connecting, $"Watch {start.WatchId}")) room.Dispose();
        lock (gate)
        {
            player?.Dispose();
            player = null;
        }
        framePending.Set();
        presenter?.Join(TimeSpan.FromSeconds(1));
        heldSignal.Set();
        releaser?.Join(TimeSpan.FromSeconds(1));
        FlushHeld();
        lock (heldGate)
        {
            memory?.Dispose();
            memory = null;
        }
        if (releaser is null || !releaser.IsAlive) heldSignal.Dispose();
        lock (d3d.Gate)
        {
            surface?.Dispose();
            surface = null;
            ReleaseStagedLocked();
        }
        if (presenter is null || !presenter.IsAlive) framePending.Dispose();
        stop.Dispose();
        send(new WatchStatus(start.WatchId, LiveState.Off, null, null, 0, false));
        Log.Info($"Watch {start.WatchId}: left.");
    }
}
