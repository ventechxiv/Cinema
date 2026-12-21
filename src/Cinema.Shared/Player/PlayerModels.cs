using System.Globalization;
using System.Text;

namespace Cinema.Shared.Player;

/// <summary>A129: the buttons of the media player window.</summary>
public enum PlayerButton { Play, Pause, PlayPause, Next, Previous }

public enum PlayerPlayState { Stopped, Playing, Paused }

/// <summary>An app in Windows' media controls. <paramref name="Id"/> is Windows' own name for it (its AppUserModelId).</summary>
public sealed record PlayerApp(string Id, string Name);

public static class PlayerLimits
{
    public const int MaxApps = 12;
    public const int MaxIdLength = 512;
    public const int MaxNameLength = 64;
    /// <summary>Title and artist, each (Radio Part 2 sends them to listeners with the same limit).</summary>
    public const int MaxTextLength = 100;

    public static bool IsAppId(string? id) => id is { Length: > 0 and <= MaxIdLength } && !id.Any(char.IsControl);
}

/// <summary>Song titles and app names come from other programs, so they are cleaned before they are sent or drawn.</summary>
public static class PlayerText
{
    /// <summary>One line, no control or invisible formatting characters, at most <paramref name="max"/> long; null when nothing is left.</summary>
    public static string? Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var sb = new StringBuilder(Math.Min(text.Length, max));
        var space = false;
        foreach (var rune in text.EnumerateRunes()) // broken surrogates become U+FFFD
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune)) { space = sb.Length > 0; continue; }
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) continue;
            if (sb.Length + (space ? 1 : 0) + rune.Utf16SequenceLength > max) break;
            if (space) sb.Append(' ');
            space = false;
            sb.Append(rune.ToString());
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    public static bool IsClean(string? text, int max) => text is null || Clean(text, max) == text;
}
