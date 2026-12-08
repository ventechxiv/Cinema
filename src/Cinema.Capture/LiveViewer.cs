using System.Diagnostics;
using Cinema.Shared.Audio;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using LiveKit.Proto;
using LiveKit.Rtc;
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
    private static readonly TimeSpan MaxAudioBuffer = TimeSpan.FromMilliseconds(250);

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
    private long framesBusy;      // skipped because the game had not taken the previous frame yet
    private volatile Track? videoTrack;
    private volatile float volume;
    private volatile bool muted;
    private WasapiPlayer? player;
    private BufferedWaveProvider? buffer;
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
        room.ParticipantDisconnected += (_, p) => { if (p.Identity == broadcasterIdentity) ClearBroadcaster("The broadcaster left."); };
        room.Reconnecting += (_, _) => SetState(LiveState.Reconnecting, "Connection lost; reconnecting…");
        room.Reconnected += (_, _) => SetState(LiveState.Live, null);
        room.Disconnected += (_, reason) => SetState(LiveState.Failed, $"Disconnected from the server ({reason}).");
        Report();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await room.ConnectAsync(start.ServerUrl, start.AccessToken, new RoomOptions { AutoSubscribe = true }, timeout.Token);
            SetState(LiveState.Live, "Waiting for a broadcast…");
            statusWorker = Task.Run(StatusLoopAsync);
            Log.Info($"Watch {start.WatchId}: joined.");
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? "The server did not answer within 15 seconds." : ex.Message;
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
                audioTrackSid = track.Sid;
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
            }
            else if (track.Sid == audioTrackSid)
            {
                audioCts?.Cancel();
                audioTrackSid = null;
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
            videoTrack = null;
            broadcasterIdentity = null;
            broadcaster = null;
            detail = message;
        }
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
                if (frame.Type != VideoBufferType.Bgra) frame = frame.Convert(VideoBufferType.Bgra, false);
                Interlocked.Increment(ref framesReceived);
                if (Write(frame)) Interlocked.Increment(ref framesShown);
                else Interlocked.Increment(ref framesBusy);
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
    /// Copies one frame into the shared texture. Skipped (false) when the plugin hasn't taken the
    /// previous one. Everything happens under the D3D gate, so disposal can't free the surface mid-write.
    /// </summary>
    private unsafe bool Write(LiveKit.Rtc.VideoFrame frame)
    {
        var data = frame.Data;
        if (data.Length < (long)frame.Width * frame.Height * 4) return false; // never read past the buffer
        WatchSurface? announce = null;
        var written = false;
        fixed (byte* p = data)
        {
            lock (d3d.Gate)
            {
                if (Volatile.Read(ref disposed) != 0) return false;
                if (surface is null || surface.Width != frame.Width || surface.Height != frame.Height)
                {
                    surface?.Dispose();
                    surface = new SharedSurface(d3d.Device, frame.Width, frame.Height);
                    generation++;
                    announce = new WatchSurface(start.WatchId, surface.Name, frame.Width, frame.Height, generation);
                }
                if (surface.TryBeginWrite()) // timeout 0: never waits
                {
                    try
                    {
                        d3d.Context->UpdateSubresource((ID3D11Resource*)surface.Texture, 0, null, p, (uint)(frame.Width * 4), 0);
                        d3d.Context->Flush();
                        written = true;
                    }
                    finally
                    {
                        surface.EndWrite();
                    }
                }
            }
        }
        if (announce is not null) send(announce);
        return written;
    }

    private async Task AudioLoopAsync(Track track, CancellationToken ct)
    {
        try
        {
            EnsurePlayer();
            using var stream = new AudioStream(track, (uint)AudioLimits.SampleRate, (uint)AudioLimits.Channels);
            var bytes = Array.Empty<byte>();
            await foreach (var frameEvent in stream.WithCancellation(ct))
            {
                var samples = frameEvent.Frame.Data;
                if (bytes.Length != samples.Length * 2) bytes = new byte[samples.Length * 2];
                var gain = muted ? 0f : volume;
                var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
                for (var i = 0; i < samples.Length; i++)
                    output[i] = (short)Math.Clamp(samples[i] * gain, short.MinValue, short.MaxValue);
                var b = buffer!;
                if (b.BufferedDuration > MaxAudioBuffer) b.ClearBuffer(); // never let delay build up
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

    private void EnsurePlayer()
    {
        lock (gate)
        {
            if (player is not null) return;
            buffer = new BufferedWaveProvider(new WaveFormat(AudioLimits.SampleRate, 16, AudioLimits.Channels), TimeSpan.FromSeconds(1))
            {
                DiscardOnBufferOverflow = true,
            };
            player = new WasapiPlayerBuilder().WithSharedMode().WithLatency(60).Build();
            player.Init(buffer);
            player.Play();
        }
    }

    private async Task StatusLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var clock = Stopwatch.StartNew();
        long last = 0;
        var tick = 0;
        long lastReceived = 0, lastBusy = 0, lastShownLogged = 0;
        var logClock = Stopwatch.StartNew();
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                var shown = Interlocked.Read(ref framesShown);
                Report((shown - last) / clock.Elapsed.TotalSeconds);
                last = shown;
                clock.Restart();
                if (++tick % 5 != 0) continue;

                // Every 5 s: where frames go between the network and the game (see LogDecoderStatsAsync).
                var seconds = logClock.Elapsed.TotalSeconds;
                logClock.Restart();
                var received = Interlocked.Read(ref framesReceived);
                var busy = Interlocked.Read(ref framesBusy);
                var line = $"received {(received - lastReceived) / seconds:0.0} FPS from LiveKit, handed to the game {(shown - lastShownLogged) / seconds:0.0} FPS, "
                    + $"skipped {(busy - lastBusy) / seconds:0.0} FPS (game had not taken the previous frame)";
                (lastReceived, lastBusy, lastShownLogged) = (received, busy, shown);
                await LogDecoderStatsAsync(line);
            }
        }
        catch (OperationCanceledException) { }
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
        Log.Info($"Watch {start.WatchId} stats: {decoder}; {handOff}");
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

    private void Report(double fps = 0)
    {
        if (Volatile.Read(ref disposed) != 0) return; // the final "Off" is sent by DisposeAsync
        WatchStatus status;
        lock (gate)
            status = new WatchStatus(start.WatchId, state, LiveText.ShortDetail(detail), broadcaster, double.IsFinite(fps) ? Math.Max(0, fps) : 0, audioTrackSid is not null);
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
        try { await room.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { Log.Warn($"Leaving the room did not finish cleanly: {ex.Message}"); }
        room.Dispose();
        lock (gate)
        {
            player?.Dispose();
            player = null;
        }
        lock (d3d.Gate)
        {
            surface?.Dispose();
            surface = null;
        }
        stop.Dispose();
        send(new WatchStatus(start.WatchId, LiveState.Off, null, null, 0, false));
        Log.Info($"Watch {start.WatchId}: left.");
    }
}
