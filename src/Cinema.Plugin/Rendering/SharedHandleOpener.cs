using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Cinema.Plugin.Rendering;

/// <summary>
/// A69 fallback for opening the companion's shared texture: duplicates its NT handle out of the companion
/// process (which the plugin started, so it holds full access to it) and opens that. Needs no name lookup and
/// no access check on the texture itself. No Dalamud dependencies, so the probe runs this same code.
/// </summary>
internal static unsafe class SharedHandleOpener
{
    private const int NoHandle = unchecked((int)0x80070006); // E_HANDLE

    /// <returns>An HRESULT. On success <paramref name="texture"/> holds a reference the caller releases.</returns>
    public static int Open(ID3D11Device1* device1, nint companionProcess, long remoteHandle, out ID3D11Texture2D* texture)
    {
        texture = null;
        if (remoteHandle == 0 || companionProcess == 0) return NoHandle;
        HANDLE local;
        if (Win32.DuplicateHandle((HANDLE)companionProcess, (HANDLE)(nint)remoteHandle, Win32.GetCurrentProcess(), &local, 0, BOOL.FALSE, Win32.DUPLICATE_SAME_ACCESS) == BOOL.FALSE)
            return Marshal.GetHRForLastWin32Error();
        try
        {
            ID3D11Texture2D* opened;
            var hr = device1->OpenSharedResource1(local, Win32.__uuidof<ID3D11Texture2D>(), (void**)&opened);
            if (hr >= 0) texture = opened;
            return hr;
        }
        finally
        {
            Win32.CloseHandle(local);
        }
    }
}
