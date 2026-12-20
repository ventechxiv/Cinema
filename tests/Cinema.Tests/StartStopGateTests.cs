using Cinema.Shared.Hosting;

namespace Cinema.Tests;

/// <summary>A95: Stop interrupts a Start that holds the gate.</summary>
public class StartStopGateTests
{
    [Fact]
    public async Task Stop_interrupts_a_long_start_and_gets_the_gate()
    {
        using var gate = new StartStopGate();
        var cleanedUp = false;
        var entered = new TaskCompletionSource();

        async Task Start()
        {
            var run = gate.BeginStart(CancellationToken.None);
            await gate.WaitAsync(run.Token);
            try
            {
                entered.SetResult();
                await Task.Delay(TimeSpan.FromSeconds(90), run.Token); // e.g. waiting for the certificate
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested)
            {
                cleanedUp = true;
            }
            finally
            {
                gate.EndStart(run);
                gate.Release();
            }
        }

        var start = Task.Run(Start);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        gate.CancelStart();
        await gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        gate.Release();
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(cleanedUp);
    }

    [Fact]
    public async Task A_start_still_waiting_for_the_gate_is_cancelled()
    {
        using var gate = new StartStopGate();
        await gate.WaitAsync(); // something else holds it
        var run = gate.BeginStart(CancellationToken.None);
        var wait = gate.WaitAsync(run.Token);
        gate.CancelStart();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        gate.EndStart(run);
        gate.Release();
    }

    [Fact]
    public void Cancel_with_no_start_or_after_it_ended_is_harmless()
    {
        using var gate = new StartStopGate();
        gate.CancelStart();
        var run = gate.BeginStart(CancellationToken.None);
        gate.EndStart(run);
        gate.CancelStart();
    }

    [Fact]
    public void The_companion_token_cancels_the_start()
    {
        using var gate = new StartStopGate();
        using var companion = new CancellationTokenSource();
        var run = gate.BeginStart(companion.Token);
        companion.Cancel();
        Assert.True(run.IsCancellationRequested);
        gate.EndStart(run);
    }
}
