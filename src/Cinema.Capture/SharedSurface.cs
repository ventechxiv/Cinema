using System.Runtime.InteropServices;
using System.Security.Cryptography;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Cinema.Capture;

/// <summary>
/// A BGRA8 texture shared with the plugin through a named NT handle, guarded by a keyed mutex.
/// Ping-pong protocol: the companion writes while holding key 0 and releases key 1 ("new frame");
/// the plugin acquires key 1, copies, and releases key 0. A frame is skipped when the plugin has
/// not consumed the previous one, so nothing queues up when the preview is hidden.
/// </summary>
internal sealed unsafe class SharedSurface : IDisposable
{
    public const ulong KeyWriter = 0;
    public const ulong KeyReader = 1;

    private ID3D11Texture2D* texture;
    private IDXGIKeyedMutex* mutex;
    private HANDLE sharedHandle;

    public string Name { get; }

    /// <summary>The NT handle of the shared texture in this process (A69: the plugin can duplicate it).</summary>
    public long Handle => (long)(nint)sharedHandle.Value;
    public int Width { get; }
    public int Height { get; }

    public ID3D11Texture2D* Texture => texture;

    public SharedSurface(ID3D11Device* device, int width, int height)
    {
        Width = width;
        Height = height;
        Name = "CinemaCapture_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET),
            MiscFlags = (uint)(D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX),
        };
        ID3D11Texture2D* tex;
        Marshal.ThrowExceptionForHR(device->CreateTexture2D(&desc, null, &tex));
        texture = tex;

        IDXGIKeyedMutex* km;
        Marshal.ThrowExceptionForHR(texture->QueryInterface(Win32.__uuidof<IDXGIKeyedMutex>(), (void**)&km));
        mutex = km;

        IDXGIResource1* resource;
        Marshal.ThrowExceptionForHR(texture->QueryInterface(Win32.__uuidof<IDXGIResource1>(), (void**)&resource));
        try
        {
            HANDLE handle;
            fixed (char* name = Name)
                Marshal.ThrowExceptionForHR(resource->CreateSharedHandle(null, DXGI.DXGI_SHARED_RESOURCE_READ | DXGI.DXGI_SHARED_RESOURCE_WRITE, name, &handle));
            sharedHandle = handle;
        }
        finally
        {
            resource->Release();
        }
    }

    /// <summary>Tries to take the writer key without waiting. False = the plugin has not consumed the last frame.</summary>
    public bool TryBeginWrite() => mutex->AcquireSync(KeyWriter, 0) .Value == 0;

    public void EndWrite() => mutex->ReleaseSync(KeyReader);

    public void Dispose()
    {
        if (sharedHandle != HANDLE.NULL) { Win32.CloseHandle(sharedHandle); sharedHandle = HANDLE.NULL; }
        if (mutex is not null) { mutex->Release(); mutex = null; }
        if (texture is not null) { texture->Release(); texture = null; }
    }
}
