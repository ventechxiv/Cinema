namespace Cinema.Shared.Audio;

/// <summary>A108: small measurements on interleaved 16-bit audio (Radio probe and tests).</summary>
public static class SignalStats
{
    /// <summary>RMS of one channel in dBFS (full-scale sine = −3 dB); <see cref="AudioLimits.FloorDb"/> for silence.</summary>
    public static double RmsDb(ReadOnlySpan<short> interleaved, int channels, int channel)
    {
        if (channels <= 0 || channel < 0 || channel >= channels) throw new ArgumentOutOfRangeException(nameof(channel));
        double sum = 0;
        long n = 0;
        for (var i = channel; i < interleaved.Length; i += channels)
        {
            var v = interleaved[i] / 32768.0;
            sum += v * v;
            n++;
        }
        if (n == 0 || sum <= 0) return AudioLimits.FloorDb;
        return Math.Max(AudioLimits.FloorDb, 10 * Math.Log10(sum / n));
    }

    /// <summary>The first frame in [from, to) where the channel's magnitude reaches <paramref name="threshold"/> (0..1); −1 if none.</summary>
    public static int FindOnset(ReadOnlySpan<short> interleaved, int channels, int channel, double threshold, int from, int to)
    {
        var limit = (short)Math.Clamp(threshold * 32767, 1, 32767);
        to = Math.Min(to, interleaved.Length / channels);
        for (var f = Math.Max(0, from); f < to; f++)
        {
            var v = interleaved[f * channels + channel];
            if (v >= limit || v <= -limit) return f;
        }
        return -1;
    }
}
