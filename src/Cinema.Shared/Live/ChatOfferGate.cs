namespace Cinema.Shared.Live;

/// <summary>
/// A100: decides when a code seen in chat (invite, room code, screen code) opens the prompt, so chat can't
/// spam it or interrupt play.
/// <list type="bullet">
/// <item>Per sender: nothing more for 30 s after an offer, or after the player dismissed one.</item>
/// <item>The last 10 offered codes are remembered, so two alternating codes can't keep reopening it.</item>
/// <item>While the player is busy (combat, duty), only the newest offer is kept and shown once they're free.</item>
/// </list>
/// </summary>
public sealed class ChatOfferGate<T> where T : class
{
    public static readonly TimeSpan SenderCooldown = TimeSpan.FromSeconds(30);
    public const int RememberedCodes = 10;
    private const int MaxSenders = 64;

    private readonly Dictionary<string, DateTime> quietUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> recent = new();
    private T? held;

    /// <summary>True when this code from this sender should be offered; it then counts as offered.</summary>
    public bool ShouldOffer(string sender, string code, DateTime nowUtc)
    {
        if (recent.Contains(code)) return false;
        if (quietUntil.TryGetValue(sender, out var until) && until > nowUtc) return false;
        recent.AddFirst(code);
        while (recent.Count > RememberedCodes) recent.RemoveLast();
        Quiet(sender, nowUtc);
        return true;
    }

    /// <summary>The player closed or ignored an offer from this sender.</summary>
    public void Dismissed(string sender, DateTime nowUtc) => Quiet(sender, nowUtc);

    /// <summary>Keeps an offer for later (busy); a newer one replaces it.</summary>
    public void Hold(T offer) => held = offer;

    public bool HasHeld => held is not null;

    /// <summary>The held offer once the player is no longer busy, else null.</summary>
    public T? TakeWhenFree(bool busy)
    {
        if (busy || held is null) return null;
        var offer = held;
        held = null;
        return offer;
    }

    private void Quiet(string sender, DateTime nowUtc)
    {
        quietUntil[sender] = nowUtc + SenderCooldown;
        if (quietUntil.Count <= MaxSenders) return;
        foreach (var stale in quietUntil.Where(kv => kv.Value <= nowUtc).Select(kv => kv.Key).ToList()) quietUntil.Remove(stale);
    }
}
