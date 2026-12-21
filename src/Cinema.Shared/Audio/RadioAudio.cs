namespace Cinema.Shared.Audio;

/// <summary>A108: Radio sound quality presets (Opus, 48 kHz stereo).</summary>
public enum RadioQuality
{
    Standard,
    High,
    Studio,
}

/// <summary>
/// A108: settings for Radio's audio-only broadcasts. Music is sent as 48 kHz stereo Opus at a fixed maximum
/// bitrate, with DTX (silence suppression) and RED (redundant copies) off: DTX can clip quiet passages and
/// RED doubles the upload. Echo cancellation, noise suppression and gain control are not applied to the
/// music (LiveKit's AudioSource has no such options; the probe checks that nothing is applied).
/// </summary>
public static class RadioAudio
{
    public const bool Dtx = false;
    public const int MinBitrateKbps = 32;
    public const int MaxBitrateKbps = 510; // Opus' maximum
    public const bool Red = false;

    /// <summary>Per-listener overhead on top of the Opus bitrate: RTP/UDP/IP headers at 50 packets a second.</summary>
    public const int OverheadKbps = 24;

    public static int BitrateKbps(RadioQuality quality) => quality switch
    {
        RadioQuality.High => 192,
        RadioQuality.Studio => 256,
        _ => 128,
    };

    public static string Label(RadioQuality quality) => quality switch
    {
        RadioQuality.High => "High (192 kbps)",
        RadioQuality.Studio => "Studio (256 kbps)",
        _ => "Standard (128 kbps)",
    };

    /// <summary>
    /// How many listeners an upload speed carries when the server runs on this PC (each listener is sent its
    /// own copy). Keeps a fifth of the upload free for everything else. 0 when the speed is unknown or too low.
    /// </summary>
    public static int ListenersFor(double uploadMbps, RadioQuality quality)
    {
        if (!double.IsFinite(uploadMbps) || uploadMbps <= 0) return 0;
        var usable = uploadMbps * 1000 * 0.8;
        return (int)Math.Floor(usable / (BitrateKbps(quality) + OverheadKbps));
    }
}
