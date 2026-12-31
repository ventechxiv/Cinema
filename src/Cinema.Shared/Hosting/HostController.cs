using Cinema.Shared.Ipc;

namespace Cinema.Shared.Hosting;

/// <summary>Plugin side of easy hosting (A76): sends the requests and keeps the companion's latest status.</summary>
public sealed class HostController
{
    private readonly Action<IpcMessage> send;
    private readonly object gate = new();
    private HostStatus? status;
    // A144: what was asked last. Until the companion begins on it, its messages are still about the request before.
    private enum Asked { Nothing, Start, Stop }
    private Asked asked;

    public HostController(Action<IpcMessage> send) => this.send = send;

    /// <summary>Raised (outside the lock) when the state changes, with the new status.</summary>
    public event Action<HostStatus>? StateChanged;

    public HostStatus? Status { get { lock (gate) return status; } }
    public HostState State { get { lock (gate) return status?.State ?? HostState.NotSetUp; } }
    public bool IsRunning => State == HostState.Running;
    /// <summary>wss://&lt;public IP&gt; while hosting: what invites point at.</summary>
    public string? PublicUrl { get { lock (gate) return status?.State == HostState.Running ? status.PublicUrl : null; } }

    public void Prepare() => send(new HostPrepare());
    public void AllowFirewall() => send(new HostAllowFirewall());
    /// <summary>Asks the companion to start; until it answers, the state reads Starting (so an earlier failure is not taken for this attempt's).</summary>
    public void Start()
    {
        lock (gate)
        {
            asked = Asked.Start;
            status = (status ?? new HostStatus(HostState.NotSetUp, null, null, -1, false)) with { State = HostState.Starting, Detail = "Starting…", Percent = -1 };
        }
        send(new HostStart());
    }

    /// <summary>Asks the companion to stop. The state reads Stopping at once, so that nothing goes live on a server about to end (A144).</summary>
    public void Stop()
    {
        lock (gate)
        {
            asked = Asked.Stop;
            if (status is { State: HostState.Running or HostState.Starting } s)
                status = s with { State = HostState.Stopping, Detail = "Stopping the server…", PublicUrl = null, Percent = -1 };
        }
        send(new HostStop());
    }

    /// <summary>The companion went away: its server programs ended with it.</summary>
    public void OnDisconnected()
    {
        lock (gate)
        {
            asked = Asked.Nothing;
            status = status is null ? null : status with { State = HostState.NotSetUp, PublicUrl = null, Percent = -1 };
        }
    }

    /// <summary>A144: "Stopping" and "Ready" after a new start belong to the stop before it; "Running" after a stop likewise.</summary>
    private bool IsLeftover(HostState s) => asked switch
    {
        Asked.Start => s is HostState.Stopping or HostState.Ready or HostState.NotSetUp,
        Asked.Stop => s is HostState.Starting or HostState.Running,
        _ => false,
    };

    public bool Handle(IpcMessage message)
    {
        if (message is not HostStatus s) return false;
        bool changed;
        lock (gate)
        {
            if (status is not null && IsLeftover(s.State))
            {
                status = status with { FirewallReady = s.FirewallReady, Prepared = s.Prepared };
                return true;
            }
            asked = Asked.Nothing;
            changed = status?.State != s.State;
            status = s;
        }
        if (changed) StateChanged?.Invoke(s);
        return true;
    }
}
