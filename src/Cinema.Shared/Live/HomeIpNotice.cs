using System.Security.Cryptography;
using System.Text;

namespace Cinema.Shared.Live;

/// <summary>
/// A130: a question asked before something the first time only. The action waits until the player presses
/// "I understand"; cancelling drops it and the question comes back next time.
/// </summary>
public sealed class FirstTimeNotice(Func<bool> understood, Action remember)
{
    private Action? next;
    private bool openRequested;

    /// <summary>Runs <paramref name="action"/> now when the notice was understood before, else after it is.</summary>
    public void Before(Action action)
    {
        if (understood()) { action(); return; }
        next = action;
        openRequested = true;
    }

    /// <summary>True once per request: the dialog should open now.</summary>
    public bool TakeOpenRequest()
    {
        var open = openRequested;
        openRequested = false;
        return open;
    }

    public void Understood()
    {
        if (next is not { } action) return;
        next = null;
        remember();
        action();
    }

    public void Cancel() => next = null;
}

/// <summary>A130: which room codes lead to this PC's home address, and which were already mentioned.</summary>
public static class HomeIpNotice
{
    public const string UnderCode = "People with this code can find your home IP address. Share it only with people you trust.";
    public const string InChannel = "Everyone in that channel can now join and find your home IP address.";
    public const int RememberedCodes = 10;

    /// <summary>
    /// True for this PC's current room code when it leads to this PC (<paramref name="homeUrls"/>: the
    /// addresses Host from this PC uses). A code for the player's own rented server is not one.
    /// </summary>
    public static bool IsOwnHomeCode(string? code, string? password, params string?[] homeUrls) =>
        RoomCode.IsPassword(password)
        && RoomCode.TryParse(code, out var info, out _)
        && info!.Password == password
        && homeUrls.Any(u => Same(u, info.ServerUrl));

    private static bool Same(string? a, string b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>A short fingerprint, so the list in the config holds no usable codes.</summary>
    public static string Fingerprint(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code)).AsSpan(0, 8));

    public static bool WasShown(IReadOnlyCollection<string> shown, string code) => shown.Contains(Fingerprint(code));

    /// <summary>Remembers the code (the newest 10). False when it was remembered already.</summary>
    public static bool MarkShown(List<string> shown, string code)
    {
        if (WasShown(shown, code)) return false;
        shown.Add(Fingerprint(code));
        if (shown.Count > RememberedCodes) shown.RemoveRange(0, shown.Count - RememberedCodes);
        return true;
    }
}
