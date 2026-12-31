using System.Collections.Concurrent;

namespace Cinema.Capture;

/// <summary>
/// Logs go to stderr; the plugin forwards them into the Dalamud log. A150: written by a thread of its own. The game reads
/// them, and while it hangs a full pipe held up whoever logged, for example the emergency stop.
/// </summary>
internal static class Log
{
    private static readonly BlockingCollection<string> Lines = new(4096);
    private static int waiting; // lines not written yet

    static Log() => new Thread(WriteLoop) { IsBackground = true, Name = "KittyCast log" }.Start();

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        Interlocked.Increment(ref waiting);
        if (!Lines.TryAdd($"{level} {message}")) Interlocked.Decrement(ref waiting); // nobody reads: losing a line beats waiting
    }

    private static void WriteLoop()
    {
        foreach (var line in Lines.GetConsumingEnumerable())
        {
            try { Console.Error.WriteLine(line); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } // the game is gone
            Interlocked.Decrement(ref waiting);
        }
    }

    /// <summary>Gives the last lines a moment to get out before the process ends.</summary>
    public static void Flush(int milliseconds) => SpinWait.SpinUntil(() => Volatile.Read(ref waiting) == 0, milliseconds);
}
