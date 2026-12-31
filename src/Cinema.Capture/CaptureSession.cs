using System.Diagnostics;
using System.Runtime.InteropServices;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using TerraFX.Interop.DirectX;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

namespace Cinema.Capture;

/// <summary>
/// One Windows Graphics Capture session for one explicitly selected source. Frames are cropped
/// (optional region), throttled to MaxFps and copied into a <see cref="SharedSurface"/>.
/// </summary>
internal sealed unsafe class CaptureSession : IDisposable
{
    private const int PoolBuffers = 3; // one may be held back (A143)

    private readonly D3DContext d3d;
    private readonly GraphicsCaptureItem item;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    private readonly Action<CaptureSurface> onSurface;
    private readonly Action<StopReason, string?> onStopped;

    private readonly object gate = new();
    private CaptureOptions options;
    private SizeInt32 poolSize;
    private SharedSurface? surface;
    private ID3D11Texture2D* latest;
    private ID3D11ShaderResourceView* latestSrv; // for the live broadcaster's GPU scaler

    /// <summary>Set while the capture is being broadcast; receives every accepted frame.</summary>
    public volatile LiveBroadcaster? Broadcaster;
    private int latestWidth, latestHeight;

    // A71: the game cannot open shared textures: copy each picture to the CPU and into shared memory instead.
    private volatile bool useMemory;
    private FrameMemory? memory;
    private ID3D11Texture2D* staging;
    private int stagingWidth, stagingHeight;
    private int generation;
    private volatile bool disposed;
    private int disposeStarted;
    private int stopRaised;
    private TimeSpan lastAccepted = TimeSpan.MinValue;

    // Stats (reset by TakeStats).
    private long sourceFrames, deliveredFrames, skippedFrames, droppedFrames;
    private double copyMsTotal;
    private double videoLatencySumMs, lastVideoLatencyMs;
    private long videoLatencyCount;
    private readonly Stopwatch statsWatch = Stopwatch.StartNew();

    public string SourceId { get; }
    public int SessionId { get; }

    /// <summary>True while the requested crop region lies outside the source. No frames are delivered then:
    /// silently showing the whole source instead of the crop could reveal what the user meant to hide.</summary>
    public bool RegionOutsideSource { get; private set; }

    /// <summary>Polled about once per second: false when the window or monitor no longer exists.</summary>
    private readonly Func<bool> isSourceAlive;

    public CaptureSession(D3DContext d3d, int sessionId, string sourceId, GraphicsCaptureItem item, CaptureOptions options,
        Action<CaptureSurface> onSurface, Action<StopReason, string?> onStopped, Func<bool> isSourceAlive)
    {
        this.isSourceAlive = isSourceAlive;
        this.d3d = d3d;
        this.item = item;
        this.options = options;
        this.onSurface = onSurface;
        this.onStopped = onStopped;
        SourceId = sourceId;
        SessionId = sessionId;

        poolSize = item.Size;
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(d3d.WinRtDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, PoolBuffers, poolSize);
        try
        {
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = options.ShowCursor;
        }
        catch
        {
            pool.Dispose();
            throw;
        }
        item.Closed += OnItemClosed;
        pool.FrameArrived += OnFrameArrived;
    }

    public static CaptureSession? TryCreate(D3DContext d3d, int sessionId, string sourceId, CaptureOptions options,
        Action<CaptureSurface> onSurface, Action<StopReason, string?> onStopped, out string? error)
    {
        error = null;
        if (d3d.WinRtDevice is null)
        {
            error = D3DContext.IsWine
                ? Cinema.Shared.Capture.MediaSessions.WineBroadcastBlocked
                : "Screen capture is not available on this system: you can watch broadcasts, but not broadcast.";
            return null;
        }
        bool supported;
        try { supported = GraphicsCaptureSession.IsSupported(); }
        catch (Exception) { supported = false; }
        if (!supported)
        {
            error = "Windows Graphics Capture is not supported on this system.";
            return null;
        }

        GraphicsCaptureItem? item = null;
        Func<bool> alive = () => false;
        try
        {
            if (SourceEnumerator.FindMonitor(sourceId) is { } monitor)
            {
                item = GraphicsInterop.CreateItemForMonitor(monitor);
                alive = () => SourceEnumerator.FindMonitor(sourceId) is not null;
            }
            else if (SourceEnumerator.FindWindow(sourceId) is { } window)
            {
                item = GraphicsInterop.CreateItemForWindow(window);
                alive = () => TerraFX.Interop.Windows.Windows.IsWindow(window);
            }
        }
        catch (Exception ex)
        {
            error = $"Could not open the capture source ({ex.Message}).";
            return null;
        }

        if (item is null)
        {
            error = "The selected source is no longer available.";
            return null;
        }

        try
        {
            return new CaptureSession(d3d, sessionId, sourceId, item, options, onSurface, onStopped, alive);
        }
        catch (Exception ex)
        {
            error = $"Could not start capturing this source ({ex.Message}).";
            return null;
        }
    }

    public void Start()
    {
        session.StartCapture();
        repeat = new Timer(_ => RepeatIfNeeded(), null, RepeatCheckMs, RepeatCheckMs);
    }

    private const int RepeatCheckMs = 100;

    /// <summary>
    /// A143: the newest picture, left out because it came too soon after the one before. If the source then stands still
    /// (a video paused, a page done loading) it is the one to show, so it is handed on once its time has come.
    /// </summary>
    private volatile Direct3D11CaptureFrame? heldFrame;

    private TimeSpan MinInterval => TimeSpan.FromSeconds(1.0 / options.MaxFps);

    private static TimeSpan QpcNow() => TimeSpan.FromSeconds(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
    private Timer? repeat;

    /// <summary>A139: gives the broadcast the last picture again when it needs one and the source delivers none.</summary>
    private void RepeatIfNeeded()
    {
        if (disposed || (heldFrame is null && Broadcaster is not { NeedsPicture: true })) return;
        if (!Monitor.TryEnter(gate)) return; // a picture is being handled right now; look again next time
        try
        {
            if (disposed) return;
            if (heldFrame is { } last && QpcNow() - last.SystemRelativeTime >= MinInterval)
            {
                heldFrame = null;
                using (last) AcceptLocked(last);
                return;
            }
            if (latestSrv is not null && Broadcaster is { NeedsPicture: true } live) live.OnFrame(latestSrv, latestWidth, latestHeight);
        }
        catch (Exception ex)
        {
            FrameFailed(ex);
        }
        finally
        {
            Monitor.Exit(gate);
        }
    }

    public void UpdateOptions(CaptureOptions newOptions)
    {
        lock (gate)
        {
            if (disposed) return;
            var regionChanged = newOptions.Region != options.Region;
            options = newOptions;
            session.IsCursorCaptureEnabled = newOptions.ShowCursor;
            if (regionChanged)
            {
                // New crop size → new surface. Re-deliver from the last frame right away: a window that isn't
                // changing produces no new frames, so waiting for the next one could leave the old picture up.
                surface?.Dispose();
                surface = null;
                if (latest is not null)
                {
                    try { DeliverLocked(); }
                    catch (Exception ex) { Log.Error("Re-delivering the last frame failed", ex); }
                }
            }
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args) => RaiseStopped(StopReason.SourceClosed, "The capture source was closed.");

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        Direct3D11CaptureFrame? frame = null;
        try
        {
            frame = sender.TryGetNextFrame();
            if (frame is null) return;

            lock (gate)
            {
                if (disposed) return;
                heldFrame?.Dispose(); // this one is newer
                heldFrame = null;
                Interlocked.Increment(ref sourceFrames);
                // Frame age on the QPC clock (SystemRelativeTime is QPC-based), for the A/V offset readout.
                var ageMs = (QpcNow() - frame.SystemRelativeTime).TotalMilliseconds;
                // Usually negative (~-10…-15 ms): WGC stamps a frame with the vsync it will be shown at, not when it was drawn.
                if (ageMs is > -1_000 and < 5_000) { videoLatencySumMs += ageMs; videoLatencyCount++; }

                var content = frame.ContentSize;
                if (content.Width != poolSize.Width || content.Height != poolSize.Height)
                {
                    poolSize = content;
                    sender.Recreate(d3d.WinRtDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, PoolBuffers, content);
                }

                // Allow 10% jitter so a 30 FPS cap on a 60 Hz source is not reduced to 20.
                if (lastAccepted != TimeSpan.MinValue && frame.SystemRelativeTime - lastAccepted < MinInterval * 0.9)
                {
                    Interlocked.Increment(ref skippedFrames);
                    heldFrame = frame;
                    frame = null;
                    return;
                }
                AcceptLocked(frame);
            }
        }
        catch (Exception ex)
        {
            FrameFailed(ex);
        }
        finally
        {
            frame?.Dispose();
        }
    }

    private void FrameFailed(Exception ex)
    {
        if (ex is COMException { HResult: unchecked((int)0x887A0005) or unchecked((int)0x887A0007) })
        {
            // DXGI_ERROR_DEVICE_REMOVED / DEVICE_RESET
            RaiseStopped(StopReason.DeviceLost, "The graphics device was lost.");
            return;
        }
        Log.Error("Frame handling failed", ex);
        RaiseStopped(StopReason.Error, ex.Message);
    }

    /// <summary>Copies a picture and hands it to the preview and the broadcast. Caller holds <c>gate</c> and disposes the frame.</summary>
    private void AcceptLocked(Direct3D11CaptureFrame frame)
    {
        var content = frame.ContentSize;
        lastAccepted = frame.SystemRelativeTime;

        if (content.Width < CaptureLimits.MinDimension || content.Height < CaptureLimits.MinDimension) return;

        // Keep the whole frame (GPU copy) so a region change can be shown without a new frame.
        var start = Stopwatch.GetTimestamp();
        EnsureLatest(content.Width, content.Height);
        ID3D11Texture2D* texture = null;
        try
        {
            texture = GraphicsInterop.GetTexture(frame.Surface);
            var full = new D3D11_BOX(0, 0, 0, content.Width, content.Height, 1);
            lock (d3d.Gate)
            {
                d3d.Step = "capture: copying the screen";
                d3d.Context->CopySubresourceRegion((ID3D11Resource*)latest, 0, 0, 0, 0, (ID3D11Resource*)texture, 0, &full);
            }
        }
        finally
        {
            if (texture is not null) texture->Release();
        }

        if (DeliverLocked())
        {
            copyMsTotal += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Interlocked.Increment(ref deliveredFrames);
        }

        // Viewers get every accepted frame, whether or not the local preview took it.
        Broadcaster?.OnFrame(latestSrv, latestWidth, latestHeight);
    }

    /// <summary>
    /// Crops the last full frame into the shared surface. Caller holds <c>gate</c>.
    /// Returns false when nothing was written (region outside the source, or the plugin hasn't taken the previous frame).
    /// </summary>
    private bool DeliverLocked()
    {
        var crop = ResolveCrop(latestWidth, latestHeight);
        RegionOutsideSource = crop is null;
        if (crop is null) return false;
        if (useMemory) return DeliverToMemoryLocked(crop);
        EnsureSurface(crop.Width, crop.Height);

        // A134: taking and giving back the shared texture uses the device too, so it belongs under the gate like the rest
        // (it was outside, so it could run in the middle of the viewer's own handover while watching and broadcasting).
        lock (d3d.Gate)
        {
            d3d.Step = "capture: handing a picture to the game";
            if (!surface!.TryBeginWrite())
            {
                Interlocked.Increment(ref droppedFrames);
                return false;
            }
            try
            {
                var box = new D3D11_BOX(crop.X, crop.Y, 0, crop.X + crop.Width, crop.Y + crop.Height, 1);
                d3d.Context->CopySubresourceRegion((ID3D11Resource*)surface.Texture, 0, 0, 0, 0, (ID3D11Resource*)latest, 0, &box);
                d3d.Context->Flush();
            }
            finally
            {
                surface.EndWrite();
            }
        }
        return true;
    }

    /// <summary>A71: from the next picture on, deliver the preview through shared memory instead of a shared texture.</summary>
    public void UseFrameMemory()
    {
        lock (gate)
        {
            if (useMemory || disposed) return;
            useMemory = true;
            surface?.Dispose();
            surface = null;
            Log.Info($"Capture session {SessionId}: the game cannot open shared textures; sending the preview through shared memory.");
            if (latest is not null)
            {
                try { DeliverLocked(); }
                catch (Exception ex) { Log.Error("Re-delivering the last frame failed", ex); }
            }
        }
    }

    /// <summary>A71: copies the crop to a CPU-readable texture and from there into shared memory. Caller holds <c>gate</c>.</summary>
    private bool DeliverToMemoryLocked(CaptureRegion crop)
    {
        CaptureSurface? announce = null;
        if (memory is null || memory.Width != crop.Width || memory.Height != crop.Height)
        {
            memory?.Dispose();
            memory = FrameMemory.Create(crop.Width, crop.Height);
            generation++;
            announce = new CaptureSurface(SessionId, SourceId, memory.Name, crop.Width, crop.Height, generation, 0, memory.Name);
        }
        if (staging is null || stagingWidth != crop.Width || stagingHeight != crop.Height)
        {
            if (staging is not null) { staging->Release(); staging = null; }
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)crop.Width,
                Height = (uint)crop.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_STAGING,
                CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
            };
            ID3D11Texture2D* tex;
            Marshal.ThrowExceptionForHR(d3d.Device->CreateTexture2D(&desc, null, &tex));
            staging = tex;
            stagingWidth = crop.Width;
            stagingHeight = crop.Height;
        }

        var box = new D3D11_BOX(crop.X, crop.Y, 0, crop.X + crop.Width, crop.Y + crop.Height, 1);
        lock (d3d.Gate)
        {
            d3d.Context->CopySubresourceRegion((ID3D11Resource*)staging, 0, 0, 0, 0, (ID3D11Resource*)latest, 0, &box);
            D3D11_MAPPED_SUBRESOURCE mapped;
            if (d3d.Context->Map((ID3D11Resource*)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped) < 0)
            {
                Interlocked.Increment(ref droppedFrames);
                return false;
            }
            try
            {
                memory.Write((nint)mapped.pData, (int)mapped.RowPitch);
            }
            finally
            {
                d3d.Context->Unmap((ID3D11Resource*)staging, 0);
            }
        }
        if (announce is not null) onSurface(announce);
        return true;
    }

    /// <summary>(Re)creates the companion-private copy of the last full frame.</summary>
    private void EnsureLatest(int width, int height)
    {
        if (latest is not null && latestWidth == width && latestHeight == height) return;
        if (latestSrv is not null) { latestSrv->Release(); latestSrv = null; }
        if (latest is not null) { latest->Release(); latest = null; }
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
        ID3D11Texture2D* tex;
        Marshal.ThrowExceptionForHR(d3d.Device->CreateTexture2D(&desc, null, &tex));
        latest = tex;
        ID3D11ShaderResourceView* view;
        Marshal.ThrowExceptionForHR(d3d.Device->CreateShaderResourceView((ID3D11Resource*)tex, null, &view));
        latestSrv = view;
        latestWidth = width;
        latestHeight = height;
    }

    /// <summary>The crop to copy, or null when a region is set but does not overlap the source enough.</summary>
    private CaptureRegion? ResolveCrop(int width, int height)
    {
        if (options.Region is { } region) return region.ClampTo(width, height);
        return width >= CaptureLimits.MinDimension && height >= CaptureLimits.MinDimension ? new CaptureRegion(0, 0, width, height) : null;
    }

    private void EnsureSurface(int width, int height)
    {
        if (surface is not null && surface.Width == width && surface.Height == height) return;
        surface?.Dispose();
        surface = new SharedSurface(d3d.Device, width, height);
        generation++;
        onSurface(new CaptureSurface(SessionId, SourceId, surface.Name, width, height, generation, surface.Handle));
    }

    /// <summary>Backstop for GraphicsCaptureItem.Closed, which is not raised for every kind of window.</summary>
    public void CheckSourceAlive()
    {
        bool alive;
        try { alive = isSourceAlive(); } catch (Exception) { alive = false; }
        if (!alive) RaiseStopped(StopReason.SourceClosed, "The capture source was closed.");
    }

    /// <summary>Average frame age since the last call; the previous value when no frame arrived (still window).</summary>
    public double TakeVideoLatencyMs()
    {
        lock (gate)
        {
            if (videoLatencyCount > 0) lastVideoLatencyMs = videoLatencySumMs / videoLatencyCount;
            videoLatencySumMs = 0;
            videoLatencyCount = 0;
            return lastVideoLatencyMs;
        }
    }

    public CaptureStats TakeStats()
    {
        var seconds = Math.Max(0.001, statsWatch.Elapsed.TotalSeconds);
        statsWatch.Restart();
        var src = Interlocked.Exchange(ref sourceFrames, 0);
        var delivered = Interlocked.Exchange(ref deliveredFrames, 0);
        var skipped = Interlocked.Exchange(ref skippedFrames, 0);
        var dropped = Interlocked.Exchange(ref droppedFrames, 0);
        double copy;
        lock (gate)
        {
            copy = copyMsTotal;
            copyMsTotal = 0;
        }
        return new CaptureStats(SessionId, src / seconds, delivered / seconds, skipped, dropped, delivered > 0 ? copy / delivered : 0);
    }

    private void RaiseStopped(StopReason reason, string? detail)
    {
        if (Interlocked.Exchange(ref stopRaised, 1) == 0)
            onStopped(reason, detail);
    }

    /// <summary>False when a frame was still being handled after 10 s: the capture itself has ended, but its memory is not freed.</summary>
    public bool CleanedUp { get; private set; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeStarted, 1) != 0) return;
        disposed = true;
        repeat?.Dispose();
        // A134: end the capture first and without our lock, so nothing that hangs while handling a frame can keep it
        // (and Windows' yellow outline) going.
        try { session.Dispose(); }
        catch (Exception ex) { Log.Error("Closing the capture failed", ex); }
        if (!Monitor.TryEnter(gate, TimeSpan.FromSeconds(d3d.IsStuck ? 1 : 10))) return;
        try
        {
            pool.FrameArrived -= OnFrameArrived;
            item.Closed -= OnItemClosed;
            heldFrame?.Dispose();
            heldFrame = null;
            pool.Dispose();
            memory?.Dispose();
            memory = null;
            if (staging is not null) { staging->Release(); staging = null; }
            surface?.Dispose();
            surface = null;
            if (latestSrv is not null) { latestSrv->Release(); latestSrv = null; }
            if (latest is not null) { latest->Release(); latest = null; }
            CleanedUp = true;
        }
        finally
        {
            Monitor.Exit(gate);
        }
    }
}
