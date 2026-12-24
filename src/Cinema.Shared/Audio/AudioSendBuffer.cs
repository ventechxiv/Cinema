namespace Cinema.Shared.Audio;

/// <summary>
/// A131: how much sound may wait on its way to the network. A stall longer than what is waiting is heard as a
/// gap; whatever waits is delay.
/// </summary>
/// <param name="QueueFrames">10 ms frames that may wait for the sending thread before the oldest is dropped.</param>
/// <param name="SourceQueueMs">LiveKit's own buffer, which it keeps playing out while KittyCast gets no processor time.</param>
/// <param name="LeadMs">Silence put into LiveKit's buffer first, so the cushion is there from the start.</param>
public sealed record AudioSendLimits(int QueueFrames, int SourceQueueMs, int LeadMs)
{
    /// <summary>With a picture: small, or a hiccup leaves the sound late behind the picture (A63).</summary>
    public static readonly AudioSendLimits WithVideo = new(6, 100, 0);

    /// <summary>Sound only: there is no picture to match, so ride out a busy PC instead.</summary>
    public static readonly AudioSendLimits AudioOnly = new(30, 300, 250);

    /// <summary>At most this many frames go to LiveKit in one call, so a backlog is caught up in a few calls.</summary>
    public const int MaxBatchFrames = 10;

    public static AudioSendLimits For(bool audioOnly) => audioOnly ? AudioOnly : WithVideo;
}

/// <summary>
/// A131: mixed 10 ms frames between the mixer thread (<see cref="Add"/>) and the sending thread
/// (<see cref="Take"/>). Full: the oldest frame is dropped. Everything waiting is taken together, because one
/// call per frame can't catch up when each call takes longer than 10 ms.
/// </summary>
public sealed class AudioSendBuffer(int capacityFrames) : IDisposable
{
    private readonly Queue<float[]> frames = new();
    private readonly object gate = new();
    private readonly ManualResetEventSlim waiting = new(false);
    private long dropped, depthSum, depthSamples, depthMax;

    public int Capacity { get; } = capacityFrames > 0 ? capacityFrames : throw new ArgumentOutOfRangeException(nameof(capacityFrames));

    /// <summary>Copies the frame in. False when the oldest had to be dropped for it.</summary>
    public bool Add(ReadOnlySpan<float> frame)
    {
        var copy = frame.ToArray();
        lock (gate)
        {
            depthSum += frames.Count;
            depthSamples++;
            depthMax = Math.Max(depthMax, frames.Count);
            var full = frames.Count >= Capacity;
            if (full)
            {
                frames.Dequeue();
                dropped++;
            }
            frames.Enqueue(copy);
            waiting.Set();
            return !full;
        }
    }

    /// <summary>Waits for sound, then returns up to <paramref name="maxFrames"/> frames joined, oldest first.</summary>
    public float[] Take(int maxFrames, CancellationToken stop)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFrames, 1);
        while (true)
        {
            waiting.Wait(stop);
            lock (gate)
            {
                if (frames.Count == 0) { waiting.Reset(); continue; }
                var taken = new List<float[]>(Math.Min(maxFrames, frames.Count));
                while (taken.Count < maxFrames && frames.Count > 0) taken.Add(frames.Dequeue());
                if (frames.Count == 0) waiting.Reset();
                if (taken.Count == 1) return taken[0];
                var joined = new float[taken.Sum(f => f.Length)];
                var at = 0;
                foreach (var f in taken) { f.CopyTo(joined, at); at += f.Length; }
                return joined;
            }
        }
    }

    /// <summary>Average and longest wait in frames, and frames dropped, since the last call.</summary>
    public (double AverageFrames, long MaxFrames, long Dropped) TakeStats()
    {
        lock (gate)
        {
            var result = (depthSamples > 0 ? depthSum / (double)depthSamples : 0, depthMax, dropped);
            dropped = depthSum = depthSamples = depthMax = 0;
            return result;
        }
    }

    public void Dispose() => waiting.Dispose();
}
