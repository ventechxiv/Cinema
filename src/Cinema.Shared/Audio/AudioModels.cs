namespace Cinema.Shared.Audio;

/// <summary>What the companion records alongside the picture. Resolved by the plugin before sending.</summary>
public enum AudioCaptureMode
{
    /// <summary>No source audio (the microphone is separate).</summary>
    Off,
    /// <summary>Everything the PC plays except FFXIV and Cinema (process-loopback exclude mode on the game's process tree).</summary>
    Desktop,
    /// <summary>The application that owns the captured window (window sources only).</summary>
    CapturedWindow,
    /// <summary>One application chosen by process id.</summary>
    Application,
}

/// <param name="ProcessId">Target for <see cref="AudioCaptureMode.Application"/>; 0 otherwise.</param>
/// <param name="Volume">Linear gain 0..<see cref="AudioLimits.MaxVolume"/>.</param>
/// <param name="MicEnabled">Only ever true after the user consented to the microphone separately.</param>
/// <param name="MicDeviceId">Windows endpoint id; null = the default recording device.</param>
/// <param name="TalkOver">A109: while the microphone is heard, the source is turned down by <paramref name="TalkOverDepthDb"/>.</param>
/// <param name="TalkOverDepthDb">A109: 6–18 dB.</param>
/// <param name="MicNoiseSuppression">A108: noise suppression on the microphone only (Radio); the source is never processed.</param>
public sealed record AudioOptions(
    AudioCaptureMode Mode,
    int ProcessId,
    float Volume,
    bool Muted,
    bool MicEnabled,
    string? MicDeviceId,
    float MicVolume,
    bool MicMuted,
    bool TalkOver = false,
    float TalkOverDepthDb = 12f,
    bool MicNoiseSuppression = false)
{
    public static AudioOptions Off { get; } = new(AudioCaptureMode.Off, 0, 1f, false, false, null, 1f, false);

    public bool IsSilent => Mode == AudioCaptureMode.Off && !MicEnabled;
}

/// <summary>An application that currently has an audio session.</summary>
public sealed record AudioAppInfo(int ProcessId, string ProcessName, bool IsPlaying, bool IsGame);

/// <summary>A recording device (microphone).</summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

/// <summary>Level of one input over the last reporting interval, after volume/mute.</summary>
public sealed record AudioMeterReading(float PeakDb, float RmsDb, bool Active)
{
    public static AudioMeterReading Silent { get; } = new(AudioLimits.FloorDb, AudioLimits.FloorDb, false);
}

public static class AudioLimits
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    /// <summary>Mixer frame: 10 ms, the frame size WebRTC/LiveKit audio sources take.</summary>
    public const int FrameMs = 10;
    public const int FrameSamplesPerChannel = SampleRate * FrameMs / 1000;
    public const int FrameSamples = FrameSamplesPerChannel * Channels;

    public const float MaxVolume = 2f;
    public const float FloorDb = -100f;
    public const int MaxApps = 128;
    public const int MaxDevices = 64;

    /// <summary>dBFS, clamped to [FloorDb, 0] (a boosted input above full scale reads 0 and clips in the mix).</summary>
    public static float ToDb(double linear) => !double.IsFinite(linear) || linear <= 1e-5 ? FloorDb : (float)Math.Clamp(20 * Math.Log10(linear), FloorDb, 0);
}
