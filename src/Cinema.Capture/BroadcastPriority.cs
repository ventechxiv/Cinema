using System.ComponentModel;
using System.Diagnostics;

namespace Cinema.Capture;

/// <summary>
/// A131: while a sound-only broadcast runs, this process gets "Above normal" priority, so its encoder and
/// network threads get their turn on a busy PC. It uses about a tenth of one core then, so the game keeps its
/// time. A priority the player set themselves is left alone, and Normal comes back afterwards.
/// </summary>
internal sealed class BroadcastPriority : IDisposable
{
    private bool raised;

    public BroadcastPriority()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            if (me.PriorityClass != ProcessPriorityClass.Normal) return;
            me.PriorityClass = ProcessPriorityClass.AboveNormal;
            raised = true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            Log.Warn($"Could not raise the priority for the broadcast ({ex.Message}).");
        }
    }

    public void Dispose()
    {
        if (!raised) return;
        raised = false;
        try
        {
            using var me = Process.GetCurrentProcess();
            if (me.PriorityClass == ProcessPriorityClass.AboveNormal) me.PriorityClass = ProcessPriorityClass.Normal;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            Log.Warn($"Could not set the priority back ({ex.Message}).");
        }
    }
}
