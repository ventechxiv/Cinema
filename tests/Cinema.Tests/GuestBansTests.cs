using System.Text.Json;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;

namespace Cinema.Tests;

/// <summary>A167: removing and banning guests.</summary>
public class GuestBansTests
{
    private static readonly string Install = GuestBans.GuestId("install-1", "wss://a.example");

    [Fact]
    public void A_ban_covers_the_pass_the_address_and_the_install()
    {
        var bans = new GuestBans();
        bans.Remember("room-1", "203.0.113.9", Install);
        bans.Remember("room-2", "203.0.113.10", null);
        Assert.Equal(3, bans.Ban("room-1", out var passOnly).Count);
        Assert.False(passOnly);
        Assert.True(bans.IsBannedPass("room-1"));
        Assert.True(bans.IsBanned("203.0.113.9", null));      // same address, older KittyCast
        Assert.True(bans.IsBanned("198.51.100.1", Install));  // new address, same install
        Assert.False(bans.IsBanned("203.0.113.10", null));
        Assert.False(bans.IsBannedPass("room-2"));
        Assert.False(bans.IsBanned(null, null));
        bans.Remember("room-3", "203.0.113.9", null);         // a pass given to the banned address
        Assert.True(bans.IsBannedPass("room-3"));
    }

    [Fact]
    public void An_invite_guest_is_banned_by_the_pass_only()
    {
        var bans = new GuestBans();
        Assert.Single(bans.Ban("guest-1", out var passOnly));
        Assert.True(passOnly);
        Assert.True(bans.IsBannedPass("guest-1"));
        Assert.False(bans.IsBannedPass("guest-2"));
    }

    [Fact]
    public void Bans_survive_a_restart_through_the_saved_list_and_can_be_undone()
    {
        var salt = GuestBans.NewSalt();
        var first = new GuestBans();
        first.Set(salt, []);
        first.Remember("room-1", "203.0.113.9", Install);
        var list = new List<BannedGuest>();
        GuestBans.Save(list, "Robin", first.Ban("room-1", out _), DateTime.UnixEpoch);

        var second = new GuestBans();
        second.Set(salt, GuestBans.KeysOf(list));
        Assert.True(second.IsBanned("203.0.113.9", null));
        Assert.DoesNotContain("203.0.113.9", JsonSerializer.Serialize(list)); // never the address itself
        list.Clear();
        second.Set(salt, GuestBans.KeysOf(list));
        Assert.False(second.IsBanned("203.0.113.9", Install));
    }

    [Fact]
    public void Banning_the_same_person_again_updates_their_line()
    {
        string K(char c) => new(c, 32);
        var list = new List<BannedGuest>();
        GuestBans.Save(list, "Robin", [K('a'), K('b')], DateTime.UnixEpoch);
        GuestBans.Save(list, "Other", [K('d')], DateTime.UnixEpoch);
        GuestBans.Save(list, "Robin 2", [K('c'), K('b')], DateTime.UnixEpoch);
        Assert.Equal(["Robin 2", "Other"], list.Select(b => b.Name));
        Assert.Equal([K('c'), K('b'), K('a')], list[0].Keys);
        for (var i = 0; i < GuestBans.MaxGuests + 5; i++) GuestBans.Save(list, "n", [i.ToString("x32")], DateTime.UnixEpoch);
        Assert.Equal(GuestBans.MaxGuests, list.Count);
        list[1].Keys = null!; // a hand-edited settings file must not lose a new ban
        GuestBans.Save(list, "New", [K('e')], DateTime.UnixEpoch);
        Assert.Equal("New", list[0].Name);
        list[0].Keys = ["not a key"];
        Assert.DoesNotContain("not a key", GuestBans.KeysOf(list));
    }

    [Fact]
    public void A_damaged_saved_list_is_cleaned()
    {
        Assert.Empty(GuestBans.Clean(null));
        var one = Assert.Single(GuestBans.Clean([null!, new BannedGuest { Name = null!, Keys = null! }]));
        Assert.Equal("", one.Name);
        Assert.Empty(one.Keys);
    }

    [Fact]
    public void The_id_a_guest_sends_differs_per_host_and_hides_the_install()
    {
        Assert.True(GuestBans.IsHex(Install));
        Assert.Equal(Install, GuestBans.GuestId("install-1", "WSS://A.example:443/"));
        Assert.NotEqual(Install, GuestBans.GuestId("install-1", "wss://b.example"));
        Assert.NotEqual(Install, GuestBans.GuestId("install-2", "wss://a.example"));
    }

    [Fact]
    public void Only_the_broadcaster_pass_may_remove_people()
    {
        var now = DateTimeOffset.UnixEpoch;
        string Body(string token) => System.Text.Encoding.UTF8.GetString(InviteCode.FromBase64Url(token.Split('.')[1]));
        Assert.Contains("\"roomAdmin\":true", Body(DevToken.Mint("key", "secret", "r", "a-pub", "n", true, false, now, null, roomAdmin: true)));
        Assert.DoesNotContain("roomAdmin", Body(DevToken.Mint("key", "secret", "r", "a", "n", false, true, now)));
        var password = RoomCode.NewPassword();
        var guest = RoomCode.Answer(new("r", password, "n", Install), "r", password, "key", "secret", now).Token!;
        Assert.DoesNotContain("roomAdmin", Body(guest));
        Assert.StartsWith("room-", DevToken.IdentityOf(guest));
        Assert.Null(DevToken.IdentityOf("junk"));
    }

    [Fact]
    public void Messages_round_trip_and_hostile_ones_are_refused()
    {
        var key = new string('a', 32);
        foreach (var m in new IpcMessage[] { new RoomBans(key, [key]), new RoomBans(key, []), new RemoveGuest(1, "room-1", "Robin", true),
            new GuestRemoved("Robin", true, null, [key], false), new GuestRemoved("Robin", false, "why", [], false),
            new LiveStatus(1, LiveState.Live, null, 2, 30, 1280, 720, null, ["A", "B"], 0, ["room-1", ""]) })
        {
            Assert.Null(IpcValidator.Validate(m));
            var json = JsonSerializer.Serialize(m);
            Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<IpcMessage>(json)));
        }
        Assert.Equal("salt", IpcValidator.Validate(new RoomBans("x", [])));
        Assert.Equal("keys", IpcValidator.Validate(new RoomBans(key, ["x"])));
        Assert.Equal("identity", IpcValidator.Validate(new RemoveGuest(1, "a b", "Robin", false)));
        Assert.Equal("name", IpcValidator.Validate(new RemoveGuest(1, "a", "", false)));
        Assert.Equal("banKeys", IpcValidator.Validate(new GuestRemoved("Robin", true, null, [], false)));
        Assert.Equal("viewerIds", IpcValidator.Validate(new LiveStatus(1, LiveState.Live, null, 2, 30, 1280, 720, null, ["A", "B"], 0, ["room-1"])));
        Assert.Equal("viewerIds", IpcValidator.Validate(new LiveStatus(1, LiveState.Live, null, 1, 30, 1280, 720, null, ["A"], 0, ["a/b"])));
    }

    [Fact]
    public void Being_removed_by_the_host_is_noticed_once_and_only_then()
    {
        var sent = new List<IpcMessage>();
        var live = new LiveController(sent.Add);
        live.OnConnected();
        var token = DevToken.Mint("key", "secret", "r", "a", "n", false, true, DateTimeOffset.UtcNow);
        Assert.Equal(WatchResult.Sent, live.RequestWatch("ws://127.0.0.1:7880", token, "r", 1, false));
        Assert.Equal("a", live.WatchIdentity);
        live.Handle(new WatchStatus(((StartWatch)sent[^1]).WatchId, LiveState.Failed, LiveText.RemovedByHost, null, 0, false));
        Assert.Null(live.WatchIdentity); // an invite tried out here may be a friend's next
        Assert.True(live.TakeRemovedByHost());
        Assert.False(live.TakeRemovedByHost());
        live.RequestWatch("ws://127.0.0.1:7880", token, "r", 1, false);
        live.Handle(new WatchStatus(((StartWatch)sent[^1]).WatchId, LiveState.Failed, "other", null, 0, false));
        Assert.False(live.TakeRemovedByHost());
        Assert.False(live.RemoveGuest("room-1", "Robin", true)); // not live
    }
}
