using Cinema.Shared.Ipc;

namespace Cinema.Shared.Player;

/// <summary>
/// A129, plugin side of the media player. Presses come only from this PC's player: the window's buttons and the
/// /kittycast commands call <see cref="Press"/>, and nothing that arrives from a room, a server or chat does.
/// </summary>
public sealed class PlayerController(Action<IpcMessage> send, TimeProvider? clock = null)
{
    public const string NoControls = "No media controls for this app";
    public const int MaxPressesPerSecond = 5;
    private static readonly TimeSpan WaitForCompanion = TimeSpan.FromSeconds(10);

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Queue<DateTimeOffset> presses = new();
    private readonly HashSet<int> fromCommands = [];
    private bool connected;
    private bool watching;
    private string? chosen;
    private int nextId;
    private PlayerStatus? status;
    private (PlayerButton Button, DateTimeOffset At)? waiting;

    /// <summary>A /kittycast command failed: one short line for chat. May be raised on the companion's reader thread.</summary>
    public event Action<string>? CommandFailed;

    /// <summary>The latest report, or null while nothing is known.</summary>
    public PlayerStatus? Status { get { lock (gate) return status; } }
    public bool IsConnected { get { lock (gate) return connected; } }
    /// <summary>The app picked from the list, or null for automatic.</summary>
    public string? Chosen { get { lock (gate) return chosen; } }

    public void OnConnected()
    {
        lock (gate)
        {
            connected = true;
            if (watching) send(new WatchPlayer(true, chosen));
            if (waiting is { } w) SendLocked(w.Button, true);
            waiting = null;
        }
    }

    public void OnDisconnected()
    {
        lock (gate)
        {
            connected = false;
            status = null;
            fromCommands.Clear();
        }
    }

    /// <summary>Media apps are only looked at while this is on (the window is open, or a capture may open it).</summary>
    public void SetWatching(bool on)
    {
        lock (gate)
        {
            if (watching == on) return;
            watching = on;
            if (!on) status = null;
            if (connected) send(new WatchPlayer(on, chosen));
        }
    }

    /// <summary>Picks an app from the list; null = automatic again.</summary>
    public void Choose(string? appId)
    {
        lock (gate)
        {
            if (chosen == appId || (appId is not null && !PlayerLimits.IsAppId(appId))) return;
            chosen = appId;
            if (connected && watching) send(new WatchPlayer(true, chosen));
        }
    }

    /// <summary>A click or a command. More than <see cref="MaxPressesPerSecond"/> a second are ignored.</summary>
    /// <param name="command">Typed or from a macro: its failure is said in chat.</param>
    public void Press(PlayerButton button, bool command)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            while (presses.TryPeek(out var old) && now - old >= TimeSpan.FromSeconds(1)) presses.Dequeue();
            if (presses.Count >= MaxPressesPerSecond) return;
            presses.Enqueue(now);
            if (connected) SendLocked(button, command);
            else if (command) waiting = (button, now); // the plugin starts the companion; sent once it is there
        }
    }

    /// <summary>Once a frame: gives up on a command the companion never came up for.</summary>
    public void Tick()
    {
        lock (gate)
        {
            if (waiting is not { } w || time.GetUtcNow() - w.At < WaitForCompanion) return;
            waiting = null;
        }
        CommandFailed?.Invoke(NoControls);
    }

    public bool Handle(IpcMessage message)
    {
        switch (message)
        {
            case PlayerStatus s:
                lock (gate) if (watching) status = s;
                return true;
            case PlayerCommandResult r:
                bool command;
                lock (gate) command = fromCommands.Remove(r.CommandId);
                if (command && !r.Ok) CommandFailed?.Invoke(r.Detail ?? NoControls);
                return true;
            default:
                return false;
        }
    }

    private void SendLocked(PlayerButton button, bool command)
    {
        var id = ++nextId;
        if (command)
        {
            if (fromCommands.Count > 32) fromCommands.Clear(); // never answered
            fromCommands.Add(id);
        }
        send(new PlayerCommand(id, button, chosen));
    }
}
