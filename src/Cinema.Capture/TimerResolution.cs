using System.Runtime.InteropServices;

namespace Cinema.Capture;

/// <summary>
/// 1 ms timer resolution while a thread needs short sleeps. Since Windows 10 2004 this affects only
/// this process (not the game or the system), and only while requested.
/// </summary>
internal static partial class TimerResolution
{
    [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static partial uint TimeBeginPeriod(uint periodMs);

    [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static partial uint TimeEndPeriod(uint periodMs);

    public static void Begin() => TimeBeginPeriod(1);

    public static void End() => TimeEndPeriod(1);
}
