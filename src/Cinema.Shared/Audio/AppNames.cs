namespace Cinema.Shared.Audio;

/// <summary>A128, A132: names people know for applications in the sound lists, and which are web browsers or music players.</summary>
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

    private static readonly Dictionary<string, string> MusicPlayers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Spotify"] = "Spotify",
        ["AppleMusic"] = "Apple Music",
        ["iTunes"] = "iTunes",
        ["TIDAL"] = "TIDAL",
        ["Deezer"] = "Deezer",
        ["Qobuz"] = "Qobuz",
        ["Amazon Music"] = "Amazon Music",
        ["YouTube Music"] = "YouTube Music",
        ["Plexamp"] = "Plexamp",
        ["Cider"] = "Cider",
        ["foobar2000"] = "foobar2000",
        ["MusicBee"] = "MusicBee",
        ["AIMP"] = "AIMP",
        ["winamp"] = "Winamp",
        ["MediaMonkey"] = "MediaMonkey",
        ["strawberry"] = "Strawberry",
        ["vlc"] = "VLC",
        ["wmplayer"] = "Windows Media Player",
        ["Microsoft.Media.Player"] = "Media Player",
        ["virtualdj"] = "VirtualDJ",
        ["Serato DJ Pro"] = "Serato DJ Pro",
        ["rekordbox"] = "rekordbox",
    };

    /// <summary>A132: process names of the music players listed even before they play anything.</summary>
    public static IReadOnlyCollection<string> MusicPlayerProcesses => MusicPlayers.Keys;

    public static bool IsMusicPlayer(string? processName) => processName is not null && MusicPlayers.ContainsKey(processName);

    /// <summary>Process names of the browsers listed even before they play anything.</summary>
    public static IReadOnlyCollection<string> BrowserProcesses => Browsers.Keys;

    public static bool IsBrowser(string? processName) => processName is not null && Browsers.ContainsKey(processName);

    /// <summary>"msedge" → "Microsoft Edge"; anything unknown keeps its own name.</summary>
    public static string Label(string processName) =>
        Browsers.TryGetValue(processName, out var name) || MusicPlayers.TryGetValue(processName, out name) ? name : processName;

    /// <summary>List order: playing first, then browsers and music players, then by the name shown.</summary>
    public static IEnumerable<AudioAppInfo> Order(IEnumerable<AudioAppInfo> apps) =>
        apps.OrderByDescending(a => a.IsPlaying).ThenByDescending(a => IsBrowser(a.ProcessName) || IsMusicPlayer(a.ProcessName)).ThenBy(a => Label(a.ProcessName), StringComparer.OrdinalIgnoreCase);
}
