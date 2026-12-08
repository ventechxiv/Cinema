using System.Diagnostics;

namespace Cinema.Plugin.Companion;

/// <summary>
/// Builds the companion's start info. Shared (linked) with tools/Cinema.CaptureProbe so the probe
/// launches the companion exactly the way the plugin does.
/// </summary>
internal static class CompanionLaunch
{
    public const string ExeName = "Cinema.Capture.exe";

    /// <summary>
    /// Starts Cinema.Capture.exe through its own apphost, so it shows up as "Cinema.Capture" in Task
    /// Manager (not ".NET Host"). DOTNET_ROOT points the apphost at the runtime XIVLauncher ships for
    /// Dalamud, so players need no separate .NET install.
    /// </summary>
    /// <param name="runtimeRoot">Folder containing dotnet.exe and shared\Microsoft.NETCore.App, or null to use the system runtime.</param>
    public static ProcessStartInfo Build(string captureDir, string? runtimeRoot, string pipeName, string token, int parentPid)
    {
        var psi = new ProcessStartInfo(Path.Combine(captureDir, ExeName))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            WorkingDirectory = captureDir,
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add("--token");
        psi.ArgumentList.Add(token);
        psi.ArgumentList.Add("--parent");
        psi.ArgumentList.Add(parentPid.ToString());

        // Don't let the game's injected-runtime settings leak into the companion.
        foreach (var key in psi.Environment.Keys.ToList())
        {
            if (key.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("COR_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("DALAMUD_", StringComparison.OrdinalIgnoreCase))
                psi.Environment.Remove(key);
        }

        if (runtimeRoot is not null && IsRuntimeRoot(runtimeRoot))
        {
            psi.Environment["DOTNET_ROOT"] = runtimeRoot;
            psi.Environment["DOTNET_ROOT_X64"] = runtimeRoot; // takes precedence over DOTNET_ROOT for x64 apphosts
        }
        return psi;
    }

    /// <summary>The runtime root of the process we're running in (XIVLauncher\runtime inside the game).</summary>
    public static string CurrentRuntimeRoot() =>
        Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

    public static bool IsRuntimeRoot(string dir) =>
        File.Exists(Path.Combine(dir, "dotnet.exe")) && Directory.Exists(Path.Combine(dir, "shared", "Microsoft.NETCore.App"));
}
