using System.Security.Cryptography;
using System.Text;

namespace Cinema.Shared.Live;

/// <summary>A167: one banned guest, as kept in the host's settings: a name to recognise them by, and fingerprints.</summary>
[Serializable]
public sealed class BannedGuest
{
    public string Name { get; set; } = "";
    /// <summary>Salted fingerprints (<see cref="GuestBans.Fingerprint"/>) of their pass, internet address and KittyCast install.</summary>
    public List<string> Keys { get; set; } = [];
    public DateTime BannedUtc { get; set; }
}

/// <summary>
/// A167, companion side: who may not come in. Remembers, in memory only, which address and install each room-code
/// pass was given to, so that banning someone in the room also covers their next try. An invite is used straight at the
/// server, so for those guests only the pass itself is known. Thread-safe.
/// </summary>
public sealed class GuestBans
{
    public const int MaxGuests = 200;
    public const int KeysPerGuest = 3;
    public const int SaltLength = 32;
    public const int MaxIdentityLength = 64;
    private const int MaxSeen = 2000;

    private readonly object gate = new();
    private readonly Dictionary<string, (string? Address, string? Install)> seen = new(StringComparer.Ordinal);
    private readonly Queue<string> seenOrder = new();
    private HashSet<string> keys = new(StringComparer.Ordinal);
    private string salt = NewSalt();

    public static string NewSalt() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(SaltLength / 2));

    /// <summary>32 lower-case hex digits: a salt, a fingerprint or a guest id.</summary>
    public static bool IsHex(string? s) => s is { Length: SaltLength } && s.All(char.IsAsciiHexDigitLower);

    /// <summary>The identity in a guest's pass: what the server calls them.</summary>
    public static bool IsIdentity(string? s) =>
        s is { Length: > 0 and <= MaxIdentityLength } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// What a joiner sends so that a host can ban this install: made from a secret of the install and the host's
    /// server (A169: not the room's name, which the host can change and another host can copy), so different hosts can't tell from it
    /// that it is the same person, or use it in each other's rooms.
    /// </summary>
    public static string GuestId(string secret, string serverUrl) => Hash("guest|" + secret + "|" + RoomCode.JoinUri(serverUrl).Authority);

    /// <param name="kind">"pass", "address" or "install".</param>
    public static string Fingerprint(string salt, string kind, string value) => Hash(salt + "|" + kind + "|" + value);

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..SaltLength];

    /// <summary>The host's saved list (replaces the previous one).</summary>
    public void Set(string newSalt, IEnumerable<string> newKeys)
    {
        lock (gate) (salt, keys) = (newSalt, new HashSet<string>(newKeys, StringComparer.Ordinal));
    }

    /// <summary>A room-code pass was given out.</summary>
    public void Remember(string identity, string? address, string? install)
    {
        lock (gate)
        {
            if (seen.TryAdd(identity, (address, install))) seenOrder.Enqueue(identity);
            while (seenOrder.Count > MaxSeen) seen.Remove(seenOrder.Dequeue());
        }
    }

    /// <summary>True when this joiner (by address or install) is banned.</summary>
    public bool IsBanned(string? address, string? install)
    {
        lock (gate)
            return keys.Count > 0
                && ((address is not null && keys.Contains(Fingerprint(salt, "address", address)))
                    || (install is not null && keys.Contains(Fingerprint(salt, "install", install))));
    }

    /// <summary>True when the guest with this pass is banned: by the pass itself, or by what it was given to.</summary>
    public bool IsBannedPass(string identity)
    {
        (string? Address, string? Install) from;
        lock (gate)
        {
            if (keys.Count == 0) return false;
            if (keys.Contains(Fingerprint(salt, "pass", identity))) return true;
            if (!seen.TryGetValue(identity, out from)) return false;
        }
        return IsBanned(from.Address, from.Install);
    }

    /// <summary>Bans the guest with this pass from now on; returns the fingerprints for the host's saved list.</summary>
    /// <param name="passOnly">Only their pass is known (an invite): a room code could still let them in.</param>
    public IReadOnlyList<string> Ban(string identity, out bool passOnly)
    {
        lock (gate)
        {
            var from = seen.GetValueOrDefault(identity);
            var made = new List<string> { Fingerprint(salt, "pass", identity) };
            if (from.Address is { } address) made.Add(Fingerprint(salt, "address", address));
            if (from.Install is { } install) made.Add(Fingerprint(salt, "install", install));
            passOnly = made.Count == 1;
            keys.UnionWith(made);
            return made;
        }
    }

    // ---------------- The saved list (plugin side) ----------------

    /// <summary>Adds a ban, newest first. Someone already listed (any shared fingerprint) is updated instead of listed twice.</summary>
    public static void Save(List<BannedGuest> list, string name, IReadOnlyList<string> newKeys, DateTime nowUtc)
    {
        var old = list.FirstOrDefault(b => (b.Keys ?? []).Intersect(newKeys).Any());
        if (old is not null) list.Remove(old);
        // The newest fingerprints first; old ones beyond the limit go.
        var all = newKeys.Concat(old?.Keys ?? []).Distinct().Take(KeysPerGuest * 4).ToList();
        list.Insert(0, new BannedGuest { Name = name, Keys = all, BannedUtc = nowUtc });
        if (list.Count > MaxGuests) list.RemoveRange(MaxGuests, list.Count - MaxGuests);
    }

    /// <summary>A169: the list as read from the settings file, without what a hand-edited or damaged file can leave in it.</summary>
    public static List<BannedGuest> Clean(List<BannedGuest>? list)
    {
        var ok = (list ?? []).Where(b => b is not null).ToList();
        foreach (var b in ok) (b.Name, b.Keys) = (b.Name ?? "", b.Keys ?? []);
        return ok;
    }

    /// <summary>Every usable fingerprint in the saved list (a hand-edited file may hold others).</summary>
    public static List<string> KeysOf(IEnumerable<BannedGuest> list) =>
        list.SelectMany(b => b.Keys ?? []).Where(IsHex).Distinct().Take(MaxKeys).ToList();

    public const int MaxKeys = MaxGuests * KeysPerGuest * 4;
}
