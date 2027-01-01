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
/// to the broadcast region and scaled on the GPU (<see cref="GpuScaler"/>). With a hardware encoder
/// (<see cref="HardwareH264Encoder"/>) the picture stays on the GPU and LiveKit receives H.264; otherwise
/// (no encoder, switched off, or it failed) it is read back and LiveKit encodes it in software.
/// Audio: the Phase 2 mix, as 10 ms frames.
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
    private readonly GuestBans bans; // A167
    private readonly Room room = new();
    private readonly CancellationTokenSource stop = new();
    // Wait, not DropWrite (A139): only then does TryWrite say false when full, so that the picture's encoder texture is given
    // back and the picture is not taken for sent. Nothing ever waits: only TryWrite is used.
    private readonly Channel<PendingFrame> frames = Channel.CreateBounded<PendingFrame>(
        new BoundedChannelOptions(GpuScaler.RingSize - 1) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    // Audio waits in two queues before the network: this one and LiveKit's AudioSource. Each only drops
    // when full, so a hiccup that fills them leaves that delay in place for good (A63: ~1 s of sound lag).
    // With a picture both are small (60 ms + 100 ms); sound only has room to ride out a busy PC (A131).
    private readonly AudioSendLimits audioLimits;
    private readonly AudioSendBuffer audioFrames;
    private BroadcastPriority? priority;
    private readonly object stateGate = new();

    private GpuScaler? scaler;           // used under d3d.Gate
    private readonly StableOutputSize outputSize = new(); // A87, capture thread only
    private int nextSlot;
    private readonly FramePacer pacer = new(Stopwatch.Frequency); // capture thread only
    private long framesPaced;      // left out to keep the average at the broadcast FPS (normal for a faster source)
    private volatile CaptureRegion? region;
    private (int W, int H) published;     // size of the current video track (worker)
    private VideoSource? video;
    private LocalVideoTrack? videoTrack;
    private volatile string? videoTrackSid; // updated when the SDK republishes after a full reconnect
    private AudioSource? audio;
    private LocalAudioTrack? audioTrack;
    private LiveState state = LiveState.Connecting;
    private string? detail;
    private long framesSent;
    private long framesDropped;
    private Task? connecting; // A142
    private Task? videoWorker;
    private Task? audioWorker;
    private Task? statusWorker;
    private int disposed;

    private HardwareH264Encoder? encoder;  // swapped under d3d.Gate (OnFrame converts with it under the gate)
    private EncodedVideoSource? encodedVideo;
    private volatile bool hardwareUnavailable; // failed or not present: software for the rest of this broadcast
    private bool publishedHardware;            // worker
    private volatile string encoderName = "";
    private long framesEncoded;

    /// <summary>
    /// Software: <see cref="Slot"/> is a scaler staging slot. Hardware: an NV12 slot of <see cref="Encoder"/>,
    /// or -1 when no encoder of this size exists yet (asks the worker to create one; the frame is skipped).
    /// </summary>
    private readonly record struct PendingFrame(int Slot, int Width, int Height, long TimestampUs, bool Hardware, HardwareH264Encoder? Encoder);

    public LiveBroadcaster(D3DContext d3d, StartLive start, Action<LiveStatus> report, GuestBans bans)
    {
        this.bans = bans;
        this.d3d = d3d;
        this.start = start;
        this.report = report;
        region = start.Region;
        audioLimits = AudioSendLimits.For(AudioOnly);
        audioFrames = new AudioSendBuffer(audioLimits.QueueFrames);
    }

    public int LiveId => start.LiveId;
    public int MediaSessionId => start.MediaSessionId;
    public LiveMode Mode => start.Mode;
    private bool AudioOnly => start.Mode == LiveMode.AudioOnly;
    private volatile int audioKbps;
    private ulong lastAudioBytes;
    private long lastAudioStatsTicks;

    public async Task StartAsync()
    {
        room.Reconnecting += (_, _) => SetState(LiveState.Reconnecting, "Connection lost; reconnecting…");
        room.Reconnected += (_, _) => SetState(LiveState.Live, null);
        // After a full reconnect the SDK publishes our tracks again under new ids; keep ours current, or
        // a later crop change would fail to unpublish the old track and viewers would stay on it (A47).
        room.LocalTrackRepublished += (_, e) =>
        {
            if (e.PreviousSid == videoTrackSid) videoTrackSid = e.Publication.Sid;
            Log.Info($"Live {start.LiveId}: the server has our {e.Publication.Kind} track again after reconnecting.");
        };
        room.Disconnected += (_, reason) => SetState(LiveState.Failed, $"Disconnected from the server ({reason}).");
        room.ParticipantConnected += (_, _) => { ReportNow(); RemoveBanned(); };
        room.ParticipantDisconnected += (_, _) => ReportNow();
        ReportNow();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            connecting = room.ConnectAsync(start.ServerUrl, start.AccessToken, new RoomOptions { AutoSubscribe = false }, CancellationToken.None);
            await connecting.WaitAsync(timeout.Token);
            if (Volatile.Read(ref disposed) != 0) return;

            if (start.Audio)
            {
                audio = new AudioSource(AudioLimits.SampleRate, AudioLimits.Channels, audioLimits.SourceQueueMs);
                audioTrack = audio.CreateTrack(AudioTrackName);
                // A108: audio-only (Radio) uses its preset with DTX off, and RED unless the player saves upload (A121). A114: video broadcasts send their sound
                // at up to 96 kbps with DTX off (quiet passages are no longer thinned out) and RED on (covers single lost packets).
                var options = AudioOnly
                    ? new TrackPublishOptions
                    {
                        Source = TrackSource.SourceScreenshareAudio,
                        AudioEncoding = new LiveKit.Rtc.AudioEncodingOptions { MaxBitrate = (uint)start.AudioBitrateKbps * 1000 },
                        Dtx = RadioAudio.Dtx,
                        Red = start.AudioRed,
                    }
                    : new TrackPublishOptions
                    {
                        Source = TrackSource.SourceScreenshareAudio,
                        AudioEncoding = new LiveKit.Rtc.AudioEncodingOptions { MaxBitrate = (uint)BroadcastAudio.VideoBitrateKbps * 1000 },
                        Dtx = BroadcastAudio.VideoDtx,
                        Red = BroadcastAudio.VideoRed,
                    };
                await room.LocalParticipant!.PublishTrackAsync(audioTrack, options, stop.Token);
                if (AudioOnly) priority = new BroadcastPriority();
                audioWorker = Task.Factory.StartNew(AudioLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            if (!AudioOnly) videoWorker = Task.Run(VideoLoopAsync); // A110: no picture, no scaler, no encoder
            statusWorker = Task.Run(StatusLoopAsync);
            SetState(LiveState.Live, null);
            Log.Info($"Live {start.LiveId}: connected and publishing{(AudioOnly ? $" audio only ({start.AudioBitrateKbps} kbps max, DTX off, RED {(start.AudioRed ? "on" : "off")})" : "")}.");
        }
        catch (Exception ex) when (!stop.IsCancellationRequested || ex is OperationCanceledException)
        {
            var message = ex is OperationCanceledException ? "The server did not answer within 15 seconds." : ex.Message;
            if (stop.IsCancellationRequested) { Log.Info($"Live {start.LiveId}: going live was cancelled."); return; }
            Log.Error($"Live {start.LiveId}: could not go live", ex);
            SetState(LiveState.Failed, "Could not connect: " + message);
        }
    }

    public void UpdateRegion(CaptureRegion? newRegion) => region = newRegion;

    private readonly StillPicture still = new(Stopwatch.Frequency);

    /// <summary>A139: the source is still, but viewers need its last picture (again), for example with a new crop.</summary>
    public bool NeedsPicture => Volatile.Read(ref disposed) == 0 && state == LiveState.Live && !AudioOnly
        && still.Needed(region, Stopwatch.GetTimestamp());

    /// <summary>
    /// Called by the capture session, under its lock, for every accepted frame, with its full-frame copy, and again with the
    /// last one while <see cref="NeedsPicture"/> (A139). Runs on the capture thread or its timer; does the GPU work and queues the readback for the worker.
    /// </summary>
    public unsafe void OnFrame(ID3D11ShaderResourceView* source, int width, int height)
    {
        if (Volatile.Read(ref disposed) != 0 || state != LiveState.Live || AudioOnly) return;

        var now = Stopwatch.GetTimestamp();
        var wanted = region;
        var crop = wanted is { } r ? r.ClampTo(width, height) : new CaptureRegion(0, 0, width, height);
        if (crop is null) return;
        // Average rate cap that lets unevenly timed frames through (A52). Called on the capture thread only.
        if (!pacer.TryTake(now, start.Video.Fps))
        {
            Interlocked.Increment(ref framesPaced);
            return;
        }

        var preset = new QualityPreset("live", "", start.Video.MaxWidth, start.Video.MaxHeight, start.Video.Fps, start.Video.BitrateKbps);
        var (fitW, fitH) = QualityPresets.FitWithin(preset, crop.Width, crop.Height);
        // A87: a slightly resized window keeps the picture size (thin black bars) instead of restarting the encoder.
        var layout = outputSize.Next(fitW, fitH, now * 1000 / Stopwatch.Frequency);
        var (outW, outH) = (layout.Width, layout.Height);

        var slot = nextSlot;
        var timestampUs = now * 1_000_000 / Stopwatch.Frequency;
        var hardware = WantHardware;
        PendingFrame pending;
        try
        {
            lock (d3d.Gate)
            {
                if (Volatile.Read(ref disposed) != 0) return; // DisposeAsync already released the scaler
                d3d.Step = "broadcast: resizing the picture";
                scaler ??= new GpuScaler(d3d);
                scaler.Scale(source, width, height, crop.X, crop.Y, crop.Width, crop.Height, outW, outH, slot, readBack: !hardware,
                    place: layout.Full ? null : (layout.X, layout.Y, layout.PictureWidth, layout.PictureHeight));
                pending = hardware
                    ? ConvertForEncoder(outW, outH, timestampUs)
                    : new PendingFrame(slot, outW, outH, timestampUs, false, null);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Live {start.LiveId}: scaling failed", ex);
            SetState(LiveState.Failed, "The picture could not be prepared for streaming: " + ex.Message);
            return;
        }
        if (pending.Hardware && pending.Encoder is not null && pending.Slot < 0)
        {
            Interlocked.Increment(ref framesDropped); // the encoder still holds every texture
            return;
        }
        if (frames.Writer.TryWrite(pending))
        {
            if (!hardware) nextSlot = (slot + 1) % GpuScaler.RingSize;
            if (pending.Slot >= 0) still.Sent(wanted, now); // -1 only asks for an encoder of this size: no picture yet
        }
        else
        {
            pending.Encoder?.Discard(pending.Slot);
            Interlocked.Increment(ref framesDropped);
        }
    }

    private bool WantHardware => start.Video.HardwareEncoder && d3d.VideoSupport && !hardwareUnavailable;

    /// <summary>Under the D3D gate: BGRA → NV12 into the encoder's pool, if an encoder of this size exists.</summary>
    private unsafe PendingFrame ConvertForEncoder(int outW, int outH, long timestampUs)
    {
        var enc = encoder;
        if (enc is null || enc.Width != outW || enc.Height != outH)
            return new PendingFrame(-1, outW, outH, timestampUs, true, null);
        try
        {
            return new PendingFrame(enc.TryConvert(scaler!.Target), outW, outH, timestampUs, true, enc);
        }
        catch (Exception ex)
        {
            Log.Error($"Live {start.LiveId}: converting for the hardware encoder failed; switching to software", ex);
            hardwareUnavailable = true;
            return new PendingFrame(-1, outW, outH, timestampUs, true, enc);
        }
    }

    /// <summary>Called by the audio mixer every 10 ms with the mixed frame (interleaved stereo float).</summary>
    public void OnAudio(float[] mix)
    {
        if (audio is null || state != LiveState.Live) return;
        audioFrames.Add(mix);
    }

    private async Task VideoLoopAsync()
    {
        try
        {
            await foreach (var pending in frames.Reader.ReadAllAsync(stop.Token))
            {
                var wantHardware = pending.Hardware && !hardwareUnavailable;
                if ((pending.Width, pending.Height) != published || wantHardware != publishedHardware)
                    await RepublishVideoAsync(pending.Width, pending.Height, wantHardware);
                if (pending.Hardware)
                {
                    // Encode only on the encoder that converted it (a size change may have replaced it).
                    if (pending.Slot >= 0 && pending.Encoder is { } enc && ReferenceEquals(enc, encoder) && publishedHardware)
                    {
                        enc.Encode(pending.Slot, pending.TimestampUs);
                        Interlocked.Increment(ref framesSent);
                    }
                    else
                    {
                        pending.Encoder?.Discard(pending.Slot);
                    }
                    continue;
                }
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
            d3d.Step = "broadcast: reading the picture back";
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
    private async Task RepublishVideoAsync(int width, int height, bool hardware)
    {
        if (videoTrackSid is not null)
        {
            try { await room.LocalParticipant!.UnpublishTrackAsync(videoTrackSid, stop.Token); }
            catch (Exception ex) { Log.Warn($"Unpublishing the old video track failed: {ex.Message}"); }
            videoTrackSid = null;
        }
        await ReleaseVideoAsync();

        if (hardware && await TryPublishHardwareAsync(width, height)) return;
        hardware = false;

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
        publishedHardware = false;
        encoderName = "software (OpenH264)";
        Log.Info($"Live {start.LiveId}: publishing video at {width}×{height}, encoded in software.");
        ReportNow();
    }

    /// <summary>Starts a hardware encoder and publishes its H.264 as-is. False (logged) = use software.</summary>
    private async Task<bool> TryPublishHardwareAsync(int width, int height)
    {
        EncodedVideoSource? source = null;
        HardwareH264Encoder? created = null;
        LocalVideoTrack? track = null;
        try
        {
            source = new EncodedVideoSource(width, height);
            var src = source;
            HardwareH264Encoder? self = null;
            created = new HardwareH264Encoder(d3d, width, height, start.Video.Fps, start.Video.BitrateKbps,
                output => OnEncoded(src, self!, width, height, output));
            self = created; // no output can arrive before the first Encode, which needs `encoder` set below
            created.Failed += _ => hardwareUnavailable = true; // the worker switches to software on the next frame
            track = source.CreateTrack(VideoTrackName);
            var publication = await room.LocalParticipant!.PublishTrackAsync(track, new TrackPublishOptions
            {
                Source = TrackSource.SourceScreenshare,
                VideoCodec = VideoCodec.H264,
                VideoEncoder = VideoEncoderBackend.EncoderBackendPreEncoded,
                Simulcast = false,
                VideoEncoding = new VideoEncodingOptions
                {
                    MaxBitrate = (uint)start.Video.BitrateKbps * 1000,
                    MaxFramerate = (uint)start.Video.Fps,
                },
            }, stop.Token);
            videoTrack = track;
            encodedVideo = source;
            videoTrackSid = publication.Sid;
            lock (d3d.Gate) encoder = created;
            published = (width, height);
            publishedHardware = true;
            encoderName = $"{created.Name} (graphics card)";
            Log.Info($"Live {start.LiveId}: publishing video at {width}×{height}, encoded by {created.Name}.");
            ReportNow();
            return true;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            created?.Dispose();
            track?.Dispose();
            source?.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            Log.Error($"Live {start.LiveId}: hardware encoding is not available; encoding in software instead", ex);
            hardwareUnavailable = true;
            created?.Dispose();
            track?.Dispose();
            source?.Dispose();
            return false;
        }
    }

    /// <summary>Encoder thread: hands the access unit to LiveKit and forwards its key-frame and bitrate requests.</summary>
    private void OnEncoded(EncodedVideoSource source, HardwareH264Encoder enc, int width, int height, EncodedOutput output)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try
        {
            var frameType = output.KeyFrame ? EncodedFrameType.EncodedFrameKey : EncodedFrameType.EncodedFrameDelta;
            if (source.CaptureFrame(new EncodedVideoFrame(output.Data, width, height, VideoCodec.H264, frameType, output.TimestampUs)))
                Interlocked.Increment(ref framesEncoded);
            var feedback = source.TakeFeedback();
            if (feedback.KeyframeRequested) enc.RequestKeyFrame();
            if (feedback.RateControl is { TargetBitrateBps: > 0 } rate) enc.SetTargetBitrate(rate.TargetBitrateBps);
        }
        catch (Exception ex) when (Volatile.Read(ref disposed) == 0)
        {
            Log.Warn($"Live {start.LiveId}: an encoded frame was not accepted ({ex.Message})");
        }
        catch (Exception) { } // shutting down
    }

    /// <summary>Stops the encoder (its thread first, so nothing feeds the source) and frees the video track.</summary>
    private Task ReleaseVideoAsync()
    {
        HardwareH264Encoder? old;
        lock (d3d.Gate)
        {
            old = encoder;
            encoder = null;
        }
        old?.Dispose();
        videoTrack?.Dispose();
        videoTrack = null;
        video?.Dispose();
        video = null;
        encodedVideo?.Dispose();
        encodedVideo = null;
        return Task.CompletedTask;
    }

    /// <summary>Audio waiting before LiveKit over the last interval (each queued frame is 10 ms), then resets.</summary>
    private string TakeAudioQueueStats()
    {
        var (average, max, dropped) = audioFrames.TakeStats();
        return $"audio queued {average * 10:0} ms avg, {max * 10} ms max (limit {audioLimits.QueueFrames * 10} ms), "
            + $"{(audio?.QueuedDuration ?? 0) * 1000:0} ms in LiveKit now (limit {audioLimits.SourceQueueMs} ms), {dropped} frames dropped";
    }

    /// <summary>
    /// Hands the sound to LiveKit on a thread of its own (A131): on the shared thread pool it waited behind
    /// everything else on a busy PC, and a third of the music could be dropped.
    /// </summary>
    private void AudioLoop()
    {
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; // LongRunning: not a pool thread
            if (audioLimits.LeadMs > 0) Send(new float[AudioLimits.SampleRate / 1000 * audioLimits.LeadMs * AudioLimits.Channels]);
            while (!stop.IsCancellationRequested) Send(audioFrames.Take(AudioSendLimits.MaxBatchFrames, stop.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"Live {start.LiveId}: audio publishing failed", ex);
            SetState(LiveState.Failed, "Audio publishing failed: " + ex.Message);
        }

        void Send(float[] mix)
        {
            var frame = LkAudioFrame.Create(AudioLimits.SampleRate, AudioLimits.Channels, mix.Length / AudioLimits.Channels);
            var dest = frame.DataMutable;
            for (var i = 0; i < mix.Length; i++)
                dest[i] = (short)Math.Clamp(MathF.Round(mix[i] * 32767f), short.MinValue, short.MaxValue);
            audio!.CaptureFrameAsync(frame, stop.Token).GetAwaiter().GetResult(); // waits while LiveKit's buffer is full
        }
    }

    private async Task StatusLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        long lastSent = 0, lastDropped = 0, lastPaced = 0;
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
                RemoveBanned();
                if (++tick % 5 == 0)
                {
                    await UpdateAudioStatsAsync();
                    var dropped = Interlocked.Read(ref framesDropped);
                    var paced = Interlocked.Read(ref framesPaced);
                    await LogEncoderStatsAsync(fps, dropped - lastDropped, paced - lastPaced);
                    lastPaced = paced;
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
    private async Task LogEncoderStatsAsync(double handedFps, long dropped, long paced)
    {
        var track = videoTrack;
        if (track is null) return;
        if (encoder is { } enc)
        {
            Log.Info($"Live {start.LiveId} encoder: {enc.Name} at {enc.Width}x{enc.Height}; in {Interlocked.Read(ref enc.FramesIn)}, "
                + $"out {Interlocked.Read(ref enc.FramesOut)}, sent {Interlocked.Read(ref framesEncoded)}, skipped {Interlocked.Read(ref enc.FramesSkipped)} "
                + $"(totals); {handedFps:0.0} FPS handed over, {enc.TakeAverageQueueWaitMs():0.0} ms waiting for it, {enc.TakeAverageLatencyMs():0.0} ms in the encoder, "
                + $"{enc.CurrentBitrate / 1000} kbps target; capture drops {dropped}/5 s, paced out {paced}/5 s");
        }
        try
        {
            var stats = await track.GetStatsAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(2), stop.Token);
            foreach (var s in stats)
            {
                if (s.StatsCase != LiveKit.Proto.RtcStats.StatsOneofCase.OutboundRtp) continue;
                var o = s.OutboundRtp.Outbound;
                var encodeMs = o.FramesEncoded > 0 ? o.TotalEncodeTime * 1000 / o.FramesEncoded : 0;
                Log.Info($"Live {start.LiveId} stats: handed to encoder {handedFps:0.0} FPS (readback drops {dropped}/5 s, paced out {paced}/5 s); "
                    + $"encoded {o.FramesPerSecond:0.0} FPS at {o.FrameWidth}x{o.FrameHeight} by {o.EncoderImplementation}, "
                    + $"{encodeMs:0.0} ms/frame, limited by {o.QualityLimitationReason}, {o.TargetBitrate / 1000:0} kbps target; "
                    + SendDelta(s.OutboundRtp.Sent.PacketsSent, o.TotalPacketSendDelay, o.HugeFramesSent, o.KeyFramesEncoded, o.PliCount, o.NackCount)
                    + "; " + TakeAudioQueueStats());
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Warn($"Live {start.LiveId}: stats unavailable ({ex.Message})"); }
    }

    /// <summary>A108: audio sent over the last 5 s (kbps) and the codec as negotiated, for the stats line and the log.</summary>
    private async Task UpdateAudioStatsAsync()
    {
        var track = audioTrack;
        if (track is null) return;
        try
        {
            var stats = await track.GetStatsAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(2), stop.Token);
            string? codec = null;
            uint targetKbps = 0;
            foreach (var s in stats)
            {
                if (s.StatsCase == LiveKit.Proto.RtcStats.StatsOneofCase.Codec)
                    codec = $"{s.Codec.Codec_.MimeType} {s.Codec.Codec_.ClockRate} Hz, {s.Codec.Codec_.Channels} ch, \"{s.Codec.Codec_.SdpFmtpLine}\"";
                if (s.StatsCase != LiveKit.Proto.RtcStats.StatsOneofCase.OutboundRtp) continue;
                targetKbps = (uint)(s.OutboundRtp.Outbound.TargetBitrate / 1000);
                var bytes = s.OutboundRtp.Sent.BytesSent;
                var now = Stopwatch.GetTimestamp();
                if (lastAudioStatsTicks > 0 && bytes >= lastAudioBytes)
                {
                    var seconds = (now - lastAudioStatsTicks) / (double)Stopwatch.Frequency;
                    if (seconds > 0) audioKbps = (int)Math.Clamp((bytes - lastAudioBytes) * 8 / 1000.0 / seconds, 0, 10_000);
                }
                lastAudioBytes = bytes;
                lastAudioStatsTicks = now;
            }
            // A114: for both kinds, so the cap and DTX (usedtx=1 in the negotiated settings means on) show in the log.
            Log.Info($"Live {start.LiveId} audio: {audioKbps} kbps sent (with any redundant copies), encoder target {targetKbps} kbps; "
                + $"{codec ?? "codec not reported"}{(AudioOnly ? "; " + TakeAudioQueueStats() : "")}");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Warn($"Live {start.LiveId}: audio stats unavailable ({ex.Message})"); }
    }

    private (ulong Packets, double SendDelay, uint Huge, uint Keys, uint Plis, uint Nacks) lastSent;

    /// <summary>Sender side over the last 5 s: time packets waited in WebRTC's pacer, and events that cost delay.</summary>
    private string SendDelta(ulong packets, double sendDelay, uint huge, uint keys, uint plis, uint nacks)
    {
        var p = lastSent;
        lastSent = (packets, sendDelay, huge, keys, plis, nacks);
        // A republished track (new size, encoder switch) starts its counters again: count from zero.
        if (packets < p.Packets || sendDelay < p.SendDelay || huge < p.Huge || keys < p.Keys || plis < p.Plis || nacks < p.Nacks)
            p = default;
        var dp = packets - p.Packets;
        var pacerMs = dp > 0 ? (sendDelay - p.SendDelay) * 1000 / dp : 0;
        return $"pacer {pacerMs:0.0} ms per packet, {dp} packets, huge frames {huge - p.Huge}, key frames {keys - p.Keys}, "
            + $"key-frame requests {plis - p.Plis}, resend requests {nacks - p.Nacks} (last 5 s)";
    }

    /// <summary>A103: live in this room (by the room in its own token) and the number of others in it.</summary>
    public (bool Live, int Viewers) StatusFor(string roomName)
    {
        if (Volatile.Read(ref disposed) != 0 || DevToken.RoomOf(start.AccessToken) != roomName) return (false, 0);
        LiveState s;
        lock (stateGate) s = state;
        if (s != LiveState.Live) return (false, 0);
        try { return (true, room.IsConnected ? room.RemoteParticipants.Count : 0); }
        catch (Exception) { return (true, 0); }
    }

    /// <summary>A167: takes one guest out of the room. Null when they are out, otherwise why not.</summary>
    public async Task<string?> RemoveAsync(string identity) =>
        DevToken.RoomOf(start.AccessToken) is not { } roomName ? "The broadcast has no room."
            : await RoomAdmin.RemoveAsync(start.ServerUrl, start.AccessToken, roomName, identity);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> removalTried = new(StringComparer.Ordinal);

    /// <summary>
    /// A167: an invite, or a pass given out before the ban, still opens the server's door, so a banned guest who comes
    /// in that way is taken out again. At most one try per guest a second.
    /// </summary>
    private void RemoveBanned()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try
        {
            if (!room.IsConnected) return;
            var now = Environment.TickCount64;
            foreach (var identity in room.RemoteParticipants.Values.Select(p => p.Identity).ToList())
            {
                if (!bans.IsBannedPass(identity)) continue;
                if (removalTried.TryGetValue(identity, out var tried) && now - tried < 900) continue;
                removalTried[identity] = now;
                Log.Info($"Live {start.LiveId}: a banned guest came in; taking them out.");
                _ = RemoveAsync(identity);
            }
        }
        catch (Exception ex) { Log.Warn($"Live {start.LiveId}: checking for banned guests failed ({ex.GetType().Name})."); }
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
        List<string> names;
        List<string> ids;
        try
        {
            var others = room.IsConnected ? room.RemoteParticipants.Values.ToList() : [];
            viewers = others.Count;
            // Viewers chose these names (invite or Settings); anything unusable shows as "Guest".
            var listed = others.Select(p => (Name: p.Name?.Trim() is { } n && LiveText.IsDisplayName(n) ? n : "Guest", Id: GuestBans.IsIdentity(p.Identity) ? p.Identity : ""))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).Take(LiveLimits.MaxListedViewers).ToList();
            names = listed.ConvertAll(p => p.Name);
            ids = listed.ConvertAll(p => p.Id);
        }
        catch (Exception) { viewers = 0; names = []; ids = []; }
        report(new LiveStatus(start.LiveId, s, LiveText.ShortDetail(d), Math.Clamp(viewers, 0, LiveLimits.MaxViewers),
            double.IsFinite(fps) ? Math.Max(0, fps) : 0, published.W, published.H,
            LiveText.ShortDetail(AudioOnly ? "audio only" : encoderName.Length > 0 ? encoderName : null), names, audioKbps, ids));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stop.CancelAsync();
        frames.Writer.TryComplete();
        foreach (var worker in new[] { videoWorker, audioWorker, statusWorker })
        {
            if (worker is null) continue;
            try { await worker.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }
        // Stop the encoder before leaving, so its thread no longer hands frames to the track.
        HardwareH264Encoder? running;
        lock (d3d.Gate) { running = encoder; encoder = null; }
        running?.Dispose();
        var left = await RoomExit.LeaveAsync(room, connecting, $"Live {start.LiveId}");
        await ReleaseVideoAsync();
        audioTrack?.Dispose();
        audio?.Dispose();
        priority?.Dispose();
        if (left) room.Dispose();
        lock (d3d.Gate) scaler?.Dispose();
        scaler = null;
        stop.Dispose();
        report(new LiveStatus(start.LiveId, LiveState.Off, null, 0, 0, 0, 0));
        Log.Info($"Live {start.LiveId}: stopped.");
    }
}
