using Cinema.Shared.Community;
using Cinema.Shared.Live;

namespace Cinema.Tests;

/// <summary>A102, A104, A105: saved rooms, live-now polling schedule, notifications.</summary>
public class CommunityTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 20, 0, 0, DateTimeKind.Utc);
    private static string Code(string room = "Movie night", string server = "wss://203.0.113.7", string? pw = null) =>
        RoomCode.Create(server, room, pw ?? RoomCode.NewPassword());

    [Fact]
    public void Remember_adds_newest_first_and_caps_at_twenty()
    {
        var list = new List<SavedRoom>();
        for (var i = 0; i < 25; i++) SavedRooms.Remember(list, Code("Room " + i), T0.AddMinutes(i));
        Assert.Equal(SavedRooms.Max, list.Count);
        Assert.Equal("Room 24", list[0].Room);
        Assert.DoesNotContain(list, r => r.Room == "Room 0");
    }

    [Fact]
    public void A_new_room_code_replaces_the_old_one_and_keeps_notify()
    {
        var list = new List<SavedRoom>();
        var old = SavedRooms.Remember(list, Code(), T0, "Mira");
        old.Notify = true;
        var fresh = Code();
        SavedRooms.Remember(list, fresh, T0.AddDays(1));
        var only = Assert.Single(list);
        Assert.Equal(fresh, only.Code);
        Assert.True(only.Notify);
        Assert.Equal("Mira", only.Host);
        Assert.Equal(T0.AddDays(1), only.LastJoinedUtc);
    }

    [Fact]
    public void Same_room_name_on_another_server_is_another_entry()
    {
        var list = new List<SavedRoom>();
        SavedRooms.Remember(list, Code(server: "wss://203.0.113.7"), T0);
        SavedRooms.Remember(list, Code(server: "wss://198.51.100.9"), T0);
        Assert.Equal(2, list.Count);
    }

    [Fact]
    public void Host_names_are_checked_and_forget_works()
    {
        var list = new List<SavedRoom>();
        var code = Code();
        SavedRooms.Remember(list, code, T0, "  ");
        Assert.Equal("", list[0].Host);
        Assert.True(SavedRooms.SetHost(list, SavedRooms.KeyOf(code), "Mira"));
        Assert.False(SavedRooms.SetHost(list, SavedRooms.KeyOf(code), "Mira"));
        Assert.False(SavedRooms.SetHost(list, SavedRooms.KeyOf(code), new string('x', 200)));
        Assert.True(SavedRooms.Forget(list, SavedRooms.KeyOf(code)));
        Assert.Empty(list);
    }

    [Fact]
    public void Each_room_is_asked_once_a_minute()
    {
        var s = new LiveNowSchedule();
        s.SetRooms(["a", "b"], 0);
        Assert.Equal(2, s.TakeDue(0).Count);
        Assert.Empty(s.TakeDue(1000)); // in flight
        s.Report("a", new(LiveNowState.Offline), 1000);
        Assert.Empty(s.TakeDue(60_000));
        Assert.Equal(["a"], s.TakeDue(61_000));
    }

    [Fact]
    public void Unreachable_rooms_back_off_to_fifteen_minutes()
    {
        Assert.Equal(60_000, LiveNowSchedule.BackoffMs(1));
        Assert.Equal(120_000, LiveNowSchedule.BackoffMs(2));
        Assert.Equal(480_000, LiveNowSchedule.BackoffMs(4));
        Assert.Equal(900_000, LiveNowSchedule.BackoffMs(5));
        Assert.Equal(900_000, LiveNowSchedule.BackoffMs(50));
        var s = new LiveNowSchedule();
        s.SetRooms(["a"], 0);
        s.TakeDue(0);
        s.Report("a", new(LiveNowState.Unreachable), 0);
        s.TakeDue(60_000);
        s.Report("a", new(LiveNowState.Unreachable), 60_000);
        Assert.Empty(s.TakeDue(179_000));
        Assert.Single(s.TakeDue(180_000));
        s.Report("a", new(LiveNowState.Live, 2), 180_000); // an answer resets the backoff
        Assert.Single(s.TakeDue(240_000));
    }

    [Fact]
    public void Too_old_hosts_are_never_asked_again()
    {
        var s = new LiveNowSchedule();
        s.SetRooms(["a"], 0);
        s.TakeDue(0);
        s.Report("a", LiveNowSchedule.FromHttp(404, null, 0), 0);
        Assert.Empty(s.TakeDue(long.MaxValue - 1));
        Assert.Null(s.NextDueMs("a"));
        s.SetRooms(["a"], 5); // still listed: stays too old until the plugin reloads
        Assert.Equal(LiveNowState.TooOld, s.StateOf("a").State);
    }

    [Fact]
    public void Removed_rooms_are_dropped_and_at_most_twenty_are_kept()
    {
        var s = new LiveNowSchedule();
        s.SetRooms(Enumerable.Range(0, 30).Select(i => "r" + i), 0);
        Assert.Equal(20, s.TakeDue(0).Count);
        s.SetRooms(["r0"], 0);
        Assert.Equal(LiveNowState.Unknown, s.StateOf("r5").State);
    }

    [Fact]
    public void Went_live_only_from_a_known_not_live_state()
    {
        var s = new LiveNowSchedule();
        s.SetRooms(["a"], 0);
        Assert.False(s.Report("a", new(LiveNowState.Live, 1), 0)); // first answer: no notification
        Assert.False(s.Report("a", new(LiveNowState.Live, 2), 0));
        s.Report("a", new(LiveNowState.Offline), 0);
        Assert.True(s.Report("a", new(LiveNowState.Live, 1), 0));
        for (var i = 1; i < LiveNowSchedule.GoneAfter; i++) s.Report("a", new(LiveNowState.Unreachable), 0);
        Assert.False(s.Report("a", new(LiveNowState.Live, 1), 0)); // A160: a hiccup, it was live all along
        for (var i = 0; i < LiveNowSchedule.GoneAfter; i++) s.Report("a", new(LiveNowState.Unreachable), 0);
        Assert.True(s.Report("a", new(LiveNowState.Live, 1), 0)); // the host was really away
        s.Report("a", new(LiveNowState.Offline), 0);
        s.Report("a", new(LiveNowState.Unreachable), 0);
        Assert.True(s.Report("a", new(LiveNowState.Live, 1), 0)); // not live before the hiccup
    }

    [Theory]
    [InlineData(200, true, 3, LiveNowState.Live, 3)]
    [InlineData(200, false, 3, LiveNowState.Offline, 0)]
    [InlineData(200, null, 0, LiveNowState.Unreachable, 0)]
    [InlineData(403, null, 0, LiveNowState.OldCode, 0)]
    [InlineData(404, null, 0, LiveNowState.TooOld, 0)]
    [InlineData(502, null, 0, LiveNowState.Offline, 0)]
    [InlineData(429, null, 0, LiveNowState.Unreachable, 0)]
    public void Http_answers_map_to_states(int status, bool? live, int viewers, LiveNowState state, int shownViewers) =>
        Assert.Equal(new LiveNowResult(state, shownViewers), LiveNowSchedule.FromHttp(status, live, viewers));

    [Fact]
    public void Notifications_at_most_once_per_room_per_thirty_minutes()
    {
        var g = new LiveNotifyGate();
        g.WentLive("a", T0);
        Assert.Equal(["a"], g.TakeReady(false, T0));
        g.WentLive("a", T0.AddMinutes(10));
        Assert.Empty(g.TakeReady(false, T0.AddMinutes(10)));
        g.WentLive("a", T0.AddMinutes(31));
        Assert.Equal(["a"], g.TakeReady(false, T0.AddMinutes(31)));
    }

    [Fact]
    public void Notifications_wait_while_busy()
    {
        var g = new LiveNotifyGate();
        g.WentLive("a", T0);
        g.WentLive("b", T0);
        g.WentLive("a", T0);
        Assert.Empty(g.TakeReady(true, T0));
        Assert.Equal(["a", "b"], g.TakeReady(false, T0.AddMinutes(5)));
    }
}
