using System.Runtime.InteropServices;

namespace Cinema.Capture;

/// <summary>A110: the parent of a process (ProcessBasicInformation.InheritedFromUniqueProcessId), or 0 when unknown.</summary>
internal static partial class ParentProcessId
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint ExitStatus;
        public nint PebBaseAddress;
        public nint AffinityMask;
        public nint BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(nint process, int infoClass, out ProcessBasicInformation info, int size, out int returned);

    /// <summary>
    /// A128: the first process of a program that runs as several with the same name. Browsers play sound from a helper
    /// process that comes and goes; capturing the main one covers all its helpers, also ones started later.
    /// </summary>
    public static int MainProcessOf(int processId)
    {
        try
        {
            using var first = System.Diagnostics.Process.GetProcessById(processId);
            var (current, name, started) = (processId, first.ProcessName, first.StartTime);
            for (var i = 0; i < 16; i++)
            {
                var parentId = Of(current);
                if (parentId <= 0) break;
                using var parent = System.Diagnostics.Process.GetProcessById(parentId); // throws when it has exited
                // A parent that started later is another program that got the old parent's id.
                if (!string.Equals(parent.ProcessName, name, StringComparison.OrdinalIgnoreCase) || parent.StartTime > started) break;
                (current, started) = (parentId, parent.StartTime);
                processId = current;
            }
        }
        catch (Exception)
        {
            // Exited or not readable: the furthest one found so far.
        }
        return processId;
    }

    public static int Of(int processId)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(processId);
            var status = NtQueryInformationProcess(p.Handle, 0, out var info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
            return status == 0 ? (int)info.InheritedFromUniqueProcessId : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
