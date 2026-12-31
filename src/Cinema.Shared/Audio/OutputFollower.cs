namespace Cinema.Shared.Audio;

/// <summary>
/// A141: when watched sound must (re)open its output: nothing is playing (the headset was unplugged, or no device was there),
/// or Windows' default device changed. Pure logic; the caller asks about once a second.
/// </summary>
public sealed class OutputFollower
{
    /// <summary>A device that refuses to open is tried again after this long.</summary>
    public const long RetryMs = 2000;

    private string? openedFor;
    private string? triedFor;
    private long triedAt;

    /// <param name="playing">The current output is running.</param>
    /// <param name="defaultDevice">The id of Windows' default output, or null when there is none.</param>
    public bool ShouldOpen(bool playing, string? defaultDevice, long nowMs)
    {
        if (defaultDevice is null) return false;                      // nothing to play on; keep what there is
        if (playing && defaultDevice == openedFor) return false;
        if (defaultDevice == triedFor && nowMs - triedAt < RetryMs) return false;
        (triedFor, triedAt) = (defaultDevice, nowMs);
        return true;
    }

    public void Opened(string device) => openedFor = device;
}
