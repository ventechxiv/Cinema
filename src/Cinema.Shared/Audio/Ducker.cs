namespace Cinema.Shared.Audio;

/// <summary>
/// A109: "Talk-over" ducking. While the microphone is above <see cref="ThresholdDb"/>, the music is turned down
/// by <see cref="DepthDb"/> (6–18 dB); it comes back after the voice stops. The gain moves smoothly (one-pole,
/// <see cref="AttackMs"/> down, <see cref="ReleaseMs"/> up, after <see cref="HoldMs"/> of quiet) so there are no
/// clicks or pumping on short pauses. Works on 10 ms frames; pure logic, unit-tested.
/// </summary>
public sealed class Ducker
{
    public const float MinDepthDb = 6f;
    public const float MaxDepthDb = 18f;
    public const float ThresholdDb = -40f;
    public const float AttackMs = 60f;
    public const float ReleaseMs = 500f;
    public const float HoldMs = 300f;
    public const float DefaultDepthDb = 12f;

    private float depthDb = 12f;
    private float gain = 1f;
    private float quietMs = float.MaxValue;

    public bool Enabled { get; set; }

    /// <summary>How far the music goes down while talking, clamped to 6–18 dB.</summary>
    public float DepthDb
    {
        get => depthDb;
        set => depthDb = float.IsFinite(value) ? Math.Clamp(value, MinDepthDb, MaxDepthDb) : 12f;
    }

    /// <summary>The music gain currently applied (1 = untouched).</summary>
    public float Gain => gain;

    /// <summary>
    /// Advances one frame of <paramref name="frameMs"/> given the microphone's RMS level (dBFS) in it, and returns
    /// the gain to apply to the music at the end of the frame. Off: returns smoothly to 1.
    /// </summary>
    public float Next(float micRmsDb, float frameMs = AudioLimits.FrameMs)
    {
        var talking = Enabled && float.IsFinite(micRmsDb) && micRmsDb >= ThresholdDb;
        quietMs = talking ? 0 : Math.Min(quietMs + frameMs, 1e6f);
        var target = Enabled && quietMs < HoldMs ? MathF.Pow(10, -depthDb / 20) : 1f;
        var timeMs = target < gain ? AttackMs : ReleaseMs;
        var k = 1 - MathF.Exp(-frameMs / timeMs);
        gain += (target - gain) * k;
        if (Math.Abs(gain - target) < 1e-4f) gain = target;
        return gain;
    }

    /// <summary>Applies a gain ramp from <paramref name="from"/> to <paramref name="to"/> across an interleaved stereo frame.</summary>
    public static void Ramp(Span<float> frame, float from, float to)
    {
        var frames = frame.Length / AudioLimits.Channels;
        if (frames == 0) return;
        for (var f = 0; f < frames; f++)
        {
            var g = from + (to - from) * (f + 1) / frames;
            for (var c = 0; c < AudioLimits.Channels; c++) frame[f * AudioLimits.Channels + c] *= g;
        }
    }
}
