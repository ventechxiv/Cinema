namespace Cinema.Capture;

/// <summary>Logs go to stderr; the plugin forwards them into the Dalamud log.</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        lock (Gate)
            Console.Error.WriteLine($"{level} {message}");
    }
}
