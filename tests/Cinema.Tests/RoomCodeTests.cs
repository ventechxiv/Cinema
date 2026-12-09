using System.Text;
using System.Text.Json;
using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;

namespace Cinema.Tests;

public class RoomCodeTests
{
    private const string Url = "wss://203.0.113.7";
    private const string Key = "CINEMA0011AABBCC";
    private static readonly string Secret = new('s', 64);
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Room_code_round_trips_and_is_short_enough_for_chat()
    {
        var password = RoomCode.NewPassword();
        Assert.True(RoomCode.IsPassword(password));
        var code = RoomCode.Create(Url, "Movie Night", password);
        Assert.StartsWith(RoomCode.Prefix, code);
        Assert.True(code.Length < 120, $"{code.Length} characters");
        Assert.True(RoomCode.TryParse(code, out var info, out _));
        Assert.Equal(new RoomCodeInfo(Url, "Movie Night", password), info);
        Assert.NotEqual(password, RoomCode.NewPassword());
    }

    [Fact]
    public void Room_code_is_found_in_chat_and_damaged_codes_are_refused()
    {
        var code = RoomCode.Create(Url, "Movie Night", RoomCode.NewPassword());
        Assert.Equal(code, RoomCode.Find($"[FC] Zoey: movie at 8! {code} see you there"));
        Assert.Null(RoomCode.Find("no code here"));
        Assert.False(RoomCode.TryParse(code[..^4], out _, out var cut));
        Assert.Contains("cut off", cut);
        Assert.False(RoomCode.TryParse("cinema2:abc", out _, out _));
        Assert.False(RoomCode.TryParse(RoomCode.Prefix + "!!!", out _, out _));
        Assert.Throws<ArgumentException>(() => RoomCode.Create("ws://203.0.113.7", "Room", RoomCode.NewPassword())); // not encrypted, not local
        Assert.Throws<ArgumentException>(() => RoomCode.Create(Url, "Room", "short"));
    }

    [Theory]
    [InlineData("wss://203.0.113.7", "https://203.0.113.7/cinema/join")]
    [InlineData("wss://example.duckdns.org", "https://example.duckdns.org/cinema/join")]
    [InlineData("ws://192.168.1.5:7880", "http://192.168.1.5:7880/cinema/join")]
    public void Join_address_follows_the_server_address(string server, string expected) =>
        Assert.Equal(expected, RoomCode.JoinUri(server).ToString());

    [Fact]
    public void Host_answers_only_the_right_password_and_room_with_a_watch_only_pass()
    {
        var password = RoomCode.NewPassword();
        var ok = RoomCode.Answer(new("Movie Night", password, " Zoey "), "Movie Night", password, Key, Secret, Now);
        Assert.Null(ok.Error);
        var claims = Claims(ok.Token!);
        Assert.Equal("Zoey", claims.GetProperty("name").GetString());
        Assert.StartsWith("room-", claims.GetProperty("sub").GetString());
        var video = claims.GetProperty("video");
        Assert.Equal("Movie Night", video.GetProperty("room").GetString());
        Assert.False(video.GetProperty("canPublish").GetBoolean());
        Assert.True(video.GetProperty("canSubscribe").GetBoolean());
        Assert.Equal(Now.Add(RoomCode.TokenLifetime).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());
        Assert.Equal(DevToken.Mint(Key, Secret, "Movie Night", claims.GetProperty("sub").GetString()!, "Zoey", false, true, Now, RoomCode.TokenLifetime), ok.Token);

        // Every joiner gets their own identity, so nobody can push another viewer out.
        var again = RoomCode.Answer(new("Movie Night", password, "Zoey"), "Movie Night", password, Key, Secret, Now);
        Assert.NotEqual(claims.GetProperty("sub").GetString(), Claims(again.Token!).GetProperty("sub").GetString());

        Assert.Contains("no longer works", RoomCode.Answer(new("Movie Night", RoomCode.NewPassword(), "Zoey"), "Movie Night", password, Key, Secret, Now).Error);
        Assert.Contains("no longer works", RoomCode.Answer(new("Movie Night", null, "Zoey"), "Movie Night", password, Key, Secret, Now).Error);
        Assert.Contains("not using now", RoomCode.Answer(new("Old Room", password, "Zoey"), "Movie Night", password, Key, Secret, Now).Error);
        Assert.Contains("display name", RoomCode.Answer(new("Movie Night", password, "bad\u0007name"), "Movie Night", password, Key, Secret, Now).Error);
        Assert.Contains("display name", RoomCode.Answer(new("Movie Night", password, ""), "Movie Night", password, Key, Secret, Now).Error);
        Assert.NotNull(RoomCode.Answer(null, "Movie Night", password, Key, Secret, Now).Error);
    }

    [Fact]
    public void Join_request_json_uses_the_documented_names()
    {
        var json = JsonSerializer.Serialize(new RoomJoinRequest("R", "p", "n"));
        Assert.Equal("{\"room\":\"R\",\"password\":\"p\",\"name\":\"n\"}", json);
        var reply = JsonSerializer.Deserialize<RoomJoinReply>("{\"token\":\"t\",\"error\":null}");
        Assert.Equal("t", reply!.Token);
    }

    [Fact]
    public void Room_code_messages_round_trip_and_are_validated()
    {
        var password = RoomCode.NewPassword();
        IpcMessage[] good =
        [
            new RoomCodeOpen("Movie Night", password, Key, Secret), new RoomCodeClose(),
            new RoomCodeStatus(true, null, 3, "Zoey"), new RoomCodeStatus(false, "Room codes are off.", 0, null),
        ];
        foreach (var m in good)
        {
            Assert.Null(IpcValidator.Validate(m));
            Assert.Equal(m, JsonSerializer.Deserialize<IpcMessage>(JsonSerializer.Serialize(m)));
        }
        Assert.Equal("password", IpcValidator.Validate(new RoomCodeOpen("Movie Night", "nothex", Key, Secret)));
        Assert.Equal("room", IpcValidator.Validate(new RoomCodeOpen("", password, Key, Secret)));
        Assert.Equal("apiSecret", IpcValidator.Validate(new RoomCodeOpen("Movie Night", password, Key, "x")));
        Assert.Equal("lastJoiner", IpcValidator.Validate(new RoomCodeStatus(true, null, 1, "bad\u0007name")));
        Assert.Equal("joined", IpcValidator.Validate(new RoomCodeStatus(true, null, -1, null)));
    }

    [Fact]
    public void Hosting_passes_room_code_joins_to_the_companion()
    {
        var text = HostPlan.Caddyfile(System.Net.IPAddress.Parse("203.0.113.7"), "C:/data");
        Assert.Contains("handle /cinema/join {\n\t\treverse_proxy 127.0.0.1:7890", text);
        Assert.Contains("handle {\n\t\treverse_proxy 127.0.0.1:7880", text);
    }

    private static JsonElement Claims(string token)
    {
        var body = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        body = body.PadRight(body.Length + (4 - body.Length % 4) % 4, '=');
        return JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(body))).RootElement.Clone();
    }
}
