namespace Cinema.Shared.Hosting;

/// <summary>
/// A95: one-at-a-time gate for hosting, where Stop can interrupt a Start in progress. Each start gets its own
/// token (linked to the companion's); <see cref="CancelStart"/> cancels it before Stop waits for the gate.
/// </summary>
public sealed class StartStopGate : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private CancellationTokenSource? current;

    public Task WaitAsync(CancellationToken ct = default) => gate.WaitAsync(ct);

    public void Release() => gate.Release();

    /// <summary>Starts a cancellable run; pass it to <see cref="EndStart"/> when the start is over.</summary>
    public CancellationTokenSource BeginStart(CancellationToken outer)
    {
        var run = CancellationTokenSource.CreateLinkedTokenSource(outer);
        CancellationTokenSource? previous;
        lock (sync)
        {
            previous = current;
            current = run;
        }
        previous?.Cancel(); // a second start replaces one still waiting
        return run;
    }

    public void EndStart(CancellationTokenSource run)
    {
        lock (sync)
        {
            if (current == run) current = null;
        }
        run.Dispose();
    }

    /// <summary>Cancels the start in progress, if any. Safe to call at any time.</summary>
    public void CancelStart()
    {
        lock (sync)
        {
            try { current?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public void Dispose() => gate.Dispose();
}
