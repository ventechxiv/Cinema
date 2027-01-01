namespace Cinema.Shared.Hosting;

/// <summary>
/// A86: limits room-code join requests per client, so one person cannot lock everyone else out.
/// (A81 used one limit for everybody: ten wrong passwords a minute from anywhere blocked every join.)
/// The password has 128 bits, so these limits are about load and noise, not guessing.
/// Not thread-safe: the caller holds a lock.
/// </summary>
public sealed class RoomJoinLimiter
{
    public const int PerClientPerMinute = 10;
    public const int WrongPerClientPerMinute = 5;
    public const int AllPerMinute = 300;
    /// <summary>The client when Caddy named no address (someone on this PC).</summary>
    public const string Direct = "direct";
    private const int MaxClients = 2000;
    private const long Window = 60_000;

    /// <summary>A103: limits for the live-status endpoint (saved rooms ask about once a minute each).</summary>
    public static RoomJoinLimiter ForStatus() => new(perClient: 30, wrongPerClient: WrongPerClientPerMinute, allClients: 1200);

    private readonly int perClient, wrongPerClient, allClients;

    public RoomJoinLimiter(int perClient = PerClientPerMinute, int wrongPerClient = WrongPerClientPerMinute, int allClients = AllPerMinute)
    {
        this.perClient = perClient;
        this.wrongPerClient = wrongPerClient;
        this.allClients = allClients;
    }

    private readonly Queue<long> all = new();
    private readonly Dictionary<string, (Queue<long> Requests, Queue<long> Wrong)> clients = new(StringComparer.Ordinal);

    /// <summary>True when this request may be answered; it is then counted.</summary>
    public bool TryAdmit(string client, long nowMs)
    {
        Trim(all, nowMs);
        if (all.Count >= allClients) return false;
        var c = Get(client, nowMs);
        Trim(c.Requests, nowMs);
        Trim(c.Wrong, nowMs);
        if (c.Requests.Count >= perClient || c.Wrong.Count >= wrongPerClient) return false;
        c.Requests.Enqueue(nowMs);
        all.Enqueue(nowMs);
        return true;
    }

    /// <summary>Counts a refused request (wrong password, old room, bad name) against this client.</summary>
    public void RecordWrong(string client, long nowMs) => Get(client, nowMs).Wrong.Enqueue(nowMs);

    /// <summary>
    /// The client's address from Caddy's X-Forwarded-For (Caddy replaces any value the client sent, unless
    /// told to trust a proxy, so the last entry is the address Caddy saw). "direct" without the header.
    /// </summary>
    public static string ClientOf(IEnumerable<string> headerLines)
    {
        foreach (var h in headerLines)
        {
            if (!h.StartsWith("X-Forwarded-For:", StringComparison.OrdinalIgnoreCase)) continue;
            var last = h["X-Forwarded-For:".Length..].Split(',').LastOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(last) && last.Length <= 64) return last;
        }
        return Direct;
    }

    private (Queue<long> Requests, Queue<long> Wrong) Get(string client, long nowMs)
    {
        if (clients.TryGetValue(client, out var c)) return c;
        if (clients.Count >= MaxClients)
        {
            // Forget clients with nothing in the last minute; that bounds the memory a flood can use.
            foreach (var (key, value) in clients.ToList())
            {
                Trim(value.Requests, nowMs);
                Trim(value.Wrong, nowMs);
                if (value.Requests.Count == 0 && value.Wrong.Count == 0) clients.Remove(key);
            }
        }
        c = (new Queue<long>(), new Queue<long>());
        if (clients.Count < MaxClients) clients[client] = c;
        return c;
    }

    private static void Trim(Queue<long> times, long nowMs)
    {
        while (times.Count > 0 && nowMs - times.Peek() > Window) times.Dequeue();
    }
}
