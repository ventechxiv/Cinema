using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;
using Windows.Graphics.DirectX.Direct3D11;
using static TerraFX.Interop.DirectX.DirectX;

namespace Cinema.Capture;

/// <summary>A D3D11 device on the same adapter as the game (so shared textures open without a cross-adapter copy).</summary>
internal sealed unsafe class D3DContext : IDisposable
{
    public ID3D11Device* Device { get; private set; }
    public ID3D11DeviceContext* Context { get; private set; }
    /// <summary>For Windows.Graphics.Capture; null where it does not exist (Wine/Proton on Linux, A73): watching still works.</summary>
    public IDirect3DDevice? WinRtDevice { get; }

    /// <summary>True under Wine/Proton (Linux, Steam Deck, macOS): ntdll exports wine_get_version there.</summary>
    public static bool IsWine { get; } = DetectWine();
    public string AdapterName { get; }
    public long AdapterLuid { get; }

    /// <summary>True when the device was created with video support (needed by the hardware encoder).</summary>
    public bool VideoSupport { get; }

    /// <summary>Serializes use of the immediate context (it is not thread-safe).</summary>
    public object Gate { get; } = new();

    public D3DContext(long adapterLuid)
    {
        IDXGIAdapter1* adapter = FindAdapter(adapterLuid, out var name);
        AdapterName = name;
        AdapterLuid = adapter is null ? 0 : adapterLuid;
        try
        {
            ID3D11Device* device;
            ID3D11DeviceContext* context;
            var levels = stackalloc D3D_FEATURE_LEVEL[] { D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0 };
            var driver = adapter is null ? D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE : D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_UNKNOWN;
            var flags = (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT;
            // Video support lets the D3D11 video processor and the hardware encoder use this device.
            var hr = D3D11CreateDevice((IDXGIAdapter*)adapter, driver, HMODULE.NULL,
                flags | (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT, levels, 2, D3D11.D3D11_SDK_VERSION, &device, null, &context);
            VideoSupport = hr >= 0;
            if (hr < 0)
            {
                Log.Warn($"No video support on {name} (0x{(int)hr:X8}); streaming will encode in software.");
                hr = D3D11CreateDevice((IDXGIAdapter*)adapter, driver, HMODULE.NULL, flags, levels, 2, D3D11.D3D11_SDK_VERSION, &device, null, &context);
            }
            Marshal.ThrowExceptionForHR(hr);
            Device = device;
            Context = context;
        }
        finally
        {
            if (adapter is not null) adapter->Release();
        }

        // Multithread protection: WGC's free-threaded frame pool and our IPC thread both touch the device.
        ID3D11Multithread* mt;
        if (Device->QueryInterface(Win32.__uuidof<ID3D11Multithread>(), (void**)&mt) >= 0)
        {
            mt->SetMultithreadProtected(BOOL.TRUE);
            mt->Release();
        }

        try
        {
            WinRtDevice = GraphicsInterop.CreateWinRtDevice(Device);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or COMException or NotSupportedException or TypeLoadException)
        {
            WinRtDevice = null;
            Log.Warn($"Screen capture is not available on this system{(IsWine ? " (Wine/Proton)" : "")} ({ex.GetType().Name}); watching still works.");
        }
    }

    /// <summary>
    /// A84: some Wine builds hide wine_get_version (an anti-cheat option), so a Linux player was taken for
    /// Windows. Every Wine prefix also has the Software\Wine registry key, which those builds keep.
    /// </summary>
    private static bool DetectWine()
    {
        try
        {
            var ntdll = NativeLibrary.Load("ntdll.dll");
            if (NativeLibrary.TryGetExport(ntdll, "wine_get_version", out _)) return true;
        }
        catch (Exception) { }
        try
        {
            using var user = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Wine");
            if (user is not null) return true;
            using var machine = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"Software\Wine");
            return machine is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IDXGIAdapter1* FindAdapter(long luid, out string name)
    {
        name = "default adapter";
        if (luid == 0) return null;
        IDXGIFactory1* factory;
        if (CreateDXGIFactory1(Win32.__uuidof<IDXGIFactory1>(), (void**)&factory) < 0) return null;
        try
        {
            IDXGIAdapter1* adapter;
            for (uint i = 0; factory->EnumAdapters1(i, &adapter) >= 0; i++)
            {
                DXGI_ADAPTER_DESC1 desc;
                if (adapter->GetDesc1(&desc) >= 0)
                {
                    var thisLuid = ((long)desc.AdapterLuid.HighPart << 32) | desc.AdapterLuid.LowPart;
                    if (thisLuid == luid)
                    {
                        name = new string(&desc.Description.e0).TrimEnd('\0');
                        return adapter;
                    }
                }
                adapter->Release();
            }
        }
        finally
        {
            factory->Release();
        }
        Log.Warn("Game adapter LUID not found; using the default adapter.");
        return null;
    }

    public void Dispose()
    {
        (WinRtDevice as IDisposable)?.Dispose();
        if (Context is not null) { Context->ClearState(); Context->Flush(); Context->Release(); Context = null; }
        if (Device is not null) { Device->Release(); Device = null; }
    }
}
