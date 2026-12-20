using Cinema.Shared.Community;
using Cinema.Shared.Live;

namespace Cinema.Tests;

/// <summary>A102: saved rooms.</summary>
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
        Assert.True(SavedRooms.SetHost(list, code, "Mira"));
        Assert.False(SavedRooms.SetHost(list, code, "Mira"));
        Assert.False(SavedRooms.SetHost(list, code, new string('x', 200)));
        Assert.True(SavedRooms.Forget(list, code));
        Assert.Empty(list);
    }
}
