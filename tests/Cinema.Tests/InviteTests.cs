using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cinema.Shared.Live;

namespace Cinema.Tests;

public class InviteTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private const string Url = "wss://cinema.example.org";

    private static string Make(string url = Url, string room = "movie night", string guest = "Sam", double hours = 6) =>
        InviteCode.Create("key", "secret", url, room, guest, TimeSpan.FromHours(hours), Now);

    private static string Pack(Dictionary<string, string> fields) =>
        InviteCode.Prefix + DevToken.Base64Url(JsonSerializer.SerializeToUtf8Bytes(fields));

    [Fact]
    public void Round_trip_gives_server_room_guest_and_expiry()
    {
        Assert.True(InviteCode.TryParse(Make(), Now, out var invite, out var problem), problem);
        Assert.Equal(Url, invite!.ServerUrl);
        Assert.Equal("movie night", invite.Room);
        Assert.Equal("Sam", invite.GuestName);
        Assert.Equal(Now.AddHours(6), invite.Expires);
    }

    [Fact]
    public void Token_is_watch_only_with_its_own_guest_identity_and_signed_with_the_secret()
    {
        InviteCode.TryParse(Make(), Now, out var a, out _);
        InviteCode.TryParse(Make(), Now, out var b, out _);
        var parts = a!.Token.Split('.');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(Pad(parts[1])));
        var video = doc.RootElement.GetProperty("video");
        Assert.False(video.GetProperty("canPublish").GetBoolean());
        Assert.True(video.GetProperty("canSubscribe").GetBoolean());
        Assert.False(video.GetProperty("canPublishData").GetBoolean());
        Assert.StartsWith("guest-", doc.RootElement.GetProperty("sub").GetString());
        Assert.NotEqual(a.Token.Split('.')[1], b!.Token.Split('.')[1]); // each invite is a different guest
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes("secret"), Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
        Assert.Equal(DevToken.Base64Url(expected), parts[2]);
        Assert.DoesNotContain("secret", Make()); // the code never carries the secret itself
    }

    [Fact]
    public void Wrapped_lines_and_spaces_from_chat_apps_are_ignored()
    {
        var code = Make();
        var wrapped = "  " + string.Join("\r\n", code.Chunk(40).Select(c => new string(c))) + " \n";
        Assert.True(InviteCode.TryParse(wrapped, Now, out _, out var problem), problem);
    }

    [Fact]
    public void Expired_invite_is_refused() =>
        Assert.False(InviteCode.TryParse(Make(hours: 1), Now.AddHours(2), out _, out _));

    [Theory]
    [InlineData("ws://cinema.example.org", false)]
    [InlineData("ws://203.0.113.5:7880", false)]
    [InlineData("ws://127.0.0.1:7880", true)]
    [InlineData("ws://192.168.1.20:7880", true)]
    [InlineData("wss://203.0.113.5", true)]
    public void Unencrypted_addresses_only_for_this_pc_or_home_network(string url, bool allowed)
    {
        if (allowed) Assert.True(InviteCode.TryParse(Make(url), Now, out _, out _));
        else Assert.Throws<ArgumentException>(() => Make(url));
        // A hand-made code with such an address is refused on paste too.
        var token = DevToken.Mint("k", "s", "r", "g", "G", false, true, Now);
        Assert.Equal(allowed, InviteCode.TryParse(Pack(new() { ["u"] = url, ["r"] = "r", ["t"] = token }), Now, out _, out _));
    }

    [Fact]
    public void Publishing_token_is_refused()
    {
        var token = DevToken.Mint("k", "s", "r", "g", "G", canPublish: true, canSubscribe: true, Now);
        Assert.False(InviteCode.TryParse(Pack(new() { ["u"] = Url, ["r"] = "r", ["t"] = token }), Now, out _, out var problem));
        Assert.Contains("broadcast", problem);
    }

    [Fact]
    public void Token_for_another_room_is_refused()
    {
        var token = DevToken.Mint("k", "s", "other", "g", "G", false, true, Now);
        Assert.False(InviteCode.TryParse(Pack(new() { ["u"] = Url, ["r"] = "r", ["t"] = token }), Now, out _, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("cinema-invite-1:")]
    [InlineData("cinema-invite-1:!!!!")]
    [InlineData("cinema-invite-1:e30")] // {}
    public void Junk_is_refused(string? text) => Assert.False(InviteCode.TryParse(text, Now, out _, out _));

    [Fact]
    public void Oversized_paste_is_refused() =>
        Assert.False(InviteCode.TryParse(InviteCode.Prefix + new string('a', InviteCode.MaxLength), Now, out _, out _));

    [Fact]
    public void Bad_inputs_are_refused_when_creating()
    {
        Assert.Throws<ArgumentException>(() => Make(room: "bad/room"));
        Assert.Throws<ArgumentException>(() => Make(guest: ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(hours: 24 * 30));
    }

    [Fact]
    public void Short_code_fits_an_in_game_tell()
    {
        var code = InviteCode.Create("APIabcdefghijk", "secret", "wss://somebody-long.duckdns.org", "movie night", "Firstname", TimeSpan.FromDays(7), Now);
        Assert.StartsWith(InviteCode.ShortPrefix, code);
        Assert.True(code.Length < 220, $"{code.Length} characters");
        Assert.True($"/tell Firstname Lastname@Ravana {code}".Length <= 500);
        Assert.All(code[InviteCode.ShortPrefix.Length..], c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
    }

    [Fact]
    public void Rebuilt_token_is_exactly_the_one_the_host_signed()
    {
        Assert.True(InviteCode.TryParse(Make(), Now, out var invite, out _));
        using var doc = JsonDocument.Parse(Convert.FromBase64String(Pad(invite!.Token.Split('.')[1])));
        var identity = doc.RootElement.GetProperty("sub").GetString()!;
        Assert.Equal(DevToken.Mint("key", "secret", "movie night", identity, "Sam", false, true, Now, TimeSpan.FromHours(6)), invite.Token);
    }

    [Fact]
    public void Long_codes_from_older_versions_still_work()
    {
        var token = DevToken.Mint("key", "secret", "movie night", "guest-0011223344556677", "Sam", false, true, Now, TimeSpan.FromHours(6));
        Assert.True(InviteCode.TryParse(Pack(new() { ["u"] = Url, ["r"] = "movie night", ["t"] = token }), Now, out var invite, out var problem), problem);
        Assert.Equal("Sam", invite!.GuestName);
    }

    [Fact]
    public void Short_code_is_found_inside_a_tell()
    {
        var code = Make();
        Assert.Equal(code, InviteCode.FindShortCode($"{code} see you there!"));
        Assert.Equal(code, InviteCode.FindShortCode("watch with us: " + code));
        Assert.Null(InviteCode.FindShortCode("no invite here"));
        Assert.Null(InviteCode.FindShortCode(null));
    }

    [Fact]
    public void Cut_off_or_altered_short_codes_are_refused()
    {
        var code = Make();
        Assert.False(InviteCode.TryParse(code[..^5], Now, out _, out var problem));
        Assert.Contains("damaged", problem);
        Assert.False(InviteCode.TryParse(code + "AAAA", Now, out _, out _));
        Assert.False(InviteCode.TryParse(InviteCode.ShortPrefix + "AwAA", Now, out _, out _)); // wrong version
    }

    private static string Pad(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        return b.PadRight(b.Length + (4 - b.Length % 4) % 4, '=');
    }
}

/// <summary>A97: right-click invites send no character name unless the host opts in.</summary>
public class RightClickGuestNameTests
{
    [Fact]
    public void Default_is_guest() =>
        Assert.Equal("Guest", Cinema.Shared.Live.LiveText.RightClickGuestName("Mira Starfall", useFirstName: false));

    [Fact]
    public void Opt_in_uses_the_first_name() =>
        Assert.Equal("Mira", Cinema.Shared.Live.LiveText.RightClickGuestName("Mira Starfall", useFirstName: true));

    [Fact]
    public void Unusable_first_names_fall_back_to_guest() =>
        Assert.Equal("Guest", Cinema.Shared.Live.LiveText.RightClickGuestName("  ", useFirstName: true));
}

/// <summary>A166: the name others in a room see.</summary>
public class RoomNameTests
{
    [Theory]
    [InlineData("Star", "Mira Starfall", true, "Star")]      // a typed name wins
    [InlineData(" Star ", "Mira Starfall", true, "Star")]
    [InlineData("", "Mira Starfall", true, "Mira")]          // never the surname
    [InlineData("   ", "Mira Starfall", true, "Mira")]
    [InlineData(null, "Mira Starfall", true, "Mira")]
    [InlineData("", "Mira Starfall", false, "KittyCast user")]
    [InlineData("", "", true, "KittyCast user")]             // not logged in
    [InlineData("", null, true, "KittyCast user")]
    [InlineData("a\nb", "Mira Starfall", true, "Mira")]
    public void Typed_then_first_name_then_generic(string? typed, string? character, bool useFirst, string expected) =>
        Assert.Equal(expected, Cinema.Shared.Live.LiveText.RoomName(typed, character, useFirst));
}
