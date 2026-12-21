namespace Cinema.Shared.Audio;

/// <summary>A108: Radio sound quality presets (Opus, 48 kHz stereo).</summary>
public enum RadioQuality
{
    Standard,
    High,
    Studio,
}

/// <summary>
/// A108: settings for Radio's audio-only broadcasts. Music is captured as 48 kHz stereo and sent as Opus at a fixed maximum
/// bitrate, with DTX (silence suppression) off, because it can clip quiet passages, and RED (a copy of the packet
/// before in each packet) on, so a single lost packet is not heard. RED doubles the rate; A121: the player can turn it off. Echo cancellation, noise suppression and gain control are not applied to the
/// music (LiveKit's AudioSource has no such options; the probe checks that nothing is applied).
/// A113: listeners get mono: LiveKit's SDK does not ask the server for stereo when publishing.
/// </summary>
public static class RadioAudio
{
    public const bool Dtx = false;
    public const int MinBitrateKbps = 32;
    public const int MaxBitrateKbps = 510; // Opus' maximum

    /// <summary>Per-listener overhead on top of the Opus bitrate(s): RTP/UDP/IP headers at 50 packets a second, rounded up.
    /// Measured with RTP headers: 96/128/160 = 105/137/169 kbps with RED off and 203/267/331 with it on; IP and UDP add about 11.</summary>
    public const int OverheadKbps = 24;

    public static int BitrateKbps(RadioQuality quality) => quality switch
    {
        RadioQuality.High => 128,
        RadioQuality.Studio => 160,
        _ => 96,
    };

    public static string Label(RadioQuality quality) => quality switch
    {
        RadioQuality.High => "High (128 kbps)",
        RadioQuality.Studio => "Studio (160 kbps)",
        _ => "Standard (96 kbps)",
    };

    /// <summary>A121: what one listener costs the host's upload, headers included. RED sends every packet twice.</summary>
    public static int PerListenerKbps(RadioQuality quality, bool red) => BitrateKbps(quality) * (red ? 2 : 1) + OverheadKbps;

    /// <summary>
    /// How many listeners an upload speed carries when the server runs on this PC (each listener is sent its
    /// own copy). Keeps a fifth of the upload free for everything else. 0 when the speed is unknown or too low.
    /// </summary>
    public static int ListenersFor(double uploadMbps, RadioQuality quality, bool red)
    {
        if (!double.IsFinite(uploadMbps) || uploadMbps <= 0) return 0;
        var usable = uploadMbps * 1000 * 0.8;
        return (int)Math.Floor(usable / PerListenerKbps(quality, red));
    }

    /// <summary>
    /// A110: what a Radio session records. <paramref name="choice"/> is Desktop (everything except FFXIV and KittyCast),
    /// Application, or Off (microphone only); Automatic means Desktop (there is no window to match).
    /// <paramref name="problem"/> explains when the choice cannot be honoured; nothing broader is used instead.
    /// </summary>
    public static AudioOptions Resolve(RadioPreferences p, IReadOnlyList<AudioAppInfo> apps, out string? problem)
    {
        var basic = AudioResolver.Resolve(
            new AudioPreferences(p.Choice == AudioChoice.Automatic ? AudioChoice.Desktop : p.Choice, p.ApplicationName, p.Volume, p.Muted,
                p.MicOn, p.MicDeviceId, p.MicVolume, p.MicMuted),
            null, apps, out problem);
        var depth = float.IsFinite(p.TalkOverDepthDb) ? Math.Clamp(p.TalkOverDepthDb, Ducker.MinDepthDb, Ducker.MaxDepthDb) : Ducker.DefaultDepthDb;
        if (problem is null && basic.IsSilent) problem = "Choose desktop audio or an application, or turn on the microphone.";
        // Talk-over and noise suppression only mean something with the microphone on.
        return basic with { TalkOver = p.TalkOver && p.MicOn, TalkOverDepthDb = depth, MicNoiseSuppression = p.MicNoiseSuppression && p.MicOn };
    }

    /// <summary>A110: the label on the capture indicator ("Capturing audio: …").</summary>
    public static string Describe(AudioOptions o, IReadOnlyList<AudioAppInfo> apps)
    {
        var source = o.Mode switch
        {
            AudioCaptureMode.Desktop => "desktop audio",
            AudioCaptureMode.Application => apps.FirstOrDefault(a => a.ProcessId == o.ProcessId) is { } app ? AppNames.Label(app.ProcessName) : "an application",
            _ => null,
        };
        return source is null ? (o.MicEnabled ? "microphone" : "nothing") : o.MicEnabled ? source + " + microphone" : source;
    }
}

/// <summary>A110: the player's Radio settings (plugin side). The microphone is never saved on.</summary>
public sealed record RadioPreferences(
    AudioChoice Choice,
    string? ApplicationName,
    float Volume,
    bool Muted,
    bool MicOn,
    string? MicDeviceId,
    float MicVolume,
    bool MicMuted,
    bool TalkOver,
    float TalkOverDepthDb,
    bool MicNoiseSuppression);

/// <summary>A114: sound settings for video broadcasts (screen sharing): a fixed 96 kbps cap (listeners get mono, A113), DTX off
/// and RED on (each packet carries a copy of the one before, so a single lost packet is not heard; doubles the rate).</summary>
public static class BroadcastAudio
{
    public const int VideoBitrateKbps = 96;
    public const bool VideoDtx = false;
    public const bool VideoRed = true;
}
