using System.Globalization;
using System.Numerics;

namespace Cinema.Plugin.UI;

/// <summary>
/// A115: every KittyCast colour lives here (the ImGui side is in ThemeStyle.cs). No ImGui in this file, so the
/// unit tests can compile it and check that every text/background pair is at least 4.5:1.
/// </summary>
internal static partial class Theme
{
    // The approved palette.
    public static readonly Vector4 Window = Hex("1E1B2E");
    public static readonly Vector4 Panel = Hex("2A2540");
    public static readonly Vector4 Border = Hex("3A3358");
    public static readonly Vector4 BorderStrong = Hex("4A4270");
    public static readonly Vector4 Text = Hex("FFF4E8");
    public static readonly Vector4 Muted = Hex("CFC6EA");
    public static readonly Vector4 Pink = Hex("F7A8C8");
    public static readonly Vector4 Lavender = Hex("C9B6F2");
    public static readonly Vector4 Mint = Hex("A8E6CF");
    public static readonly Vector4 Blue = Hex("A7D8F5");
    public static readonly Vector4 Butter = Hex("FFE29A");
    public static readonly Vector4 Coral = Hex("FF6B7A");

    // What they mean.
    public static readonly Vector4 DarkText = Window;   // on pink, lavender, mint and coral
    public static readonly Vector4 Accent = Pink;       // headings
    public static readonly Vector4 Live = Coral;        // ON AIR, capturing, errors
    public static readonly Vector4 Good = Mint;         // live rooms, joined, working
    public static readonly Vector4 Info = Blue;
    public static readonly Vector4 Warn = Butter;

    // Shades of the palette for hovered and pressed controls and for slider handles.
    public static readonly Vector4 PinkHover = Hex("FBC6DB");
    public static readonly Vector4 PinkPressed = Hex("E491B3");
    public static readonly Vector4 LavenderHover = Hex("DCCFF8");
    public static readonly Vector4 LavenderPressed = Hex("B5A0E2");
    public static readonly Vector4 CoralHover = Hex("FF8C98");
    public static readonly Vector4 CoralPressed = Hex("EC5A6A");
    public static readonly Vector4 Pressed = Hex("564D82");
    public static readonly Vector4 Grab = Hex("6F62A6");    // a slider's value is written over its handle
    public static readonly Vector4 PreviewBg = Hex("14121F");
    /// <summary>Behind text that lies on top of a picture.</summary>
    public static readonly Vector4 Scrim = Window with { W = 0.92f };

    /// <summary>A80: bright, distinct colours for people's names.</summary>
    public static readonly Vector4[] NameColours =
    [
        new(1.00f, 0.55f, 0.55f, 1f), // coral
        new(1.00f, 0.75f, 0.35f, 1f), // amber
        new(0.95f, 0.92f, 0.45f, 1f), // lemon
        new(0.55f, 0.92f, 0.50f, 1f), // green
        new(0.40f, 0.90f, 0.85f, 1f), // teal
        new(0.50f, 0.75f, 1.00f, 1f), // sky
        new(0.72f, 0.62f, 1.00f, 1f), // lavender
        new(1.00f, 0.60f, 0.90f, 1f), // pink
    ];

    /// <summary>Every text/background pair the windows use. Add a pair here when a new one is drawn.</summary>
    public static IEnumerable<(string Name, Vector4 Fg, Vector4 Bg)> TextPairs()
    {
        foreach (var (bgName, bg) in new[] { ("window", Window), ("panel", Panel), ("picture area", PreviewBg) })
        {
            yield return ("text on " + bgName, Text, bg);
            yield return ("muted on " + bgName, Muted, bg);
            yield return ("pink on " + bgName, Pink, bg);
            yield return ("mint on " + bgName, Mint, bg);
            yield return ("blue on " + bgName, Blue, bg);
            yield return ("butter on " + bgName, Butter, bg);
            yield return ("coral on " + bgName, Coral, bg);
            for (var i = 0; i < NameColours.Length; i++) yield return ($"name {i} on {bgName}", NameColours[i], bg);
        }
        foreach (var (bgName, bg) in new[] { ("frame", Border), ("hovered frame", BorderStrong), ("pressed frame", Pressed), ("slider handle", Grab) })
            yield return ("text on " + bgName, Text, bg);
        yield return ("hint on frame", Muted, Border);
        foreach (var (bgName, bg) in new[]
                 {
                     ("pink", Pink), ("pink hovered", PinkHover), ("pink pressed", PinkPressed),
                     ("lavender", Lavender), ("lavender hovered", LavenderHover), ("lavender pressed", LavenderPressed),
                     ("coral", Coral), ("coral hovered", CoralHover), ("coral pressed", CoralPressed), ("mint", Mint),
                 })
            yield return ("dark text on " + bgName, DarkText, bg);
        // Worst case: a white picture behind the scrim.
        var scrimOnWhite = Vector4.Lerp(Vector4.One, Scrim, Scrim.W) with { W = 1f };
        yield return ("coral over a picture", Coral, scrimOnWhite);
        yield return ("muted over a picture", Muted, scrimOnWhite);
    }

    /// <summary>WCAG contrast ratio of two opaque colours (1–21).</summary>
    public static float Contrast(Vector4 a, Vector4 b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (MathF.Max(x, y) + 0.05f) / (MathF.Min(x, y) + 0.05f);
    }

    private static float Luminance(Vector4 c)
    {
        static float Lin(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        return 0.2126f * Lin(c.X) + 0.7152f * Lin(c.Y) + 0.0722f * Lin(c.Z);
    }

    private static Vector4 Hex(string rgb)
    {
        var v = uint.Parse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new Vector4((v >> 16 & 0xFF) / 255f, (v >> 8 & 0xFF) / 255f, (v & 0xFF) / 255f, 1f);
    }

    public static string FormatDuration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
}
