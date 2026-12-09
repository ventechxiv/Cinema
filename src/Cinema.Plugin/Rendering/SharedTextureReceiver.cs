using System.Diagnostics;
using System.Runtime.InteropServices;
using Cinema.Shared.Ipc;
using Dalamud.Bindings.ImGui;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Cinema.Plugin.Rendering;

/// <summary>
/// Opens the companion's named shared texture on the game's D3D11 device and copies each new
/// frame into a plugin-owned texture that ImGui (and later the world-space renderer) can sample.
/// Must only be used on the render thread (inside UiBuilder.Draw).
///
/// Keyed-mutex protocol (see Cinema.Capture SharedSurface): acquire key 1 = a new frame is ready;
/// after copying, release key 0 so the companion can write the next one. Never blocks: timeout 0.
/// </summary>
internal sealed unsafe class SharedTextureReceiver : IDisposable
{
    private const ulong KeyWriter = 0;
    private const ulong KeyReader = 1;

    private readonly ID3D11Device* device;
    private ID3D11DeviceContext* context;

    private ID3D11Texture2D* shared;
    private IDXGIKeyedMutex* mutex;
    private ID3D11Texture2D* local;
    private ID3D11ShaderResourceView* srv;

    private string? openName;
    private int openGeneration = -1;
    private string? failedName;

    private long framesReceived;
    private long copyTicks;
    private readonly Stopwatch rateWatch = Stopwatch.StartNew();
    private long rateFrames;

    public ReceiverStatus Status { get; private set; } = ReceiverStatus.NoSurface;
    public string? Error { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public long FramesReceived => framesReceived;
    public double PreviewFps { get; private set; }
    public double AvgCopyMs => framesReceived == 0 ? 0 : copyTicks * 1000.0 / Stopwatch.Frequency / framesReceived;

    /// <summary>Texture handle for ImGui.Image, or Null until a frame has arrived.</summary>
    public ImTextureID TextureId => srv is null || framesReceived == 0 ? ImTextureID.Null : new ImTextureID(srv);

    /// <summary>Raw SRV for the world-screen renderer, or 0 until a frame has arrived.</summary>
    public nint ShaderResourceView => srv is null || framesReceived == 0 ? 0 : (nint)srv;

    private readonly Action<string>? onFailure;
    private readonly Func<nint>? companionProcess;
    private bool reportedNameFallback;

    /// <param name="onFailure">Told each new failure, and the first time a texture had to be opened by handle
    /// (A69: the message used to appear only on screen).</param>
    /// <param name="companionProcess">Handle to the companion process, for opening by duplicated handle (A69).</param>
    public SharedTextureReceiver(nint deviceHandle, Action<string>? onFailure = null, Func<nint>? companionProcess = null)
    {
        this.onFailure = onFailure;
        this.companionProcess = companionProcess;
        device = (ID3D11Device*)deviceHandle;
        device->AddRef();
        ID3D11DeviceContext* ctx;
        device->GetImmediateContext(&ctx);
        context = ctx;
    }

    /// <summary>Returns the LUID of the adapter the game renders on, so the companion can use the same GPU.</summary>
    public static long GetAdapterLuid(nint deviceHandle)
    {
        var dev = (ID3D11Device*)deviceHandle;
        IDXGIDevice* dxgi;
        if (dev->QueryInterface(Win32.__uuidof<IDXGIDevice>(), (void**)&dxgi) < 0) return 0;
        try
        {
            IDXGIAdapter* adapter;
            if (dxgi->GetAdapter(&adapter) < 0) return 0;
            try
            {
                DXGI_ADAPTER_DESC desc;
                if (adapter->GetDesc(&desc) < 0) return 0;
                return ((long)desc.AdapterLuid.HighPart << 32) | desc.AdapterLuid.LowPart;
            }
            finally
            {
                adapter->Release();
            }
        }
        finally
        {
            dxgi->Release();
        }
    }

    /// <summary>Call once per frame on the render thread with the latest announced surface (or null).</summary>
    public void Update(CaptureSurface? surface)
    {
        if (surface is null)
        {
            if (openName is not null) Close();
            Status = ReceiverStatus.NoSurface;
            return;
        }

        if (surface.MemoryName is { } memoryName)
        {
            UpdateFromMemory(surface, memoryName);
            return;
        }

        if (surface.SharedTextureName != openName || surface.Generation != openGeneration)
        {
            Close();
            if (surface.SharedTextureName == failedName) return; // don't retry a broken surface every frame
            if (!Open(surface)) return;
        }

        var start = Stopwatch.GetTimestamp();
        var hr = mutex->AcquireSync(KeyReader, 0);
        if (hr.Value == 0)
        {
            context->CopyResource((ID3D11Resource*)local, (ID3D11Resource*)shared);
            mutex->ReleaseSync(KeyWriter);
            framesReceived++;
            rateFrames++;
            copyTicks += Stopwatch.GetTimestamp() - start;
            Status = ReceiverStatus.Receiving;
        }
        else if (hr.Value != (int)WAIT.WAIT_TIMEOUT)
        {
            // WAIT_ABANDONED: the companion went away mid-frame. An error code (A84: 0x887A0001 under
            // Wine/DXVK) means this game cannot use shared textures at all: switch to shared memory.
            if (hr.Value < 0) GpuSharingRefused = true;
            Fail(surface.SharedTextureName, $"Shared texture sync failed (0x{hr.Value:X8}).");
            return;
        }

        if (rateWatch.ElapsedMilliseconds >= 1000)
        {
            PreviewFps = rateFrames * 1000.0 / rateWatch.ElapsedMilliseconds;
            rateFrames = 0;
            rateWatch.Restart();
        }
    }

    private bool Open(CaptureSurface surface)
    {
        ID3D11Device1* device1;
        if (device->QueryInterface(Win32.__uuidof<ID3D11Device1>(), (void**)&device1) < 0)
            return Fail(surface.SharedTextureName, "The game's graphics device does not support shared textures (ID3D11Device1).");
        try
        {
            ID3D11Texture2D* tex;
            int hr;
            fixed (char* name = surface.SharedTextureName)
                hr = device1->OpenSharedResourceByName(name, DXGI.DXGI_SHARED_RESOURCE_READ | DXGI.DXGI_SHARED_RESOURCE_WRITE,
                    Win32.__uuidof<ID3D11Texture2D>(), (void**)&tex);
            if (hr < 0)
            {
                // A69: on some PCs opening by name fails (0x80070057). Take the companion's own handle instead.
                var byHandle = SharedHandleOpener.Open(device1, companionProcess?.Invoke() ?? 0, surface.SharedHandle, out tex);
                if (byHandle < 0)
                {
                    GpuSharingRefused = true;
                    return Fail(surface.SharedTextureName, $"Could not open the capture texture (by name 0x{hr:X8}, by handle 0x{byHandle:X8}). Is the game running on a different GPU?");
                }
                if (!reportedNameFallback)
                {
                    reportedNameFallback = true;
                    try { onFailure?.Invoke($"Opening the shared texture by name failed (0x{hr:X8}); opened it by handle instead, which works."); } catch (Exception) { }
                }
            }
            shared = tex;
        }
        finally
        {
            device1->Release();
        }

        IDXGIKeyedMutex* km;
        if (shared->QueryInterface(Win32.__uuidof<IDXGIKeyedMutex>(), (void**)&km) < 0)
            return Fail(surface.SharedTextureName, "Capture texture has no keyed mutex.");
        mutex = km;

        D3D11_TEXTURE2D_DESC desc;
        shared->GetDesc(&desc);
        if (desc.Format != DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM || desc.Width != (uint)surface.Width || desc.Height != (uint)surface.Height)
            return Fail(surface.SharedTextureName, "Capture texture has an unexpected format or size.");

        var localDesc = desc;
        localDesc.MiscFlags = 0;
        localDesc.BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE;
        ID3D11Texture2D* lt;
        if (device->CreateTexture2D(&localDesc, null, &lt) < 0)
            return Fail(surface.SharedTextureName, "Could not allocate the preview texture.");
        local = lt;

        var srvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            ViewDimension = D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D,
        };
        srvDesc.Texture2D.MipLevels = 1;
        ID3D11ShaderResourceView* view;
        if (device->CreateShaderResourceView((ID3D11Resource*)local, &srvDesc, &view) < 0)
            return Fail(surface.SharedTextureName, "Could not create the preview view.");
        srv = view;

        openName = surface.SharedTextureName;
        openGeneration = surface.Generation;
        Width = surface.Width;
        Height = surface.Height;
        framesReceived = 0;
        copyTicks = 0;
        failedName = null;
        Error = null;
        Status = ReceiverStatus.WaitingForFrame;
        return true;
    }


    private bool Fail(string name, string message)
    {
        Close();
        failedName = name;
        Error = message;
        Status = ReceiverStatus.Failed;
        try { onFailure?.Invoke(message); } catch (Exception) { }
        return false;
    }

    // ---------------- A70: pictures through shared memory ----------------

    private FrameMemory? memoryIn;
    private long memorySequence;

    /// <summary>True once both GPU routes failed for the current surface: the caller should ask for shared memory.</summary>
    public bool GpuSharingRefused { get; private set; }

    /// <summary>Uploads the newest complete picture from shared memory into the local texture.</summary>
    private void UpdateFromMemory(CaptureSurface surface, string memoryName)
    {
        if (memoryName != openName || surface.Generation != openGeneration)
        {
            Close();
            if (memoryName == failedName) return;
            try
            {
                memoryIn = FrameMemory.Open(memoryName, surface.Width, surface.Height);
            }
            catch (Exception ex)
            {
                Fail(memoryName, "Could not open the shared picture memory: " + ex.Message);
                return;
            }
            if (!CreateLocal(surface.Width, surface.Height, memoryName)) return;
            openName = memoryName;
            openGeneration = surface.Generation;
            Width = surface.Width;
            Height = surface.Height;
            framesReceived = 0;
            copyTicks = 0;
            memorySequence = 0;
            failedName = null;
            Error = null;
            GpuSharingRefused = false;
            Status = ReceiverStatus.WaitingForFrame;
        }

        // Seqlock (FrameMemory): skip while the companion is writing; keep the copy only if it wasn't overwritten.
        var memory = memoryIn!;
        var before = memory.Sequence;
        if (before != memorySequence && before != 0 && (before & 1) == 0)
        {
            var start = Stopwatch.GetTimestamp();
            context->UpdateSubresource((ID3D11Resource*)local, 0, null, (void*)memory.Pixels, (uint)(Width * 4), 0);
            if (memory.Sequence == before)
            {
                memorySequence = before;
                framesReceived++;
                rateFrames++;
                copyTicks += Stopwatch.GetTimestamp() - start;
                Status = ReceiverStatus.Receiving;
            }
        }

        if (rateWatch.ElapsedMilliseconds >= 1000)
        {
            PreviewFps = rateFrames * 1000.0 / rateWatch.ElapsedMilliseconds;
            rateFrames = 0;
            rateWatch.Restart();
        }
    }

    /// <summary>A plain local texture and its view, for the shared-memory path.</summary>
    private bool CreateLocal(int width, int height, string name)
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
        ID3D11Texture2D* lt;
        if (device->CreateTexture2D(&desc, null, &lt) < 0)
            return Fail(name, "Could not allocate the preview texture.");
        local = lt;
        var srvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            ViewDimension = D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D,
        };
        srvDesc.Texture2D.MipLevels = 1;
        ID3D11ShaderResourceView* view;
        if (device->CreateShaderResourceView((ID3D11Resource*)local, &srvDesc, &view) < 0)
            return Fail(name, "Could not create the preview view.");
        srv = view;
        return true;
    }

    private void Close()
    {
        if (srv is not null) { srv->Release(); srv = null; }
        if (local is not null) { local->Release(); local = null; }
        if (mutex is not null) { mutex->Release(); mutex = null; }
        if (shared is not null) { shared->Release(); shared = null; }
        memoryIn?.Dispose();
        memoryIn = null;
        openName = null;
        openGeneration = -1;
        Width = Height = 0;
        PreviewFps = 0;
    }

    public void Dispose()
    {
        Close();
        if (context is not null) { context->Release(); context = null; }
        device->Release();
    }
}

internal enum ReceiverStatus
{
    NoSurface,
    WaitingForFrame,
    Receiving,
    Failed,
}
