namespace Cinema.Shared.Screens;

/// <summary>Where screens are saved: a zone, or a specific house / apartment / room on a world.</summary>
public sealed record GameLocation(uint Territory, uint World, bool IsHousing, int Division, int Ward, int Plot, int Room)
{
    /// <summary>
    /// Stable key. Housing includes the world and ward/plot/room, because the same house territory
    /// type is shared by every plot of that size; ordinary zones use the territory only.
    /// </summary>
    public string Key => IsHousing
        ? $"house:w{World}:t{Territory}:d{Division}:ward{Ward}:plot{Plot}:room{Room}"
        : $"zone:t{Territory}";

    public bool IsValid => Territory != 0;
}

/// <summary>
/// The screens of one location plus undo/redo. Edits replace the whole (small, immutable) list, so
/// undo is a stack of earlier lists. For continuous edits (dragging a value) call
/// <see cref="Checkpoint"/> once when the drag starts and <see cref="SetLive"/> on every change.
/// Not thread-safe: used from the UI thread only.
/// </summary>
public sealed class ScreenLayout
{
    private readonly Stack<IReadOnlyList<ScreenPlacement>> undo = new();
    private readonly Stack<IReadOnlyList<ScreenPlacement>> redo = new();

    public ScreenLayout(string locationKey, IEnumerable<ScreenPlacement>? screens = null)
    {
        LocationKey = locationKey;
        Screens = (screens ?? []).Select(ScreenMath.Sanitize).Take(ScreenLimits.MaxScreensPerLocation).ToList();
    }

    public string LocationKey { get; }
    public IReadOnlyList<ScreenPlacement> Screens { get; private set; }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool CanAdd => Screens.Count < ScreenLimits.MaxScreensPerLocation;

    /// <summary>Raised after any change, for saving.</summary>
    public event Action? Changed;

    public bool Add(ScreenPlacement screen)
    {
        if (!CanAdd) return false;
        Commit([.. Screens, ScreenMath.Sanitize(screen)]);
        return true;
    }

    public void Remove(Guid id) => Commit(Screens.Where(s => s.Id != id).ToList());

    /// <summary>A89: replaces every screen with a shared layout (one undo step brings the old ones back).</summary>
    public void ReplaceAll(IEnumerable<ScreenPlacement> screens) =>
        Commit(screens.Select(ScreenMath.Sanitize).Take(ScreenLimits.MaxScreensPerLocation).ToList());

    /// <summary>Replaces one screen (one undo step).</summary>
    public void Update(ScreenPlacement screen) => Commit(Replace(screen));

    /// <summary>Remembers the current state as an undo step without changing anything.</summary>
    public void Checkpoint()
    {
        Push(undo, Screens);
        redo.Clear();
    }

    /// <summary>Replaces one screen without adding an undo step (after <see cref="Checkpoint"/>).</summary>
    public void SetLive(ScreenPlacement screen)
    {
        Screens = Replace(screen);
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (undo.Count == 0) return;
        Push(redo, Screens);
        Screens = undo.Pop();
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (redo.Count == 0) return;
        Push(undo, Screens);
        Screens = redo.Pop();
        Changed?.Invoke();
    }

    private IReadOnlyList<ScreenPlacement> Replace(ScreenPlacement screen)
    {
        var clean = ScreenMath.Sanitize(screen);
        return Screens.Select(s => s.Id == clean.Id ? clean : s).ToList();
    }

    private void Commit(IReadOnlyList<ScreenPlacement> next)
    {
        Push(undo, Screens);
        redo.Clear();
        Screens = next;
        Changed?.Invoke();
    }

    private static void Push(Stack<IReadOnlyList<ScreenPlacement>> stack, IReadOnlyList<ScreenPlacement> state)
    {
        stack.Push(state);
        if (stack.Count <= ScreenLimits.UndoDepth) return;
        // Drop the oldest entry.
        var keep = stack.Take(ScreenLimits.UndoDepth).Reverse().ToList();
        stack.Clear();
        foreach (var s in keep) stack.Push(s);
    }
}
