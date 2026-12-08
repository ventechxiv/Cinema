using System.Diagnostics;
using System.Threading.Channels;
using Cinema.Shared.Audio;
using Cinema.Shared.Broadcast;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using LiveKit.Proto;
using LiveKit.Rtc;
using TerraFX.Interop.DirectX;
using TrackPublishOptions = LiveKit.Rtc.TrackPublishOptions;
using VideoEncodingOptions = LiveKit.Rtc.VideoEncodingOptions;
using RoomOptions = LiveKit.Rtc.RoomOptions;
using LkVideoFrame = LiveKit.Rtc.VideoFrame;
using LkAudioFrame = LiveKit.Rtc.AudioFrame;

namespace Cinema.Capture;

/// <summary>
/// Publishes the running capture to a LiveKit room. Video: each accepted capture frame is cropped
/// to the broadcast region and scaled on the GPU (<see cref="GpuScaler"/>), read back, and handed to
/// LiveKit, which encodes it (software in this milestone). Audio: the Phase 2 mix, as 10 ms frames.
/// The broadcast crop is independent of the local preview's crop, so the region editor never shows
/// viewers the uncropped source. Nothing reconnects on its own after a failure.
/// </summary>
internal sealed class LiveBroadcaster : IAsyncDisposable
{
    private const string VideoTrackName = "cinema-screen";
    private const string AudioTrackName = "cinema-audio";

    private readonly D3DContext d3d;
    private readonly StartLive start;
    private readonly Action<LiveStatus> report;
    private readonly Room room = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<PendingFrame> frames = Channel.CreateBounded<PendingFrame>(
        new BoundedChannelOptions(GpuScaler.RingSize - 1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly Channel<float[]> audioFrames = Channel.CreateBounded<float[]>(
        new BoundedChannelOptions(20) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly object stateGate = new();

    private GpuScaler? scaler;           // used under d3d.Gate
    private int nextSlot;
    private long lastFrameTicks;
    private volatile CaptureRegion? region;
    private (int W, int H) published;     // size of the current video track (worker)
    private VideoSource? video;
    private LocalVideoTrack? videoTrack;
    private string? videoTrackSid;
    private AudioSource? audio;
    private LocalAudioTrack? audioTrack;
    private LiveState state = LiveState.Connecting;
    private string? detail;
    private long framesSent;
    private long framesDropped;
    private Task? videoWorker;
    private Task? audioWorker;
    private Task? statusWorker;
    private int disposed;

    private readonly record struct PendingFrame(int Slot, int Width, int Height, long TimestampUs);

    public LiveBroadcaster(D3DContext d3d, StartLive start, Action<LiveStatus> report)
    {
        this.d3d = d3d;
        this.start = start;
        this.report = report;
        region = start.Region;
    }

    public int LiveId => start.LiveId;
    public int CaptureSessionId => start.CaptureSessionId;

    public async Task StartAsync()
    {
        room.Reconnecting += (_, _) => SetState(LiveState.Reconnecting, "Connection lost; reconnecting…");
        room.Reconnected += (_, _) => SetState(LiveState.Live, null);
        room.Disconnected += (_, reason) => SetState(LiveState.Failed, $"Disconnected from the server ({reason}).");
        room.ParticipantConnected += (_, _) => ReportNow();
        room.ParticipantDisconnected += (_, _) => ReportNow();
        ReportNow();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await room.ConnectAsync(start.ServerUrl, start.AccessToken, new RoomOptions { AutoSubscribe = false }, timeout.Token);

            if (start.Audio)
            {
                audio = new AudioSource(AudioLimits.SampleRate, AudioLimits.Channels, 200);
                audioTrack = audio.CreateTrack(AudioTrackName);
                await room.LocalParticipant!.PublishTrackAsync(audioTrack,
                    new TrackPublishOptions { Source = TrackSource.SourceScreenshareAudio }, stop.Token);
                audioWorker = Task.Run(AudioLoopAsync);
            }
            videoWorker = Task.Run(VideoLoopAsync);
            statusWorker = Task.Run(StatusLoopAsync);
            SetState(LiveState.Live, null);
            Log.Info($"Live {start.LiveId}: connected and publishing.");
        }
        catch (Exception ex) when (!stop.IsCancellationRequested || ex is OperationCanceledException)
        {
            var message = ex is OperationCanceledException ? "The server did not answer within 15 seconds." : ex.Message;
            Log.Error($"Live {start.LiveId}: could not go live", ex);
            SetState(LiveState.Failed, "Could not connect: " + message);
        }
    }

    public void UpdateRegion(CaptureRegion? newRegion) => region = newRegion;

    /// <summary>
    /// Called by the capture session for every accepted frame, with its full-frame copy. Runs on the
    /// capture thread; does the GPU work and queues the readback for the worker.
    /// </summary>
    public unsafe void OnFrame(ID3D11ShaderResourceView* source, int width, int height)
    {
        if (Volatile.Read(ref disposed) != 0 || state != LiveState.Live) return;

        var now = Stopwatch.GetTimestamp();
        var interval = Stopwatch.Frequency / Math.Max(1, start.Video.Fps);
        if (lastFrameTicks != 0 && now - lastFrameTicks < interval * 9 / 10) return; // allow 10 % jitter
        var crop = region is { } r ? r.ClampTo(width, height) : new CaptureRegion(0, 0, width, height);
        if (crop is null) return;

        var preset = new QualityPreset("live", "", start.Video.MaxWidth, start.Video.MaxHeight, start.Video.Fps, start.Video.BitrateKbps);
        var (outW, outH) = QualityPresets.FitWithin(preset, crop.Width, crop.Height);

        var slot = nextSlot;
        try
        {
            lock (d3d.Gate)
            {
                if (Volatile.Read(ref disposed) != 0) return; // DisposeAsync already released the scaler
                scaler ??= new GpuScaler(d3d);
                scaler.Scale(source, width, height, crop.X, crop.Y, crop.Width, crop.Height, outW, outH, slot);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Live {start.LiveId}: scaling failed", ex);
            SetState(LiveState.Failed, "The picture could not be prepared for streaming: " + ex.Message);
            return;
        }
        if (frames.Writer.TryWrite(new PendingFrame(slot, outW, outH, now * 1_000_000 / Stopwatch.Frequency)))
        {
            nextSlot = (slot + 1) % GpuScaler.RingSize;
            lastFrameTicks = now;
        }
        else
        {
            Interlocked.Increment(ref framesDropped);
        }
    }

    /// <summary>Called by the audio mixer every 10 ms with the mixed frame (interleaved stereo float).</summary>
    public void OnAudio(float[] mix)
    {
        if (audio is null || state != LiveState.Live) return;
        audioFrames.Writer.TryWrite((float[])mix.Clone());
    }

    private async Task VideoLoopAsync()
    {
        try
        {
            await foreach (var pending in frames.Reader.ReadAllAsync(stop.Token))
            {
                if ((pending.Width, pending.Height) != published)
                    await RepublishVideoAsync(pending.Width, pending.Height);
                var frame = LkVideoFrame.Create(pending.Width, pending.Height, VideoBufferType.Bgra);
                if (!await ReadBackAsync(pending, frame)) continue;
                video!.CaptureFrame(frame, pending.TimestampUs, VideoRotation._0);
                Interlocked.Increment(ref framesSent);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"Live {start.LiveId}: video publishing failed", ex);
            SetState(LiveState.Failed, "Video publishing failed: " + ex.Message);
        }
    }

    /// <summary>Waits for the GPU (polling, never blocking the capture thread) and copies the rows out.</summary>
    private async Task<bool> ReadBackAsync(PendingFrame pending, LkVideoFrame frame)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var result = TryCopy(pending, frame);
            if (result is not null) return result.Value;
            await Task.Delay(1, stop.Token);
        }
        Interlocked.Increment(ref framesDropped);
        return false;
    }

    /// <summary>True = copied, false = give up (resized meanwhile), null = GPU not finished yet.</summary>
    private unsafe bool? TryCopy(PendingFrame pending, LkVideoFrame frame)
    {
        lock (d3d.Gate)
        {
            if (scaler is null || scaler.Width != pending.Width || scaler.Height != pending.Height) return false;
            if (!scaler.TryMap(pending.Slot, out var data, out var pitch)) return null;
            try
            {
                var dest = frame.DataMutable;
                var rowBytes = pending.Width * 4;
                for (var y = 0; y < pending.Height; y++)
                    new ReadOnlySpan<byte>(data + (long)y * pitch, rowBytes).CopyTo(dest.Slice(y * rowBytes, rowBytes));
            }
            finally
            {
                scaler.Unmap(pending.Slot);
            }
            return true;
        }
    }

    /// <summary>The picture size changed (new crop or source size): publish a new video track at the new size.</summary>
    private async Task RepublishVideoAsync(int width, int height)
    {
        if (videoTrackSid is not null)
        {
            try { await room.LocalParticipant!.UnpublishTrackAsync(videoTrackSid, stop.Token); }
            catch (Exception ex) { Log.Warn($"Unpublishing the old video track failed: {ex.Message}"); }
        }
        videoTrack?.Dispose();
        video?.Dispose();
        video = new VideoSource(width, height, isScreencast: true);
        videoTrack = video.CreateTrack(VideoTrackName);
        var publication = await room.LocalParticipant!.PublishTrackAsync(videoTrack, new TrackPublishOptions
        {
            Source = TrackSource.SourceScreenshare,
            // H.264: LiveKit's OpenH264 encodes screen content ~6x faster than its VP8 here (measured,
            // AUDIT A45); asking for NVENC still gave OpenH264 (GPU encoder idle). One layer only:
            // the server forwards it to every viewer, a second low-resolution layer only costs CPU.
            VideoCodec = VideoCodec.H264,
            VideoEncoder = VideoEncoderBackend.EncoderBackendAuto,
            Simulcast = false,
            VideoEncoding = new VideoEncodingOptions
            {
                MaxBitrate = (uint)start.Video.BitrateKbps * 1000,
                MaxFramerate = (uint)start.Video.Fps,
            },
        }, stop.Token);
        videoTrackSid = publication.Sid;
        published = (width, height);
        Log.Info($"Live {start.LiveId}: publishing video at {width}×{height}.");
        ReportNow();
    }

    private async Task AudioLoopAsync()
    {
        try
        {
            await foreach (var mix in audioFrames.Reader.ReadAllAsync(stop.Token))
            {
                var samplesPerChannel = mix.Length / AudioLimits.Channels;
                var frame = LkAudioFrame.Create(AudioLimits.SampleRate, AudioLimits.Channels, samplesPerChannel);
                var dest = frame.DataMutable;
                for (var i = 0; i < mix.Length; i++)
                    dest[i] = (short)Math.Clamp(MathF.Round(mix[i] * 32767f), short.MinValue, short.MaxValue);
                await audio!.CaptureFrameAsync(frame, stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"Live {start.LiveId}: audio publishing failed", ex);
            SetState(LiveState.Failed, "Audio publishing failed: " + ex.Message);
        }
    }

    private async Task StatusLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        long lastSent = 0, lastDropped = 0;
        var clock = Stopwatch.StartNew();
        var tick = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                var sent = Interlocked.Read(ref framesSent);
                var seconds = clock.Elapsed.TotalSeconds;
                var fps = (sent - lastSent) / seconds;
                lastSent = sent;
                clock.Restart();
                ReportNow(fps);
                if (++tick % 5 == 0)
                {
                    var dropped = Interlocked.Read(ref framesDropped);
                    await LogEncoderStatsAsync(fps, dropped - lastDropped);
                    lastDropped = dropped;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Every 5 s, WebRTC's own view of the video track (what was actually encoded, and what limited it),
    /// so a low frame rate on the viewer can be traced to its cause from the log.
    /// </summary>
    private async Task LogEncoderStatsAsync(double handedFps, long dropped)
    {
        var track = videoTrack;
        if (track is null) return;
        try
        {
            var stats = await track.GetStatsAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(2), stop.Token);
            foreach (var s in stats)
            {
                if (s.StatsCase != LiveKit.Proto.RtcStats.StatsOneofCase.OutboundRtp) continue;
                var o = s.OutboundRtp.Outbound;
                var encodeMs = o.FramesEncoded > 0 ? o.TotalEncodeTime * 1000 / o.FramesEncoded : 0;
                Log.Info($"Live {start.LiveId} stats: handed to encoder {handedFps:0.0} FPS (readback drops {dropped}/5 s); "
                    + $"encoded {o.FramesPerSecond:0.0} FPS at {o.FrameWidth}x{o.FrameHeight} by {o.EncoderImplementation}, "
                    + $"{encodeMs:0.0} ms/frame, limited by {o.QualityLimitationReason}, {o.TargetBitrate / 1000:0} kbps target");
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Warn($"Live {start.LiveId}: stats unavailable ({ex.Message})"); }
    }

    private void SetState(LiveState newState, string? newDetail)
    {
        lock (stateGate)
        {
            if (state == LiveState.Failed || Volatile.Read(ref disposed) != 0) return; // terminal
            state = newState;
            detail = newDetail;
        }
        ReportNow();
    }

    private void ReportNow(double fps = 0)
    {
        if (Volatile.Read(ref disposed) != 0) return; // the final "Off" is sent by DisposeAsync
        LiveState s;
        string? d;
        lock (stateGate) (s, d) = (state, detail);
        int viewers;
        try { viewers = room.IsConnected ? room.RemoteParticipants.Count : 0; }
        catch (Exception) { viewers = 0; }
        report(new LiveStatus(start.LiveId, s, LiveText.ShortDetail(d), Math.Clamp(viewers, 0, LiveLimits.MaxViewers),
            double.IsFinite(fps) ? Math.Max(0, fps) : 0, published.W, published.H));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stop.CancelAsync();
        frames.Writer.TryComplete();
        audioFrames.Writer.TryComplete();
        foreach (var worker in new[] { videoWorker, audioWorker, statusWorker })
        {
            if (worker is null) continue;
            try { await worker.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }
        try { await room.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { Log.Warn($"Leaving the room did not finish cleanly: {ex.Message}"); }
        videoTrack?.Dispose();
        video?.Dispose();
        audioTrack?.Dispose();
        audio?.Dispose();
        room.Dispose();
        lock (d3d.Gate) scaler?.Dispose();
        scaler = null;
        stop.Dispose();
        report(new LiveStatus(start.LiveId, LiveState.Off, null, 0, 0, 0, 0));
        Log.Info($"Live {start.LiveId}: stopped.");
    }
}
