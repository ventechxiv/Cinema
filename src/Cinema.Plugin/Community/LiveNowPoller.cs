using System.Collections.Concurrent;
using System.Net.Http.Json;
using Cinema.Shared.Community;
using Cinema.Shared.Live;

namespace Cinema.Plugin.Community;

/// <summary>
/// A104: asks each saved room's host whether it is live (POST https://host/cinema/status), in the background,
/// never on the draw thread: at most once a minute per room, only while logged in, at most 20 rooms, backoff to
/// 15 minutes when a host does not answer, and never again (until reload) for hosts too old to answer.
/// </summary>
internal sealed class LiveNowPoller : IDisposable
{
    private readonly HttpClient http;
    private readonly object sync = new();
    private readonly LiveNowSchedule schedule = new();
    private Dictionary<string, RoomCodeInfo> rooms = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private volatile bool loggedIn;

    /// <summary>Rooms that just went from not live to live (keys); drained on the draw thread.</summary>
    public ConcurrentQueue<string> WentLive { get; } = new();

    public LiveNowPoller(Action<string>? log)
    {
        http = SafeHttp.Create(TimeSpan.FromSeconds(10), "Live status", log);
        loop = Task.Run(() => RunAsync(stop.Token));
    }

    public bool LoggedIn { set => loggedIn = value; }

    /// <summary>Called from the draw thread when the saved list changes.</summary>
    public void SetRooms(IEnumerable<SavedRoom> saved)
    {
        var next = new Dictionary<string, RoomCodeInfo>(StringComparer.Ordinal);
        foreach (var r in saved.Take(SavedRooms.Max))
            if (RoomCode.TryParse(r.Code, out var info, out _)) next[SavedRooms.KeyOf(info!)] = info!;
        lock (sync)
        {
            rooms = next;
            schedule.SetRooms(next.Keys, Environment.TickCount64);
        }
    }

    public LiveNowResult StateOf(string key)
    {
        lock (sync) return schedule.StateOf(key);
    }

    /// <summary>Seconds until the room is asked again, or null when it won't be.</summary>
    public int? SecondsUntilNext(string key)
    {
        lock (sync)
            return schedule.NextDueMs(key) is { } due ? (int)Math.Max(0, (due - Environment.TickCount64) / 1000) : null;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(5000, ct); }
            catch (OperationCanceledException) { return; }
            if (!loggedIn) continue;
            List<(string Key, RoomCodeInfo Info)> due;
            lock (sync) due = schedule.TakeDue(Environment.TickCount64).Where(rooms.ContainsKey).Select(k => (k, rooms[k])).ToList();
            foreach (var (key, info) in due)
            {
                if (ct.IsCancellationRequested) return;
                var result = await AskAsync(info, ct);
                bool wentLive;
                lock (sync) wentLive = schedule.Report(key, result, Environment.TickCount64);
                if (wentLive) WentLive.Enqueue(key);
            }
        }
    }

    private async Task<LiveNowResult> AskAsync(RoomCodeInfo info, CancellationToken ct)
    {
        try
        {
            using var content = new ByteArrayContent(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new RoomStatusRequest(info.Room, info.Password)));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var response = await http.PostAsync(RoomCode.StatusUri(info.ServerUrl), content, ct);
            RoomStatusReply? reply = null;
            if ((int)response.StatusCode == 200)
            {
                try { reply = await response.Content.ReadFromJsonAsync<RoomStatusReply>(ct); }
                catch (Exception) { /* not KittyCast's answer */ }
            }
            return LiveNowSchedule.FromHttp((int)response.StatusCode, reply?.Live, reply?.Viewers ?? 0);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new(LiveNowState.Unreachable);
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { loop.Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        stop.Dispose();
        http.Dispose();
    }
}
