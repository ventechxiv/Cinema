using Cinema.Plugin.UI;
using Cinema.Shared.Community;
using Cinema.Shared.Live;

namespace Cinema.Tests;

/// <summary>A115, A116: the theme's contrast, and the "My rooms" rules on Home.</summary>
public class HomeTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 20, 0, 0, DateTimeKind.Utc);
    private const string Server = "wss://203.0.113.7";

    private static string Code(string room = "Movie night", string server = Server) => RoomCode.Create(server, room, RoomCode.NewPassword());

    private static string Invite(string room = "Movie night", double hours = 6, string server = Server) =>
        InviteCode.Create("key", new string('s', 40), server, room, "Mira", TimeSpan.FromHours(hours), new DateTimeOffset(T0));

    [Fact]
    public void Every_text_and_background_pair_is_readable()
    {
        var bad = Theme.TextPairs().Select(p => (p.Name, Ratio: Theme.Contrast(p.Fg, p.Bg))).Where(p => p.Ratio < 4.5f)
            .Select(p => $"{p.Name}: {p.Ratio:0.00}").ToList();
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        Assert.Equal(21f, Theme.Contrast(new(0, 0, 0, 1), new(1, 1, 1, 1)), 2); // the formula itself
    }

    [Fact]
    public void Only_the_exact_code_the_player_trusted_joins_by_itself()
    {
        var list = new List<SavedRoom>();
        string code = Code(), newCode = Code();
        Assert.False(SavedRooms.Trust(list, code)); // not joined yet
        SavedRooms.Remember(list, code, T0);
        Assert.False(SavedRooms.IsTrusted(list, code)); // off until chosen
        Assert.True(SavedRooms.Trust(list, code));
        Assert.True(SavedRooms.IsTrusted(list, code));
        Assert.False(SavedRooms.IsTrusted(list, newCode));                                 // same room, other password
        Assert.False(SavedRooms.IsTrusted(list, Code(server: "wss://198.51.100.9")));      // same name on another server
        SavedRooms.Remember(list, code, T0.AddHours(1));
        Assert.True(SavedRooms.IsTrusted(list, code));
        SavedRooms.Remember(list, newCode, T0.AddHours(2)); // the host made a new code: ask again
        Assert.False(SavedRooms.IsTrusted(list, newCode));
        Assert.False(SavedRooms.IsTrusted(list, code));
    }

    [Fact]
    public void A_starred_room_wins_and_may_take_over_only_from_rooms_without_a_star()
    {
        SavedRoom Room(string name, bool star, bool auto = true) => new() { Code = Code(name), Room = name, AutoJoin = auto, Favorite = star };
        SavedRoom plain = Room("Plain", false), star = Room("Star", true), star2 = Room("Star 2", true);
        Assert.Same(star, SavedRooms.PickWentLive([plain, star], watching: false, null));
        Assert.Same(plain, SavedRooms.PickWentLive([plain], watching: false, null));
        Assert.Same(star, SavedRooms.PickWentLive([plain, star], watching: true, plain));
        Assert.Same(star, SavedRooms.PickWentLive([star], watching: true, null)); // watching a room that isn't saved
        Assert.Null(SavedRooms.PickWentLive([plain], watching: true, null));
        Assert.Null(SavedRooms.PickWentLive([star2], watching: true, star));
        Assert.Null(SavedRooms.PickWentLive([Room("No auto-join", true, auto: false)], watching: false, null));
    }

    [Fact]
    public void A_full_list_drops_a_room_without_a_star_first()
    {
        var list = new List<SavedRoom>();
        for (var i = 0; i < SavedRooms.Max; i++) SavedRooms.Remember(list, Code($"Room {i}"), T0.AddMinutes(i));
        list[^1].Favorite = true;
        Assert.Equal("Room 1", SavedRooms.SaveForLater(list, Code("New"), T0.AddHours(1)).Dropped?.Room);
        Assert.Contains(list, r => r.Room == "Room 0");
        Assert.Equal(SavedRooms.Max, list.Count);
    }

    [Fact]
    public void A_watched_room_is_over_a_minute_after_its_host_left_but_not_while_waiting_for_one()
    {
        var ended = new EndedRoom();
        ended.Update("a", false, T0);
        Assert.False(ended.IsOver(T0.AddHours(1))); // nobody was live yet: waiting
        ended.Update("a", true, T0);
        ended.Update("a", false, T0.AddSeconds(59));
        Assert.False(ended.IsOver(T0.AddSeconds(59)));
        Assert.True(ended.IsOver(T0.AddSeconds(60)));
        ended.Update("a", true, T0.AddSeconds(61)); // back
        Assert.False(ended.IsOver(T0.AddSeconds(62)));
        ended.Update("b", false, T0.AddHours(1));   // another room
        Assert.False(ended.IsOver(T0.AddHours(2)));
    }

    [Fact]
    public void Someone_who_just_left_a_trusted_room_is_not_pulled_back()
    {
        var gate = new AutoJoinGate();
        Assert.True(gate.TryTake("a", T0));
        Assert.False(gate.TryTake("a", T0.AddSeconds(30)));             // the code posted again and again
        Assert.True(gate.TryTake("a", T0 + AutoJoinGate.BetweenTries)); // the host stopped and is live again: followed
        gate.Left("a", T0.AddHours(1));
        Assert.False(gate.TryTake("a", T0.AddHours(1).AddMinutes(9)));
        Assert.True(gate.IsQuiet("a", T0.AddHours(1).AddMinutes(9)));
        Assert.True(gate.TryTake("b", T0.AddHours(1)));
        Assert.True(gate.TryTake("a", T0.AddHours(1) + AutoJoinGate.AfterLeaving));
    }

    [Fact]
    public void A_trusted_room_that_goes_live_waits_for_the_end_of_a_duty()
    {
        var gate = new AutoJoinGate();
        gate.WentLive("a");
        gate.WentLive("a");
        Assert.Empty(gate.TakeReady(busy: true));
        Assert.Equal(["a"], gate.TakeReady(busy: false));
        Assert.Empty(gate.TakeReady(busy: false));
    }

    [Fact]
    public void An_invite_is_saved_with_its_expiry_and_removed_when_it_expires()
    {
        var list = new List<SavedRoom>();
        SavedRooms.Remember(list, Invite(hours: 6), T0);
        SavedRooms.Remember(list, Code("Other"), T0);
        var invite = Assert.Single(list, r => r.IsInvite());
        Assert.Equal(T0.AddHours(6), invite.ExpiresUtc);
        Assert.False(SavedRooms.RemoveExpired(list, T0.AddHours(6).AddSeconds(-1)));
        Assert.True(SavedRooms.RemoveExpired(list, T0.AddHours(6)));
        Assert.Equal("Other", Assert.Single(list).Room); // room codes never expire
        Assert.False(SavedRooms.RemoveExpired(list, T0.AddYears(5)));
    }

    [Fact]
    public void An_expired_invite_cannot_be_saved()
    {
        var list = new List<SavedRoom>();
        Assert.Throws<ArgumentException>(() => SavedRooms.SaveForLater(list, Invite(hours: 6), T0.AddHours(7)));
        Assert.Empty(list);
    }

    [Fact]
    public void Save_for_later_adds_the_room_without_joining()
    {
        var list = new List<SavedRoom>();
        var saved = SavedRooms.SaveForLater(list, Code(), T0);
        Assert.False(saved.AlreadySaved);
        Assert.Equal(default, Assert.Single(list).LastJoinedUtc);
        SavedRooms.Remember(list, list[0].Code, T0.AddHours(1));
        Assert.Equal(T0.AddHours(1), Assert.Single(list).LastJoinedUtc);
    }

    [Fact]
    public void Saving_the_same_room_twice_keeps_one_row_and_what_was_known()
    {
        var list = new List<SavedRoom>();
        SavedRooms.Remember(list, Code(), T0, "Mira").Notify = true;
        SavedRooms.Remember(list, Code("Other"), T0);
        var fresh = Code(server: Server.ToUpperInvariant().Replace("WSS", "wss") + "/");
        var again = SavedRooms.SaveForLater(list, fresh, T0.AddDays(1));
        Assert.True(again.AlreadySaved);
        Assert.Equal(2, list.Count);
        Assert.Equal("Other", list[0].Room); // saving is not joining: the order stays
        Assert.Equal((fresh, "Mira", true, T0), (list[1].Code, list[1].Host, list[1].Notify, list[1].LastJoinedUtc));
    }

    [Fact]
    public void A_room_code_and_an_invite_to_the_same_room_share_one_row_and_the_room_code_wins()
    {
        var list = new List<SavedRoom>();
        SavedRooms.Remember(list, Invite(), T0);
        var code = Code();
        SavedRooms.SaveForLater(list, code, T0);
        Assert.Equal((code, false), (Assert.Single(list).Code, list[0].IsInvite()));
        SavedRooms.Remember(list, Invite(), T0.AddMinutes(1));
        Assert.Equal(code, Assert.Single(list).Code);
        Assert.Equal(T0.AddMinutes(1), list[0].LastJoinedUtc);
        // The host made a new room code, so the old one is refused: the invite is what works now.
        var invite = Invite();
        SavedRooms.Remember(list, invite, T0.AddMinutes(2), roomCodeDead: true);
        Assert.Equal((invite, true), (Assert.Single(list).Code, list[0].IsInvite()));
    }

    [Fact]
    public void Save_for_later_keeps_twenty_and_says_which_room_was_dropped()
    {
        var list = new List<SavedRoom>();
        for (var i = 0; i < SavedRooms.Max; i++) Assert.Null(SavedRooms.SaveForLater(list, Code("Room " + i), T0).Dropped);
        var result = SavedRooms.SaveForLater(list, Code("One more"), T0);
        Assert.Equal("Room 0", result.Dropped?.Room);
        Assert.Equal(SavedRooms.Max, list.Count);
        Assert.Equal("One more", list[0].Room);
        // An expired invite makes room before a real room is dropped.
        SavedRooms.Remember(list, Invite("Soon gone", 1), T0);
        Assert.Null(SavedRooms.SaveForLater(list, Code("Later"), T0.AddHours(2)).Dropped);
    }

    [Fact]
    public void Your_own_room_is_pinned_first_and_not_listed_twice()
    {
        var list = new List<SavedRoom>();
        SavedRooms.Remember(list, Code("Mine"), T0);
        SavedRooms.Remember(list, Code("Theirs"), T0);
        var own = new OwnRoom("Mine", null, 3, SavedRooms.KeyOf(Server, "Mine"));
        var rows = SavedRooms.Rows(list, own);
        Assert.Equal(2, rows.Count);
        Assert.Same(own, rows[0].Own);
        Assert.Equal("Theirs", rows[1].Saved?.Room);
        Assert.Equal(["Theirs", "Mine"], SavedRooms.Rows(list, null).Select(r => r.Saved!.Room)); // back when not hosting
        Assert.Equal(2, list.Count); // pinning changes nothing in the saved list
    }

    [Fact]
    public void Damaged_entries_have_no_key_and_go_away()
    {
        var list = new List<SavedRoom> { new() { Code = "nonsense" }, new() { Code = "x", ExpiresUtc = T0.AddDays(1) } };
        SavedRooms.SaveForLater(list, Code(), T0);
        Assert.Equal("Movie night", Assert.Single(list).Room);
    }

    [Fact]
    public void Pasted_text_may_be_a_code_a_wrapped_code_or_a_chat_message()
    {
        var now = new DateTimeOffset(T0);
        var code = Code();
        var invite = Invite();
        foreach (var text in new[] { code, "come watch! " + code + " starts at 8", code[..30] + "\r\n" + code[30..] })
        {
            Assert.True(PastedCode.TryParse(text, now, out var p, out var problem), problem);
            Assert.Equal((code, true, "Movie night"), (p!.Code, p.RoomCode is not null, p.Room));
        }
        foreach (var text in new[] { invite, "here: " + invite + " enjoy", invite[..40] + "\n" + invite[40..] })
        {
            Assert.True(PastedCode.TryParse(text, now, out var p, out var problem), problem);
            Assert.Equal((invite, "Mira"), (p!.Code, p.Invite?.GuestName));
        }
        Assert.True(PastedCode.TryParse(code, now, out var a, out _) && PastedCode.TryParse(invite, now, out var b, out _) && a!.Key == b!.Key);
        foreach (var text in new[] { null, "", "  ", "hello", code[..40], invite[..40], new string('x', 7000) })
        {
            Assert.False(PastedCode.TryParse(text, now, out var none, out var why));
            Assert.Null(none);
            Assert.False(string.IsNullOrEmpty(why));
        }
        Assert.False(PastedCode.TryParse(invite, now.AddDays(1), out _, out var expired));
        Assert.Contains("expired", expired);
    }
}
