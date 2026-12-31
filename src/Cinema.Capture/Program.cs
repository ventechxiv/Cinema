using Cinema.Capture;
using Cinema.Shared.Ipc;

// Cinema.Capture is only started by the Cinema plugin. It never captures anything on its own:
// capture begins only when the plugin sends StartCapture after the user picks a source and consents.
//   Cinema.Capture --pipe <name> --token <hex> --parent <pid>

string? pipe = null, token = null;
var parent = 0;
for (var i = 0; i + 1 < args.Length; i += 2)
{
    switch (args[i])
    {
        case "--pipe": pipe = args[i + 1]; break;
        case "--token": token = args[i + 1]; break;
        case "--parent": int.TryParse(args[i + 1], out parent); break;
    }
}

if (pipe is null || !pipe.StartsWith("Cinema_", StringComparison.Ordinal) || pipe.Length > 96
    || token is null || !IpcValidator.IsToken(token) || parent <= 0)
{
    Console.Error.WriteLine("Cinema.Capture is started by the KittyCast plugin and cannot be run on its own.");
    return 2;
}

// A99: the companion's version (shared with the plugin through Directory.Build.props), for logs from testers.
var version = typeof(CompanionHost).Assembly.GetName().Version?.ToString() ?? "unknown";
Log.Info($"Cinema.Capture {version} starting.");

try
{
    int code;
    var exitClock = System.Diagnostics.Stopwatch.StartNew();
    await using (var host = new CompanionHost(pipe, token, parent))
    {
        code = await host.RunAsync();
        Log.Info($"Run loop ended at {DateTime.UtcNow:HH:mm:ss.fff}; cleaning up.");
        exitClock.Restart();
    }
    Log.Info($"Cleanup took {exitClock.ElapsedMilliseconds} ms; exiting at {DateTime.UtcNow:HH:mm:ss.fff}.");
    Log.Flush(1000);
    return code;
}
catch (OperationCanceledException)
{
    Log.Flush(1000);
    return 0;
}
catch (Exception ex)
{
    Log.Error($"Fatal: {ex}");
    Log.Flush(1000);
    return 1;
}
