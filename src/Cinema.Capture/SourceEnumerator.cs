using System.Diagnostics;
using System.Runtime.InteropServices;
using Cinema.Shared.Capture;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Cinema.Capture;

/// <summary>Enumerates monitors and capturable top-level windows.</summary>
internal static unsafe class SourceEnumerator
{
    private const string MonitorPrefix = "monitor:";
    private const string WindowPrefix = "window:";

    public static List<CaptureSourceInfo> Enumerate(int gameProcessId)
    {
        var result = new List<CaptureSourceInfo>();
        result.AddRange(EnumerateMonitors());
        result.AddRange(EnumerateWindows(gameProcessId));
        return result;
    }

    // ---- monitors ----

    private sealed class MonitorCollector
    {
        public readonly List<(HMONITOR Handle, string Device, RECT Bounds, bool Primary)> Items = [];
    }

    public static List<CaptureSourceInfo> EnumerateMonitors()
    {
        var collector = new MonitorCollector();
        var handle = GCHandle.Alloc(collector);
        try
        {
            EnumDisplayMonitors(HDC.NULL, null, &MonitorCallback, (LPARAM)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        var list = new List<CaptureSourceInfo>();
        var index = 1;
        foreach (var m in collector.Items)
        {
            var w = m.Bounds.right - m.Bounds.left;
            var h = m.Bounds.bottom - m.Bounds.top;
            var label = $"Monitor {index}" + (m.Primary ? " (primary)" : "") + $" · {w}×{h}";
            list.Add(new CaptureSourceInfo(MonitorPrefix + SanitizeDevice(m.Device), CaptureSourceKind.Monitor, label, null, w, h, m.Primary, false));
            index++;
        }
        return list;
    }

    [UnmanagedCallersOnly]
    private static BOOL MonitorCallback(HMONITOR monitor, HDC hdc, RECT* rect, LPARAM data)
    {
        var collector = (MonitorCollector)GCHandle.FromIntPtr(data).Target!;
        MONITORINFOEXW info = default;
        info.Base.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (GetMonitorInfoW(monitor, (MONITORINFO*)&info))
        {
            var device = new string(&info.szDevice.e0).TrimEnd('\0');
            collector.Items.Add((monitor, device, info.Base.rcMonitor, (info.Base.dwFlags & MONITORINFOF_PRIMARY) != 0));
        }
        return BOOL.TRUE;
    }

    /// <summary>"\.\DISPLAY1" → "DISPLAY1".</summary>
    private static string SanitizeDevice(string device) =>
        new(device.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());

    public static HMONITOR? FindMonitor(string sourceId)
    {
        if (!sourceId.StartsWith(MonitorPrefix, StringComparison.Ordinal)) return null;
        var wanted = sourceId[MonitorPrefix.Length..];
        var collector = new MonitorCollector();
        var handle = GCHandle.Alloc(collector);
        try
        {
            EnumDisplayMonitors(HDC.NULL, null, &MonitorCallback, (LPARAM)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        foreach (var m in collector.Items)
            if (SanitizeDevice(m.Device) == wanted)
                return m.Handle;
        return null;
    }

    // ---- windows ----

    private sealed class WindowCollector
    {
        public readonly List<HWND> Items = [];
    }

    public static List<CaptureSourceInfo> EnumerateWindows(int gameProcessId)
    {
        var collector = new WindowCollector();
        var handle = GCHandle.Alloc(collector);
        try
        {
            EnumWindows(&WindowCallback, (LPARAM)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        var self = Environment.ProcessId;
        var list = new List<CaptureSourceInfo>();
        foreach (var hwnd in collector.Items)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, &pid);
            if (pid == self) continue;
            var title = GetTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) continue;
            RECT rect;
            GetClientRect(hwnd, &rect);
            var w = rect.right - rect.left;
            var h = rect.bottom - rect.top;
            if (w < CaptureLimits.MinDimension || h < CaptureLimits.MinDimension) continue;
            var processName = TryGetProcessName((int)pid);
            if (title.Length > 200) title = title[..200] + "…";
            list.Add(new CaptureSourceInfo(WindowPrefix + ((nint)hwnd.Value).ToString("X"), CaptureSourceKind.Window, title, processName,
                w, h, false, pid == gameProcessId));
        }
        return list;
    }

    [UnmanagedCallersOnly]
    private static BOOL WindowCallback(HWND hwnd, LPARAM data)
    {
        if (!IsCapturable(hwnd)) return BOOL.TRUE;
        var collector = (WindowCollector)GCHandle.FromIntPtr(data).Target!;
        collector.Items.Add(hwnd);
        return BOOL.TRUE;
    }

    private static bool IsCapturable(HWND hwnd)
    {
        if (!IsWindowVisible(hwnd)) return false;
        if (GetAncestor(hwnd, GA.GA_ROOT) != hwnd) return false;
        if (GetWindow(hwnd, GW_OWNER) != HWND.NULL) return false;
        var exStyle = GetWindowLongPtrW(hwnd, GWL.GWL_EXSTYLE);
        if ((exStyle & WS.WS_EX_TOOLWINDOW) != 0) return false;
        int cloaked = 0;
        if (DwmGetWindowAttribute(hwnd, (uint)DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)) >= 0 && cloaked != 0) return false;
        return true;
    }

    private static string GetTitle(HWND hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return "";
        length = Math.Min(length, 1024);
        var buffer = stackalloc char[length + 1];
        var n = GetWindowTextW(hwnd, buffer, length + 1);
        return new string(buffer, 0, n);
    }

    private static string? TryGetProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static HWND? FindWindow(string sourceId)
    {
        if (!sourceId.StartsWith(WindowPrefix, StringComparison.Ordinal)) return null;
        if (!long.TryParse(sourceId[WindowPrefix.Length..], System.Globalization.NumberStyles.HexNumber, null, out var value)) return null;
        var hwnd = (HWND)(nint)value;
        return IsWindow(hwnd) && IsCapturable(hwnd) ? hwnd : null;
    }

    /// <summary>Process that owns a capturable window source, or 0.</summary>
    public static int ProcessIdOf(string sourceId)
    {
        if (FindWindow(sourceId) is not { } hwnd) return 0;
        uint pid = 0;
        GetWindowThreadProcessId(hwnd, &pid);
        return (int)pid;
    }
}
