using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Cinema.Capture;

/// <summary>
/// System-wide emergency stop (Ctrl+Shift+F12 by default) that works even when FFXIV is not
/// focused. Runs its own message loop thread.
/// </summary>
internal sealed unsafe class EmergencyHotkey : IDisposable
{
    private const int HotkeyId = 0xC1E;
    private readonly Thread thread;
    private readonly TaskCompletionSource<bool> registered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private uint threadId;

    public EmergencyHotkey(Action onPressed)
    {
        thread = new Thread(() => Run(onPressed)) { IsBackground = true, Name = "KittyCast emergency hotkey" };
        thread.Start();
    }

    /// <summary>True when the hotkey was registered (false if another app owns it).</summary>
    public Task<bool> Registered => registered.Task;

    private void Run(Action onPressed)
    {
        threadId = Win32.GetCurrentThreadId();
        MSG msg;
        // Make sure the thread has a message queue before anyone posts WM_QUIT.
        Win32.PeekMessageW(&msg, HWND.NULL, 0, 0, PM.PM_NOREMOVE);
        var ok = Win32.RegisterHotKey(HWND.NULL, HotkeyId, MOD.MOD_CONTROL | MOD.MOD_SHIFT | MOD.MOD_NOREPEAT, VK.VK_F12);
        registered.TrySetResult(ok);
        try
        {
            while (Win32.GetMessageW(&msg, HWND.NULL, 0, 0) > 0)
            {
                if (msg.message == WM.WM_HOTKEY && (int)msg.wParam == HotkeyId)
                    onPressed();
            }
        }
        finally
        {
            if (ok) Win32.UnregisterHotKey(HWND.NULL, HotkeyId);
        }
    }

    public void Dispose()
    {
        if (threadId != 0)
            Win32.PostThreadMessageW(threadId, WM.WM_QUIT, 0, 0);
        thread.Join(TimeSpan.FromSeconds(2));
    }
}
