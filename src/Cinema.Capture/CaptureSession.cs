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
    private const int PoolBuffers = 2;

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
    private int generation;
    private bool disposed;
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
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(d3d.WinRtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, PoolBuffers, poolSize);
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
        if (!GraphicsCaptureSession.IsSupported())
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

    public void Start() => session.StartCapture();

    public void UpdateOptions(CaptureOptions newOptions)
    {
        lock (gate)
        {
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
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame is null) return;

            lock (gate)
            {
                if (disposed) return;
                Interlocked.Increment(ref sourceFrames);
                // Frame age on the QPC clock (SystemRelativeTime is QPC-based), for the A/V offset readout.
                var ageMs = (TimeSpan.FromSeconds(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency) - frame.SystemRelativeTime).TotalMilliseconds;
                // Usually negative (~-10…-15 ms): WGC stamps a frame with the vsync it will be shown at, not when it was drawn.
                if (ageMs is > -1_000 and < 5_000) { videoLatencySumMs += ageMs; videoLatencyCount++; }

                var content = frame.ContentSize;
                if (content.Width != poolSize.Width || content.Height != poolSize.Height)
                {
                    poolSize = content;
                    sender.Recreate(d3d.WinRtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, PoolBuffers, content);
                }

                var minInterval = TimeSpan.FromSeconds(1.0 / options.MaxFps);
                // Allow 10% jitter so a 30 FPS cap on a 60 Hz source is not reduced to 20.
                if (lastAccepted != TimeSpan.MinValue && frame.SystemRelativeTime - lastAccepted < minInterval * 0.9)
                {
                    Interlocked.Increment(ref skippedFrames);
                    return;
                }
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
                        d3d.Context->CopySubresourceRegion((ID3D11Resource*)latest, 0, 0, 0, 0, (ID3D11Resource*)texture, 0, &full);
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
        }
        catch (COMException ex) when (ex.HResult is unchecked((int)0x887A0005) or unchecked((int)0x887A0007))
        {
            // DXGI_ERROR_DEVICE_REMOVED / DEVICE_RESET
            RaiseStopped(StopReason.DeviceLost, "The graphics device was lost.");
        }
        catch (Exception ex)
        {
            Log.Error("Frame handling failed", ex);
            RaiseStopped(StopReason.Error, ex.Message);
        }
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
        EnsureSurface(crop.Width, crop.Height);

        if (!surface!.TryBeginWrite())
        {
            Interlocked.Increment(ref droppedFrames);
            return false;
        }
        try
        {
            var box = new D3D11_BOX(crop.X, crop.Y, 0, crop.X + crop.Width, crop.Y + crop.Height, 1);
            lock (d3d.Gate)
            {
                d3d.Context->CopySubresourceRegion((ID3D11Resource*)surface.Texture, 0, 0, 0, 0, (ID3D11Resource*)latest, 0, &box);
                d3d.Context->Flush();
            }
        }
        finally
        {
            surface.EndWrite();
        }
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

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            pool.FrameArrived -= OnFrameArrived;
            item.Closed -= OnItemClosed;
            session.Dispose();
            pool.Dispose();
            surface?.Dispose();
            surface = null;
            if (latestSrv is not null) { latestSrv->Release(); latestSrv = null; }
        if (latest is not null) { latest->Release(); latest = null; }
        }
    }
}
