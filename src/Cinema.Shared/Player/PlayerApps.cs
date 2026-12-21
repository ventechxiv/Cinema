using Cinema.Shared.Audio;

namespace Cinema.Shared.Player;

/// <summary>A129: which media session belongs to which program, and what to call it.</summary>
public static class PlayerApps
{
    /// <summary>Programs whose AppUserModelId doesn't start with their process name.</summary>
    private static readonly (string Process, string IdStart)[] Aliases =
    [
        ("firefox", "308046B0AF4A39CB"), // Firefox names itself after its install folder: 64-bit,
        ("firefox", "E7CF176E110C211B"), // and 32-bit
        ("opera", "OperaSoftware"),
    ];

    /// <param name="packagedId">The process's own AppUserModelId when it is a Store app, else null.</param>
    public static bool BelongsTo(string appId, string? processName, string? packagedId = null)
    {
        if (packagedId is { Length: > 0 }) return string.Equals(appId, packagedId, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(processName)) return false;
        return string.Equals(FileName(appId), processName, StringComparison.OrdinalIgnoreCase)
            || StartsWithWord(appId, processName)
            || Aliases.Any(a => a.Process.Equals(processName, StringComparison.OrdinalIgnoreCase) && appId.StartsWith(a.IdStart, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"Spotify.exe" → "Spotify", "MSEdge" → "Microsoft Edge", "SpotifyAB.SpotifyMusic_zpdn!Spotify" → "Spotify".</summary>
    public static string Label(string appId)
    {
        foreach (var browser in AppNames.BrowserProcesses)
            if (BelongsTo(appId, browser)) return AppNames.Label(browser);
        var name = FileName(appId);
        var bang = name.IndexOf('!');
        if (bang >= 0)
        {
            var entry = name[(bang + 1)..];
            var family = name[..bang].Split('_')[0];
            // Store apps often call their entry point just "App": the package's own name says more.
            name = entry.Length == 0 || entry.Equals("App", StringComparison.OrdinalIgnoreCase) || entry.Contains('.')
                ? family[(family.LastIndexOf('.') + 1)..]
                : entry;
        }
        return PlayerText.Clean(name, PlayerLimits.MaxNameLength) ?? "Unknown app";
    }

    private static string FileName(string appId)
    {
        var name = appId[(appId.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static bool StartsWithWord(string text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase) && text.Length > word.Length && !char.IsLetterOrDigit(text[word.Length]);

    /// <summary>One media session, as far as choosing between them goes.</summary>
    public readonly record struct Candidate(string Id, bool Captured, bool Current, bool Playing);

    /// <summary>
    /// The session to control: the player's own choice while it is there, else the captured app's, else Windows'
    /// current one, else any. Returns its index, or -1.
    /// </summary>
    public static int Pick(IReadOnlyList<Candidate> sessions, string? chosenId)
    {
        var best = -1;
        var bestRank = -1;
        for (var i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            var rank = (chosenId is not null && s.Id == chosenId ? 8 : 0) + (s.Captured ? 4 : 0);
            // Between one app's own sessions the playing one wins; otherwise Windows' choice stands.
            rank += rank > 0 ? (s.Playing ? 2 : 0) + (s.Current ? 1 : 0) : (s.Current ? 2 : 0) + (s.Playing ? 1 : 0);
            if (rank > bestRank) (best, bestRank) = (i, rank);
        }
        return best;
    }
}
