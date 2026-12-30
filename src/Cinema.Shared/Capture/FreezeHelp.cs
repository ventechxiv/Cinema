namespace Cinema.Shared.Capture;

/// <summary>A134: what a player can do when the picture froze or a stop hangs, easiest first. Each one works during a freeze.</summary>
public static class FreezeHelp
{
    /// <summary>After this long, "Stopping…" also shows what else to try.</summary>
    public static readonly TimeSpan ShowAfter = TimeSpan.FromSeconds(5);

    public static readonly IReadOnlyList<string> Steps =
    [
        "1. Press Stop in KittyCast (or type /kittycast stop), and stop watching.",
        "2. Still stuck? Press Ctrl+Shift+F12, the emergency stop. It works anywhere.",
        "3. Still stuck? Type /xlplugins, turn KittyCast off, then on again.",
        "These can also end a room you're hosting from this PC. You can start it again afterwards.",
    ];
}
