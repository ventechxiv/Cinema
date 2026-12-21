namespace Cinema.Shared.Audio;

/// <summary>A128: names people know for applications in the sound lists, and which of them are web browsers.</summary>
public static class AppNames
{
    private static readonly Dictionary<string, string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedge"] = "Microsoft Edge",
        ["chrome"] = "Google Chrome",
        ["firefox"] = "Firefox",
        ["brave"] = "Brave",
        ["opera"] = "Opera",
        ["vivaldi"] = "Vivaldi",
        ["zen"] = "Zen Browser",
        ["librewolf"] = "LibreWolf",
        ["waterfox"] = "Waterfox",
        ["chromium"] = "Chromium",
        ["arc"] = "Arc",
    };

    /// <summary>Process names of the browsers listed even before they play anything.</summary>
    public static IReadOnlyCollection<string> BrowserProcesses => Browsers.Keys;

    public static bool IsBrowser(string? processName) => processName is not null && Browsers.ContainsKey(processName);

    /// <summary>"msedge" → "Microsoft Edge"; anything unknown keeps its own name.</summary>
    public static string Label(string processName) => Browsers.TryGetValue(processName, out var name) ? name : processName;

    /// <summary>List order: playing first, then browsers, then by the name shown.</summary>
    public static IEnumerable<AudioAppInfo> Order(IEnumerable<AudioAppInfo> apps) =>
        apps.OrderByDescending(a => a.IsPlaying).ThenByDescending(a => IsBrowser(a.ProcessName)).ThenBy(a => Label(a.ProcessName), StringComparer.OrdinalIgnoreCase);
}
