using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Cinema.Capture;

/// <summary>
/// Win32 ↔ WinRT glue for Windows Graphics Capture: creates GraphicsCaptureItems for an
/// HWND/HMONITOR (IGraphicsCaptureItemInterop), wraps a D3D11 device as a WinRT
/// IDirect3DDevice, and unwraps captured surfaces to ID3D11Texture2D
/// (IDirect3DDxgiInterfaceAccess). Calls go through vtables directly.
/// </summary>
internal static unsafe class GraphicsInterop
{
    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IDXGIDevice* dxgiDevice, nint* graphicsDevice);

    public static GraphicsCaptureItem CreateItemForWindow(HWND hwnd) => CreateItem(3, (nint)hwnd.Value);

    public static GraphicsCaptureItem CreateItemForMonitor(HMONITOR monitor) => CreateItem(4, (nint)monitor.Value);

    private static GraphicsCaptureItem CreateItem(int slot, nint handle)
    {
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var iid = IidGraphicsCaptureItemInterop;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory.ThisPtr, in iid, out var interop));
        try
        {
            var vtbl = *(void***)interop;
            var create = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)vtbl[slot];
            var itemIid = IidGraphicsCaptureItem;
            nint item;
            Marshal.ThrowExceptionForHR(create(interop, handle, &itemIid, &item));
            try
            {
                return MarshalInterface<GraphicsCaptureItem>.FromAbi(item);
            }
            finally
            {
                Marshal.Release(item);
            }
        }
        finally
        {
            Marshal.Release(interop);
        }
    }

    public static IDirect3DDevice CreateWinRtDevice(ID3D11Device* device)
    {
        IDXGIDevice* dxgi;
        var iid = Win32.__uuidof<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(device->QueryInterface(iid, (void**)&dxgi));
        try
        {
            nint inspectable;
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, &inspectable));
            try
            {
                return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            }
            finally
            {
                Marshal.Release(inspectable);
            }
        }
        finally
        {
            dxgi->Release();
        }
    }

    /// <summary>Returns an AddRef'd texture; caller releases.</summary>
    public static ID3D11Texture2D* GetTexture(IDirect3DSurface surface)
    {
        var abi = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            var iid = IidDxgiInterfaceAccess;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, in iid, out var access));
            try
            {
                var vtbl = *(void***)access;
                var getInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, void**, int>)vtbl[3];
                ID3D11Texture2D* texture;
                Marshal.ThrowExceptionForHR(getInterface(access, Win32.__uuidof<ID3D11Texture2D>(), (void**)&texture));
                return texture;
            }
            finally
            {
                Marshal.Release(access);
            }
        }
        finally
        {
            Marshal.Release(abi);
        }
    }
}
