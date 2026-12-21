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
