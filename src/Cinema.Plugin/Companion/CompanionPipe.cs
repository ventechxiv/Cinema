using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Cinema.Plugin.Companion;

/// <summary>
/// Pipe creation and peer check for the plugin ↔ companion link. Shared (linked) with
/// tools/Cinema.CaptureProbe so the probe exercises exactly the plugin's pipe setup.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CompanionPipe
{
    private const int BufferBytes = 64 * 1024;

    /// <summary>A single-instance pipe that only the current Windows user can open.</summary>
    public static NamedPipeServerStream Create(string name)
    {
        var security = new PipeSecurity();
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("No Windows user SID.");
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            // .NET rejects CurrentUserOnly together with an explicit ACL; the ACL already limits access to this user.
            // Real buffers (not 0): with 0, every write waits for the peer to read, so two sides that both
            // write before reading deadlock (seen in the probe when the hotkey warning crossed a request).
            PipeOptions.Asynchronous, BufferBytes, BufferBytes, security);
    }

    /// <summary>True if the connected client is the process we launched.</summary>
    public static bool ClientIs(NamedPipeServerStream pipe, int processId) =>
        GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid) && pid == (uint)processId;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(nint pipe, out uint clientProcessId);
}
