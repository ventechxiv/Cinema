namespace Cinema.Shared.Audio;

public enum MixerInput
{
    Source = 0,
    Mic = 1,
}

/// <summary>Counters reported with the meters (reset by <see cref="AudioMixer.TakeLevels"/>).</summary>
public readonly record struct MixerCounters(long FramesMixed, long Underruns, long Resyncs, long ClippedSamples);

/// <summary>
/// Mixes the source and microphone inputs (48 kHz stereo float, interleaved) into 10 ms frames.
/// Pure logic, no Windows APIs, so it is unit-tested.
/// <para>Each input is a small FIFO. Reading starts once it holds <see cref="PrimeSamples"/> (absorbs
/// WASAPI packet jitter). An empty input is padded with silence and re-primed (underrun). If an input
/// runs ahead by more than <see cref="MaxBacklogSamples"/> (device clock faster than ours, or a stall),
/// the oldest audio is dropped back to the prime level (resync) so latency stays bounded.</para>
/// All members are thread-safe.
/// </summary>
public sealed class AudioMixer
{
    public const int PrimeSamples = AudioLimits.FrameSamples * 3;      // 30 ms
    public const int MaxBacklogSamples = AudioLimits.FrameSamples * 12; // 120 ms
    private const int Capacity = MaxBacklogSamples + AudioLimits.FrameSamples * 20;

    private readonly object gate = new();
    private readonly Input[] inputs = [new(), new()];
    private readonly float[][] scratch = [new float[AudioLimits.FrameSamples], new float[AudioLimits.FrameSamples]];
    private readonly Ducker ducker = new(); // A109

    /// <summary>A109: "Talk-over": the source goes down by <paramref name="depthDb"/> while the microphone is heard.</summary>
    public void SetTalkOver(bool enabled, float depthDb)
    {
        lock (gate)
        {
            ducker.Enabled = enabled;
            ducker.DepthDb = depthDb;
        }
    }

    /// <summary>A109: the gain talk-over applies to the source right now (1 = not ducked).</summary>
    public float TalkOverGain { get { lock (gate) return ducker.Gain; } }
    private double mixPeak, mixSumSq;
    private long mixCount;
    private long framesMixed, underruns, resyncs, clipped;

    public void SetEnabled(MixerInput input, bool enabled)
    {
        lock (gate)
        {
            var i = inputs[(int)input];
            if (i.Enabled == enabled) return;
            i.Enabled = enabled;
            i.Clear();
        }
    }

    /// <summary>Linear gain; muted inputs are still read (so they stay in sync) but contribute silence.</summary>
    public void SetGain(MixerInput input, float volume, bool muted)
    {
        var gain = muted || !float.IsFinite(volume) ? 0f : Math.Clamp(volume, 0f, AudioLimits.MaxVolume);
        lock (gate) inputs[(int)input].Gain = gain;
    }

    /// <summary>Drops buffered audio for an input (e.g. its recorder was replaced).</summary>
    public void Reset(MixerInput input)
    {
        lock (gate) inputs[(int)input].Clear();
    }

    /// <summary>Appends interleaved stereo samples. Ignored while the input is disabled.</summary>
    public void Write(MixerInput input, ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return;
        lock (gate)
        {
            var i = inputs[(int)input];
            if (!i.Enabled) return;
            i.Received = true;
            // Never keep more than the ring holds: keep the newest audio.
            if (samples.Length > Capacity) samples = samples[^Capacity..];
            if (i.Count + samples.Length > Capacity) i.Drop(i.Count + samples.Length - Capacity);
            i.Append(samples);
            if (i.Count > MaxBacklogSamples)
            {
                i.Drop(i.Count - PrimeSamples);
                resyncs++;
            }
        }
    }

    /// <summary>Writes silence of the given length, for WASAPI packets flagged silent.</summary>
    public void WriteSilence(MixerInput input, int samples)
    {
        if (samples <= 0) return;
        Span<float> zeros = stackalloc float[Math.Min(samples, 2048)];
        zeros.Clear();
        while (samples > 0)
        {
            var n = Math.Min(samples, zeros.Length);
            Write(input, zeros[..n]);
            samples -= n;
        }
    }

    /// <summary>Produces the next 10 ms frame into <paramref name="output"/> (length <see cref="AudioLimits.FrameSamples"/>).</summary>
    public void MixNext(Span<float> output)
    {
        if (output.Length != AudioLimits.FrameSamples) throw new ArgumentException("Output must be one 10 ms stereo frame.", nameof(output));
        output.Clear();
        lock (gate)
        {
            for (var n = 0; n < inputs.Length; n++)
            {
                var i = inputs[n];
                var buffer = scratch[n].AsSpan();
                buffer.Clear();
                if (!i.Enabled) continue;
                if (!i.Primed)
                {
                    if (i.Count < PrimeSamples) continue;
                    i.Primed = true;
                }
                var available = Math.Min(i.Count, output.Length);
                i.ReadAdd(buffer[..available]);
                if (available < output.Length)
                {
                    underruns++;
                    i.Primed = false;
                }
            }
            // A109: talk-over follows the microphone's level in this frame; the gain moves smoothly across it.
            var before = ducker.Gain;
            var after = ducker.Next(inputs[(int)MixerInput.Mic].Enabled ? RmsDb(scratch[(int)MixerInput.Mic]) : AudioLimits.FloorDb);
            if (before != 1f || after != 1f) Ducker.Ramp(scratch[(int)MixerInput.Source], before, after);
            for (var s = 0; s < output.Length; s++) output[s] = scratch[0][s] + scratch[1][s];

            double peak = 0, sumSq = 0;
            for (var s = 0; s < output.Length; s++)
            {
                var v = output[s];
                if (v > 1f) { v = 1f; clipped++; }
                else if (v < -1f) { v = -1f; clipped++; }
                output[s] = v;
                var a = Math.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
            }
            if (peak > mixPeak) mixPeak = peak;
            mixSumSq += sumSq;
            mixCount += output.Length;
            framesMixed++;
        }
    }

    private static float RmsDb(float[] frame)
    {
        double sum = 0;
        foreach (var v in frame) sum += v * v;
        return AudioLimits.ToDb(Math.Sqrt(sum / frame.Length));
    }

    /// <summary>Levels since the previous call, then resets them.</summary>
    public (AudioMeterReading Source, AudioMeterReading Mic, AudioMeterReading Mix, MixerCounters Counters) TakeLevels()
    {
        lock (gate)
        {
            var source = inputs[0].TakeMeter();
            var mic = inputs[1].TakeMeter();
            var mix = mixCount == 0
                ? AudioMeterReading.Silent
                : new AudioMeterReading(AudioLimits.ToDb(mixPeak), AudioLimits.ToDb(Math.Sqrt(mixSumSq / mixCount)), mixCount > 0);
            var counters = new MixerCounters(framesMixed, underruns, resyncs, clipped);
            mixPeak = mixSumSq = 0;
            mixCount = framesMixed = underruns = resyncs = clipped = 0;
            return (source, mic, mix, counters);
        }
    }

    /// <summary>Samples currently buffered for an input (diagnostics and tests).</summary>
    public int Buffered(MixerInput input)
    {
        lock (gate) return inputs[(int)input].Count;
    }

    private sealed class Input
    {
        private readonly float[] ring = new float[Capacity];
        private int head; // index of the oldest sample
        private double peak, sumSq;
        private long metered;

        public bool Enabled;
        public bool Primed;
        public bool Received;
        public float Gain = 1f;
        public int Count;

        public void Clear()
        {
            head = Count = 0;
            Primed = false;
        }

        public void Append(ReadOnlySpan<float> samples)
        {
            var tail = (head + Count) % Capacity;
            var first = Math.Min(samples.Length, Capacity - tail);
            samples[..first].CopyTo(ring.AsSpan(tail));
            samples[first..].CopyTo(ring.AsSpan(0));
            Count += samples.Length;
        }

        public void Drop(int samples)
        {
            samples = Math.Min(samples, Count);
            // Keep whole stereo frames so left/right never swap.
            samples += samples & 1;
            samples = Math.Min(samples, Count);
            head = (head + samples) % Capacity;
            Count -= samples;
        }

        /// <summary>Adds gain × the oldest samples into dest and consumes them; meters the post-gain signal.</summary>
        public void ReadAdd(Span<float> dest)
        {
            for (var s = 0; s < dest.Length; s++)
            {
                var v = ring[(head + s) % Capacity] * Gain;
                dest[s] += v;
                var a = Math.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
            }
            metered += dest.Length;
            head = (head + dest.Length) % Capacity;
            Count -= dest.Length;
        }

        public AudioMeterReading TakeMeter()
        {
            var reading = !Enabled
                ? AudioMeterReading.Silent
                : new AudioMeterReading(AudioLimits.ToDb(peak), metered == 0 ? AudioLimits.FloorDb : AudioLimits.ToDb(Math.Sqrt(sumSq / metered)), Received);
            peak = sumSq = 0;
            metered = 0;
            Received = false;
            return reading;
        }
    }
}
