using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cinema.Shared.Live;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Cinema.Capture;

/// <summary>One encoded H.264 access unit (Annex B).</summary>
internal readonly record struct EncodedOutput(byte[] Data, long TimestampUs, bool KeyFrame, double LatencyMs);

/// <summary>
/// H.264 on the graphics card through Media Foundation's hardware encoder (NVENC, AMF or Quick Sync,
/// whichever the game's adapter has). Pictures stay on the GPU: the scaled BGRA picture is converted to
/// NV12 by the D3D11 video processor into a small texture pool, and the encoder reads those textures.
/// The encoder is an asynchronous MFT: a thread of its own waits for its "need input" / "have output"
/// events. Any failure is reported once through <see cref="Failed"/>; the caller falls back to software.
/// </summary>
internal sealed unsafe class HardwareH264Encoder : IDisposable
{
    public const int PoolSize = 6;
    private const int MaxQueued = 2;

    private static readonly object StartupGate = new();
    private static bool started;

    private readonly D3DContext d3d;
    private readonly int fps;
    private readonly uint maxBitrate;
    private readonly Action<EncodedOutput> onOutput;
    private readonly object mftGate = new();
    private readonly Thread eventThread;

    // Media Foundation (used under mftGate, except the event generator)
    private IMFActivate* activate;
    private IMFTransform* transform;
    private IMFMediaEventGenerator* events;
    private ICodecAPI* codecApi;
    private IMFDXGIDeviceManager* deviceManager;
    private bool providesSamples;
    private uint outputBufferSize;
    private byte[] sequenceHeader = [];

    // D3D11 video processor and NV12 pool (used under d3d.Gate)
    private ID3D11VideoDevice* videoDevice;
    private ID3D11VideoContext* videoContext;
    private ID3D11VideoProcessorEnumerator* vpEnum;
    private ID3D11VideoProcessor* processor;
    private ID3D11Texture2D* inputTexture;          // the scaler's target the input view was made for
    private ID3D11VideoProcessorInputView* inputView;
    private readonly ID3D11Texture2D*[] pool = new ID3D11Texture2D*[PoolSize];
    private readonly ID3D11VideoProcessorOutputView*[] outputViews = new ID3D11VideoProcessorOutputView*[PoolSize];

    // Pool bookkeeping (under mftGate)
    private readonly bool[] busy = new bool[PoolSize];
    // A134: slots given back without waiting for mftGate (Discard runs on the capture thread).
    private readonly System.Collections.Concurrent.ConcurrentQueue<int> discarded = new();
    private const int GateWaitMs = 30;
    private long gateBlockedSince; // capture thread only: since when mftGate could not be taken (0 = it can)
    private readonly Queue<(int Slot, long TimestampUs, long Queued)> queued = new();
    private readonly Queue<(int Slot, long Ticks)> inFlight = new();
    private int needInput;
    private bool keyFrameRequested;
    private uint currentBitrate;
    private long lastFreeSlotTicks = Stopwatch.GetTimestamp();

    private volatile bool stopping;
    private int failed;

    public HardwareH264Encoder(D3DContext d3d, int width, int height, int fps, int bitrateKbps, Action<EncodedOutput> onOutput)
    {
        if (!d3d.VideoSupport) throw new NotSupportedException("The Direct3D device has no video support.");
        this.d3d = d3d;
        Width = width;
        Height = height;
        this.fps = Math.Max(1, fps);
        maxBitrate = (uint)Math.Max(100, bitrateKbps) * 1000;
        currentBitrate = maxBitrate;
        this.onOutput = onOutput;
        try
        {
            EnsureStarted();
            lock (d3d.Gate) CreateVideoProcessor();
            CreateEncoder();
        }
        catch
        {
            Release();
            throw;
        }
        eventThread = new Thread(EventLoop) { IsBackground = true, Name = "KittyCast H.264 encoder" };
        eventThread.Start();
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>The encoder's own name, e.g. "NVIDIA H.264 Encoder MFT".</summary>
    public string Name { get; private set; } = "hardware encoder";

    /// <summary>Raised once, on the encoder thread, when encoding stops working.</summary>
    public event Action<Exception>? Failed;

    public long FramesIn;
    public long FramesOut;
    public long FramesSkipped; // no free pool texture or the queue was full
    private double latencySumMs;
    private double queueWaitSumMs;
    private long queueWaitCount;

    /// <summary>Average time a picture waited for the encoder to ask for input, since the last call.</summary>
    public double TakeAverageQueueWaitMs()
    {
        if (!Monitor.TryEnter(mftGate, GateWaitMs)) return 0;
        try
        {
            var average = queueWaitCount > 0 ? queueWaitSumMs / queueWaitCount : 0;
            queueWaitSumMs = 0;
            queueWaitCount = 0;
            return average;
        }
        finally
        {
            Monitor.Exit(mftGate);
        }
    }
    private long latencyCount;

    /// <summary>Average time from handing a picture to the encoder to getting its bytes back, since the last call.</summary>
    public double TakeAverageLatencyMs()
    {
        if (!Monitor.TryEnter(mftGate, GateWaitMs)) return 0;
        try
        {
            var average = latencyCount > 0 ? latencySumMs / latencyCount : 0;
            latencySumMs = 0;
            latencyCount = 0;
            return average;
        }
        finally
        {
            Monitor.Exit(mftGate);
        }
    }

    private static void EnsureStarted()
    {
        lock (StartupGate)
        {
            if (started) return;
            Marshal.ThrowExceptionForHR(Win32.MFStartup((uint)MF.MF_VERSION, (uint)Win32.MFSTARTUP_FULL));
            started = true; // kept for the life of the process (the companion exits with the game)
        }
    }

    private static Guid* G(in Guid guid) => (Guid*)Unsafe.AsPointer(ref Unsafe.AsRef(in guid));

    private static void Check(HRESULT hr, string what)
    {
        if (hr.FAILED) throw new COMException($"{what} failed (0x{(int)hr:X8}).", hr);
    }

    // ---------------------------------------------------------------- D3D11 video processor (BGRA → NV12)

    private void CreateVideoProcessor()
    {
        ID3D11VideoDevice* vd;
        Check(d3d.Device->QueryInterface(Win32.__uuidof<ID3D11VideoDevice>(), (void**)&vd), "Getting the video device");
        videoDevice = vd;
        ID3D11VideoContext* vc;
        Check(d3d.Context->QueryInterface(Win32.__uuidof<ID3D11VideoContext>(), (void**)&vc), "Getting the video context");
        videoContext = vc;

        var content = new D3D11_VIDEO_PROCESSOR_CONTENT_DESC
        {
            InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT.D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
            InputFrameRate = new DXGI_RATIONAL { Numerator = (uint)fps, Denominator = 1 },
            InputWidth = (uint)Width,
            InputHeight = (uint)Height,
            OutputFrameRate = new DXGI_RATIONAL { Numerator = (uint)fps, Denominator = 1 },
            OutputWidth = (uint)Width,
            OutputHeight = (uint)Height,
            Usage = D3D11_VIDEO_USAGE.D3D11_VIDEO_USAGE_OPTIMAL_SPEED,
        };
        ID3D11VideoProcessorEnumerator* e;
        Check(videoDevice->CreateVideoProcessorEnumerator(&content, &e), "Creating the video processor enumerator");
        vpEnum = e;

        uint flags;
        if (vpEnum->CheckVideoProcessorFormat(DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, &flags).FAILED
            || (flags & (uint)D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT.D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) == 0)
            throw new NotSupportedException("The video processor cannot read BGRA pictures.");
        if (vpEnum->CheckVideoProcessorFormat(DXGI_FORMAT.DXGI_FORMAT_NV12, &flags).FAILED
            || (flags & (uint)D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT.D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT) == 0)
            throw new NotSupportedException("The video processor cannot write NV12 pictures.");

        ID3D11VideoProcessor* p;
        Check(videoDevice->CreateVideoProcessor(vpEnum, 0, &p), "Creating the video processor");
        processor = p;

        videoContext->VideoProcessorSetStreamFrameFormat(processor, 0, D3D11_VIDEO_FRAME_FORMAT.D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
        videoContext->VideoProcessorSetStreamAutoProcessingMode(processor, 0, BOOL.FALSE); // no driver "enhancements"
        var rect = new RECT { left = 0, top = 0, right = Width, bottom = Height };
        videoContext->VideoProcessorSetStreamSourceRect(processor, 0, BOOL.TRUE, &rect);
        videoContext->VideoProcessorSetStreamDestRect(processor, 0, BOOL.TRUE, &rect);
        videoContext->VideoProcessorSetOutputTargetRect(processor, BOOL.TRUE, &rect);

        // Full-range sRGB in, limited-range BT.601 out: the receiver's I420→RGB conversion (libyuv in
        // LiveKit) assumes BT.601 limited range, so this keeps colours as they are on the source.
        ID3D11VideoContext1* vc1;
        if (d3d.Context->QueryInterface(Win32.__uuidof<ID3D11VideoContext1>(), (void**)&vc1) >= 0)
        {
            vc1->VideoProcessorSetStreamColorSpace1(processor, 0, DXGI_COLOR_SPACE_TYPE.DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
            vc1->VideoProcessorSetOutputColorSpace1(processor, DXGI_COLOR_SPACE_TYPE.DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P601);
            vc1->Release();
        }
        else
        {
            Log.Warn("Video processor colour spaces cannot be set (no ID3D11VideoContext1); using the driver's defaults.");
        }

        for (var i = 0; i < PoolSize; i++)
        {
            pool[i] = CreateNv12Texture();
            var viewDesc = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC { ViewDimension = D3D11_VPOV_DIMENSION.D3D11_VPOV_DIMENSION_TEXTURE2D };
            viewDesc.Texture2D.MipSlice = 0;
            ID3D11VideoProcessorOutputView* view;
            Check(videoDevice->CreateVideoProcessorOutputView((ID3D11Resource*)pool[i], vpEnum, &viewDesc, &view), "Creating an NV12 output view");
            outputViews[i] = view;
        }
    }

    private ID3D11Texture2D* CreateNv12Texture()
    {
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)Width,
            Height = (uint)Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_NV12,
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET | D3D11_BIND_FLAG.D3D11_BIND_VIDEO_ENCODER),
        };
        ID3D11Texture2D* texture;
        if (d3d.Device->CreateTexture2D(&desc, null, &texture) >= 0) return texture;
        desc.BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET; // some drivers refuse the encoder bind flag
        Check(d3d.Device->CreateTexture2D(&desc, null, &texture), "Creating an NV12 texture");
        return texture;
    }

    /// <summary>
    /// Converts the scaled BGRA picture into a free NV12 pool texture. Caller holds <see cref="D3DContext.Gate"/>.
    /// Returns the pool slot, or -1 when the encoder still holds every texture (the frame is skipped).
    /// </summary>
    public int TryConvert(ID3D11Texture2D* bgra)
    {
        if (Volatile.Read(ref failed) != 0 || stopping) return -1;
        int slot;
        // A134: the caller holds the D3D gate, which capturing, watching and stopping all need. A driver call that hangs
        // while holding mftGate must not hang those too, so this never waits long: the picture is skipped instead.
        if (!Monitor.TryEnter(mftGate, GateWaitMs))
        {
            Interlocked.Increment(ref FramesSkipped);
            var now = Stopwatch.GetTimestamp();
            if (gateBlockedSince == 0) gateBlockedSince = now;
            else if (Stopwatch.GetElapsedTime(gateBlockedSince, now) > TimeSpan.FromSeconds(3))
                Fail(new TimeoutException("The hardware encoder is stuck in a driver call."));
            return -1;
        }
        try
        {
            gateBlockedSince = 0;
            while (discarded.TryDequeue(out var free)) busy[free] = false;
            slot = Array.IndexOf(busy, false);
            if (slot < 0)
            {
                FramesSkipped++;
                // The encoder never gave the textures back: it has stopped producing output.
                if (Stopwatch.GetElapsedTime(lastFreeSlotTicks) > TimeSpan.FromSeconds(3))
                    Fail(new TimeoutException("The hardware encoder stopped returning pictures."));
                return -1;
            }
            busy[slot] = true;
            lastFreeSlotTicks = Stopwatch.GetTimestamp();
        }
        finally
        {
            Monitor.Exit(mftGate);
        }

        try
        {
            d3d.Step = "broadcast: converting the picture for the encoder";
            if (inputTexture != bgra)
            {
                if (inputView is not null) { inputView->Release(); inputView = null; }
                var desc = new D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC { FourCC = 0, ViewDimension = D3D11_VPIV_DIMENSION.D3D11_VPIV_DIMENSION_TEXTURE2D };
                desc.Texture2D.MipSlice = 0;
                desc.Texture2D.ArraySlice = 0;
                ID3D11VideoProcessorInputView* view;
                Check(videoDevice->CreateVideoProcessorInputView((ID3D11Resource*)bgra, vpEnum, &desc, &view), "Creating the BGRA input view");
                inputView = view; // the view holds a reference, so the texture address cannot be reused meanwhile
                inputTexture = bgra;
            }
            var stream = new D3D11_VIDEO_PROCESSOR_STREAM { Enable = BOOL.TRUE, pInputSurface = inputView };
            Check(videoContext->VideoProcessorBlt(processor, outputViews[slot], 0, 1, &stream), "Converting to NV12");
            return slot;
        }
        catch
        {
            Discard(slot);
            throw;
        }
    }

    // ---------------------------------------------------------------- Media Foundation encoder

    private void CreateEncoder()
    {
        var input = new MFT_REGISTER_TYPE_INFO { guidMajorType = Win32.MFMediaType_Video, guidSubtype = MFVideoFormat.MFVideoFormat_NV12 };
        var output = new MFT_REGISTER_TYPE_INFO { guidMajorType = Win32.MFMediaType_Video, guidSubtype = MFVideoFormat.MFVideoFormat_H264 };

        IMFAttributes* filter = null;
        if (d3d.AdapterLuid != 0)
        {
            Check(Win32.MFCreateAttributes(&filter, 1), "Creating attributes");
            var luid = d3d.AdapterLuid; // LUID layout: LowPart (uint) then HighPart (int), little-endian = this long
            filter->SetBlob(G(in MFT.MFT_ENUM_ADAPTER_LUID), (byte*)&luid, 8);
        }

        IMFActivate** activates = null;
        uint count = 0;
        try
        {
            Check(Win32.MFTEnum2(MFT.MFT_CATEGORY_VIDEO_ENCODER,
                (uint)(_MFT_ENUM_FLAG.MFT_ENUM_FLAG_HARDWARE | _MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER),
                &input, &output, filter, &activates, &count), "Looking for a hardware H.264 encoder");
        }
        finally
        {
            if (filter is not null) filter->Release();
        }
        if (count == 0 || activates is null)
        {
            if (activates is not null) Win32.CoTaskMemFree(activates);
            throw new NotSupportedException("This graphics card has no hardware H.264 encoder that Windows can use.");
        }

        try
        {
            activate = activates[0];
            activate->AddRef();
            char* friendly;
            uint length;
            if (activate->GetAllocatedString(G(in MFT.MFT_FRIENDLY_NAME_Attribute), &friendly, &length) >= 0)
            {
                Name = new string(friendly, 0, (int)length);
                Win32.CoTaskMemFree(friendly);
            }
        }
        finally
        {
            for (var i = 0; i < count; i++) activates[i]->Release();
            Win32.CoTaskMemFree(activates);
        }

        IMFTransform* t;
        Check(activate->ActivateObject(Win32.__uuidof<IMFTransform>(), (void**)&t), $"Starting {Name}");
        transform = t;

        IMFAttributes* attributes;
        Check(transform->GetAttributes(&attributes), "Reading the encoder's attributes");
        try
        {
            uint isAsync = 0;
            attributes->GetUINT32(G(in MF.MF_TRANSFORM_ASYNC), &isAsync);
            if (isAsync == 0) throw new NotSupportedException($"{Name} is not an asynchronous encoder.");
            Check(attributes->SetUINT32(G(in MF.MF_TRANSFORM_ASYNC_UNLOCK), 1), "Unlocking the encoder");
            attributes->SetUINT32(G(in MF.MF_LOW_LATENCY), 1);
        }
        finally
        {
            attributes->Release();
        }

        IMFMediaEventGenerator* generator;
        Check(transform->QueryInterface(Win32.__uuidof<IMFMediaEventGenerator>(), (void**)&generator), "Getting the encoder's events");
        events = generator;

        uint resetToken;
        IMFDXGIDeviceManager* manager;
        Check(Win32.MFCreateDXGIDeviceManager(&resetToken, &manager), "Creating the DXGI device manager");
        deviceManager = manager;
        Check(deviceManager->ResetDevice((IUnknown*)d3d.Device, resetToken), "Handing the device to Media Foundation");
        Check(transform->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_SET_D3D_MANAGER, (nuint)deviceManager), "Giving the encoder the device");

        ICodecAPI* api;
        if (transform->QueryInterface(Win32.__uuidof<ICodecAPI>(), (void**)&api) >= 0) codecApi = api;
        // Low latency, no B-frames (they add a frame of delay), long GOP: viewers that join late ask for
        // a key frame and get one on request, so periodic key frames would only waste bits.
        SetCodecValue(Win32.__uuidof<CODECAPI_AVLowLatencyMode>(), boolValue: true);
        // Constant bitrate with a rate buffer of two frames: every frame is about the same size, so the
        // viewer's jitter buffer stays small (measured 40–47 ms, against 83–189 ms with low-delay VBR; AUDIT A48).
        // The cost is a softer picture for a moment after a key frame or a sudden full-screen change.
        if (!SetCodecValue(Win32.__uuidof<CODECAPI_AVEncCommonRateControlMode>(), (uint)eAVEncCommonRateControlMode.eAVEncCommonRateControlMode_CBR))
            Log.Warn($"{Name}: constant bitrate not accepted; using its default rate control.");
        SetBitrateLocked(maxBitrate);
        SetCodecValue(Win32.__uuidof<CODECAPI_AVEncMPVDefaultBPictureCount>(), 0);
        SetCodecValue(Win32.__uuidof<CODECAPI_AVEncMPVGOPSize>(), (uint)(fps * 60));

        // Output type before input type (encoder MFTs require this order).
        if (!TrySetOutputType((uint)eAVEncH264VProfile.eAVEncH264VProfile_ConstrainedBase))
            Check(TrySetOutputTypeHr((uint)eAVEncH264VProfile.eAVEncH264VProfile_Base), "Setting the H.264 output format");

        IMFMediaType* inType;
        Check(Win32.MFCreateMediaType(&inType), "Creating a media type");
        try
        {
            inType->SetGUID(G(in MF.MF_MT_MAJOR_TYPE), G(in Win32.MFMediaType_Video));
            inType->SetGUID(G(in MF.MF_MT_SUBTYPE), G(in MFVideoFormat.MFVideoFormat_NV12));
            inType->SetUINT64(G(in MF.MF_MT_FRAME_SIZE), ((ulong)Width << 32) | (uint)Height);
            inType->SetUINT64(G(in MF.MF_MT_FRAME_RATE), ((ulong)fps << 32) | 1);
            inType->SetUINT32(G(in MF.MF_MT_INTERLACE_MODE), (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
            Check(transform->SetInputType(0, inType, 0), "Setting the NV12 input format");
        }
        finally
        {
            inType->Release();
        }

        MFT_OUTPUT_STREAM_INFO info;
        Check(transform->GetOutputStreamInfo(0, &info), "Reading the encoder's output info");
        providesSamples = (info.dwFlags & (uint)_MFT_OUTPUT_STREAM_INFO_FLAGS.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0;
        outputBufferSize = Math.Max(info.cbSize, (uint)(Width * Height * 3 / 2));
        ReadSequenceHeader();

        Check(transform->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0), "Starting the encoder");
        Check(transform->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0), "Starting the stream");
        Log.Info($"Hardware encoder: {Name}, {Width}×{Height} at {fps} FPS, {maxBitrate / 1000} kbps, "
            + $"{(providesSamples ? "encoder-allocated" : "our")} output buffers.");
    }

    private bool TrySetOutputType(uint profile) => TrySetOutputTypeHr(profile).SUCCEEDED;

    private HRESULT TrySetOutputTypeHr(uint profile)
    {
        IMFMediaType* outType;
        Check(Win32.MFCreateMediaType(&outType), "Creating a media type");
        try
        {
            outType->SetGUID(G(in MF.MF_MT_MAJOR_TYPE), G(in Win32.MFMediaType_Video));
            outType->SetGUID(G(in MF.MF_MT_SUBTYPE), G(in MFVideoFormat.MFVideoFormat_H264));
            outType->SetUINT32(G(in MF.MF_MT_AVG_BITRATE), maxBitrate);
            outType->SetUINT64(G(in MF.MF_MT_FRAME_SIZE), ((ulong)Width << 32) | (uint)Height);
            outType->SetUINT64(G(in MF.MF_MT_FRAME_RATE), ((ulong)fps << 32) | 1);
            outType->SetUINT64(G(in MF.MF_MT_PIXEL_ASPECT_RATIO), (1UL << 32) | 1);
            outType->SetUINT32(G(in MF.MF_MT_INTERLACE_MODE), (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
            outType->SetUINT32(G(in MF.MF_MT_MPEG2_PROFILE), profile);
            return transform->SetOutputType(0, outType, 0);
        }
        finally
        {
            outType->Release();
        }
    }

    /// <summary>SPS/PPS from the output type, prepended to key frames that come without them.</summary>
    private void ReadSequenceHeader()
    {
        IMFMediaType* current;
        if (transform->GetOutputCurrentType(0, &current) < 0) return;
        try
        {
            uint size;
            if (current->GetBlobSize(G(in MF.MF_MT_MPEG_SEQUENCE_HEADER), &size) < 0 || size == 0 || size > 4096) return;
            var header = new byte[size];
            fixed (byte* p = header)
                if (current->GetBlob(G(in MF.MF_MT_MPEG_SEQUENCE_HEADER), p, size, &size) < 0) return;
            sequenceHeader = header;
        }
        finally
        {
            current->Release();
        }
    }

    private bool SetCodecValue(Guid* api, uint value = 0, bool? boolValue = null)
    {
        if (codecApi is null) return false;
        VARIANT v = default;
        if (boolValue is { } b)
        {
            v.vt = (ushort)VARENUM.VT_BOOL;
            v.boolVal = b ? Win32.VARIANT_TRUE : (short)0;
        }
        else
        {
            v.vt = (ushort)VARENUM.VT_UI4;
            v.ulVal = value;
        }
        return codecApi->SetValue(api, &v) >= 0;
    }

    /// <summary>Queues a converted pool texture for encoding. Any thread. A stuck encoder only loses the picture (A134).</summary>
    public void Encode(int slot, long timestampUs)
    {
        if (!Monitor.TryEnter(mftGate, 250))
        {
            Interlocked.Increment(ref FramesSkipped);
            Discard(slot);
            return;
        }
        try
        {
            if (stopping || Volatile.Read(ref failed) != 0) { busy[slot] = false; return; }
            queued.Enqueue((slot, timestampUs, Stopwatch.GetTimestamp()));
            while (queued.Count > MaxQueued) // the encoder is behind: drop the oldest, keep latency low
            {
                busy[queued.Dequeue().Slot] = false;
                FramesSkipped++;
            }
            FeedLocked();
        }
        finally
        {
            Monitor.Exit(mftGate);
        }
    }

    /// <summary>Gives back a converted texture that will not be encoded after all. Never waits (A134).</summary>
    public void Discard(int slot)
    {
        if (slot is < 0 or >= PoolSize) return;
        discarded.Enqueue(slot);
    }

    public void RequestKeyFrame()
    {
        lock (mftGate) keyFrameRequested = true;
    }

    /// <summary>Follows WebRTC's bandwidth estimate, never above the bitrate the user chose.</summary>
    public void SetTargetBitrate(ulong bitsPerSecond)
    {
        var target = (uint)Math.Clamp(bitsPerSecond, 150_000UL, maxBitrate);
        lock (mftGate)
        {
            if (stopping || Math.Abs((double)target - currentBitrate) < currentBitrate * 0.1) return;
            SetBitrateLocked(target);
        }
    }

    /// <summary>Bitrate and its two-frame rate buffer, kept in step.</summary>
    private void SetBitrateLocked(uint bitsPerSecond)
    {
        if (!SetCodecValue(Win32.__uuidof<CODECAPI_AVEncCommonMeanBitRate>(), bitsPerSecond)) return;
        SetCodecValue(Win32.__uuidof<CODECAPI_AVEncCommonBufferSize>(), (uint)(bitsPerSecond / (ulong)fps * 2));
        currentBitrate = bitsPerSecond;
    }

    public uint CurrentBitrate => currentBitrate;

    private void FeedLocked()
    {
        while (needInput > 0 && queued.Count > 0)
        {
            var (slot, timestampUs, queuedAt) = queued.Dequeue();
            queueWaitSumMs += Stopwatch.GetElapsedTime(queuedAt).TotalMilliseconds;
            queueWaitCount++;
            if (keyFrameRequested)
            {
                SetCodecValue(Win32.__uuidof<CODECAPI_AVEncVideoForceKeyFrame>(), 1);
                keyFrameRequested = false;
            }
            IMFMediaBuffer* buffer = null;
            IMFSample* sample = null;
            try
            {
                Check(Win32.MFCreateDXGISurfaceBuffer(Win32.__uuidof<ID3D11Texture2D>(), (IUnknown*)pool[slot], 0, BOOL.FALSE, &buffer), "Wrapping the NV12 texture");
                Check(Win32.MFCreateSample(&sample), "Creating a sample");
                Check(sample->AddBuffer(buffer), "Adding the buffer");
                sample->SetSampleTime(timestampUs * 10);
                sample->SetSampleDuration(10_000_000L / fps);
                Check(transform->ProcessInput(0, sample, 0), "Encoding a picture");
                needInput--;
                inFlight.Enqueue((slot, Stopwatch.GetTimestamp()));
                FramesIn++;
            }
            catch
            {
                busy[slot] = false;
                throw;
            }
            finally
            {
                if (sample is not null) sample->Release();
                if (buffer is not null) buffer->Release();
            }
        }
    }

    private void EventLoop()
    {
        try
        {
            while (!stopping)
            {
                IMFMediaEvent* e;
                var hr = events->GetEvent(0, &e); // blocks; IMFShutdown.Shutdown ends it with MF_E_SHUTDOWN
                if (hr == MF.MF_E_SHUTDOWN || stopping) return;
                Check(hr, "Waiting for the encoder");
                uint type;
                HRESULT status;
                e->GetType(&type);
                e->GetStatus(&status);
                e->Release();
                Check(status, "The encoder");

                EncodedOutput? output = null;
                lock (mftGate)
                {
                    if (stopping) return;
                    if (type == (uint)Win32.METransformNeedInput)
                    {
                        needInput++;
                        FeedLocked();
                    }
                    else if (type == (uint)Win32.METransformHaveOutput)
                    {
                        output = TakeOutputLocked();
                    }
                }
                if (output is { } o) onOutput(o);
            }
        }
        catch (Exception ex)
        {
            if (!stopping) Fail(ex);
        }
    }

    private EncodedOutput? TakeOutputLocked()
    {
        IMFSample* own = null;
        IMFMediaBuffer* ownBuffer = null;
        var data = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = 0 };
        try
        {
            if (!providesSamples)
            {
                Check(Win32.MFCreateSample(&own), "Creating an output sample");
                Check(Win32.MFCreateMemoryBuffer(outputBufferSize, &ownBuffer), "Creating an output buffer");
                Check(own->AddBuffer(ownBuffer), "Adding the output buffer");
                data.pSample = own;
            }
            uint status;
            var hr = transform->ProcessOutput(0, 1, &data, &status);
            if (data.pEvents is not null) { data.pEvents->Release(); data.pEvents = null; }
            if (hr == MF.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                // The encoder changed its output format (e.g. filled in the sequence header): accept it.
                IMFMediaType* type;
                Check(transform->GetOutputAvailableType(0, 0, &type), "Reading the new output format");
                try { Check(transform->SetOutputType(0, type, 0), "Accepting the new output format"); }
                finally { type->Release(); }
                ReadSequenceHeader();
                return null;
            }
            if (hr == MF.MF_E_TRANSFORM_NEED_MORE_INPUT) return null;
            Check(hr, "Reading encoded data");

            var sample = data.pSample;
            long time = 0;
            sample->GetSampleTime(&time);
            uint cleanPoint = 0;
            sample->GetUINT32(G(in Win32.MFSampleExtension_CleanPoint), &cleanPoint);
            IMFMediaBuffer* contiguous;
            Check(sample->ConvertToContiguousBuffer(&contiguous), "Reading the encoded buffer");
            byte[] bytes;
            try
            {
                byte* p;
                uint max, length;
                Check(contiguous->Lock(&p, &max, &length), "Locking the encoded buffer");
                try { bytes = new ReadOnlySpan<byte>(p, (int)length).ToArray(); }
                finally { contiguous->Unlock(); }
            }
            finally
            {
                contiguous->Release();
            }

            // No B-frames: one picture in, one access unit out, in order. Its texture is free again.
            var latency = 0.0;
            if (inFlight.TryDequeue(out var done))
            {
                busy[done.Slot] = false;
                latency = Stopwatch.GetElapsedTime(done.Ticks).TotalMilliseconds;
                latencySumMs += latency;
                latencyCount++;
                lastFreeSlotTicks = Stopwatch.GetTimestamp();
            }
            FramesOut++;
            if (bytes.Length == 0) return null;
            var types = H264.NalTypes(bytes);
            var key = cleanPoint != 0 || H264.Has(types, H264.NalIdr);
            if (key) bytes = H264.WithParameterSets(bytes, sequenceHeader);
            return new EncodedOutput(bytes, time / 10, key, latency);
        }
        finally
        {
            // With encoder-provided samples, pSample is theirs to give us: we release our reference.
            if (data.pSample is not null) data.pSample->Release();
            if (ownBuffer is not null) ownBuffer->Release();
        }
    }

    private void Fail(Exception ex)
    {
        if (Interlocked.Exchange(ref failed, 1) != 0) return;
        Log.Error($"Hardware encoder ({Name}) failed", ex);
        try { Failed?.Invoke(ex); } catch (Exception inner) { Log.Error("Encoder failure handler failed", inner); }
    }

    public void Dispose()
    {
        if (stopping) return;
        stopping = true;
        if (!Monitor.TryEnter(mftGate, TimeSpan.FromSeconds(2)))
        {
            Log.Warn("The hardware encoder is stuck in a driver call; leaving it to the process exit."); // A134
            return;
        }
        try
        {
            if (transform is not null) transform->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_FLUSH, 0);
        }
        finally
        {
            Monitor.Exit(mftGate);
        }
        // Asynchronous MFTs must implement IMFShutdown; it ends the event thread's blocking GetEvent.
        IMFShutdown* shutdown;
        if (transform is not null && transform->QueryInterface(Win32.__uuidof<IMFShutdown>(), (void**)&shutdown) >= 0)
        {
            shutdown->Shutdown();
            shutdown->Release();
        }
        if (eventThread.IsAlive && !eventThread.Join(TimeSpan.FromSeconds(2)))
        {
            Log.Warn("The encoder thread did not stop; leaving the encoder to the process exit.");
            return; // releasing objects the thread may still use would be worse than the leak
        }
        Release();
    }

    private void Release()
    {
        lock (mftGate)
        {
            if (codecApi is not null) { codecApi->Release(); codecApi = null; }
            if (events is not null) { events->Release(); events = null; }
            if (transform is not null) { transform->Release(); transform = null; }
            if (activate is not null) { activate->ShutdownObject(); activate->Release(); activate = null; }
            if (deviceManager is not null) { deviceManager->Release(); deviceManager = null; }
        }
        lock (d3d.Gate)
        {
            if (inputView is not null) { inputView->Release(); inputView = null; }
            inputTexture = null;
            for (var i = 0; i < PoolSize; i++)
            {
                if (outputViews[i] is not null) { outputViews[i]->Release(); outputViews[i] = null; }
                if (pool[i] is not null) { pool[i]->Release(); pool[i] = null; }
            }
            if (processor is not null) { processor->Release(); processor = null; }
            if (vpEnum is not null) { vpEnum->Release(); vpEnum = null; }
            if (videoContext is not null) { videoContext->Release(); videoContext = null; }
            if (videoDevice is not null) { videoDevice->Release(); videoDevice = null; }
        }
    }
}
