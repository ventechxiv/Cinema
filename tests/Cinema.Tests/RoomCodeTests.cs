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
        Assert.Equal(code, RoomCode.Find($"[FC] Robin: movie at 8! {code} see you there"));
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
        var ok = RoomCode.Answer(new("Movie Night", password, " Robin "), "Movie Night", password, Key, Secret, Now);
        Assert.Null(ok.Error);
        var claims = Claims(ok.Token!);
        Assert.Equal("Robin", claims.GetProperty("name").GetString());
        Assert.StartsWith("room-", claims.GetProperty("sub").GetString());
        var video = claims.GetProperty("video");
        Assert.Equal("Movie Night", video.GetProperty("room").GetString());
        Assert.False(video.GetProperty("canPublish").GetBoolean());
        Assert.True(video.GetProperty("canSubscribe").GetBoolean());
        Assert.Equal(Now.Add(RoomCode.TokenLifetime).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());
        Assert.Equal(DevToken.Mint(Key, Secret, "Movie Night", claims.GetProperty("sub").GetString()!, "Robin", false, true, Now, RoomCode.TokenLifetime), ok.Token);

        // Every joiner gets their own identity, so nobody can push another viewer out.
        var again = RoomCode.Answer(new("Movie Night", password, "Robin"), "Movie Night", password, Key, Secret, Now);
        Assert.NotEqual(claims.GetProperty("sub").GetString(), Claims(again.Token!).GetProperty("sub").GetString());

        Assert.Contains("no longer works", RoomCode.Answer(new("Movie Night", RoomCode.NewPassword(), "Robin"), "Movie Night", password, Key, Secret, Now).Error);
        Assert.Contains("no longer works", RoomCode.Answer(new("Movie Night", null, "Robin"), "Movie Night", password, Key, Secret, Now).Error);
        Assert.Contains("not using now", RoomCode.Answer(new("Old Room", password, "Robin"), "Movie Night", password, Key, Secret, Now).Error);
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
            new RoomCodeStatus(true, null, 3, "Robin"), new RoomCodeStatus(false, "Room codes are off.", 0, null),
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
        Assert.Contains("handle /cinema/join {\n\t\treverse_proxy 127.0.0.1:7884", text);
        Assert.Contains("handle {\n\t\treverse_proxy 127.0.0.1:7880", text);
    }

    private static JsonElement Claims(string token)
    {
        var body = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        body = body.PadRight(body.Length + (4 - body.Length % 4) % 4, '=');
        return JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(body))).RootElement.Clone();
    }
}

/// <summary>A103: the live-status endpoint for saved rooms.</summary>
public class RoomStatusTests
{
    private const string Pw = "0123456789abcdef0123456789abcdef";
    private static (bool, int) Live(string _) => (true, 4);

    [Fact]
    public void Right_password_gets_live_and_viewers()
    {
        var (status, reply) = RoomCode.AnswerStatus(new("Movie night", Pw), "Movie night", Pw, Live);
        Assert.Equal(200, status);
        Assert.Equal(new RoomStatusReply(true, 4), reply);
    }

    [Fact]
    public void Wrong_password_is_403_without_detail()
    {
        var (status, reply) = RoomCode.AnswerStatus(new("Movie night", new string('f', 32)), "Movie night", Pw, Live);
        Assert.Equal(403, status);
        Assert.Null(reply);
    }

    [Fact]
    public void Not_open_or_another_room_is_not_live()
    {
        Assert.Equal((200, new RoomStatusReply(false, 0)), RoomCode.AnswerStatus(new("Movie night", Pw), null, null, Live));
        Assert.Equal((200, new RoomStatusReply(false, 0)), RoomCode.AnswerStatus(new("Old room", Pw), "Movie night", Pw, Live));
    }

    [Fact]
    public void Not_live_reports_no_viewers() =>
        Assert.Equal(new RoomStatusReply(false, 0), RoomCode.AnswerStatus(new("Movie night", Pw), "Movie night", Pw, _ => (false, 9)).Reply);

    [Theory]
    [InlineData(null, Pw)]
    [InlineData("Movie night", "short")]
    [InlineData("Movie night", null)]
    [InlineData("", Pw)]
    public void Malformed_requests_are_400(string? room, string? password) =>
        Assert.Equal(400, RoomCode.AnswerStatus(new(room, password), "Movie night", Pw, Live).Status);

    [Fact]
    public void Null_request_is_400() => Assert.Equal(400, RoomCode.AnswerStatus(null, "r", Pw, Live).Status);

    [Fact]
    public void Reply_json_has_only_live_and_viewers() =>
        Assert.Equal("{\"live\":true,\"viewers\":3}", System.Text.Json.JsonSerializer.Serialize(new RoomStatusReply(true, 3)));

    [Theory]
    [InlineData("wss://203.0.113.7", "https://203.0.113.7/cinema/status")]
    [InlineData("ws://192.168.1.5:7880", "http://192.168.1.5:7880/cinema/status")]
    public void Status_uri(string server, string expected) => Assert.Equal(expected, RoomCode.StatusUri(server).ToString());

    [Fact]
    public void Caddyfile_routes_status_to_the_companion() =>
        Assert.Contains("handle /cinema/status {\n\t\treverse_proxy 127.0.0.1:7884",
            Cinema.Shared.Hosting.HostPlan.Caddyfile(System.Net.IPAddress.Parse("203.0.113.7"), "C:/data"));

    [Fact]
    public void Token_room_is_read()
    {
        var token = DevToken.Mint("KEY", "secretsecretsecretsecretsecret00", "Movie night", "id1", "Host", true, false, DateTimeOffset.UtcNow);
        Assert.Equal("Movie night", DevToken.RoomOf(token));
        Assert.Null(DevToken.RoomOf("not.a.token"));
    }

    [Fact]
    public void Status_limiter_allows_30_a_minute_per_client()
    {
        var l = Cinema.Shared.Hosting.RoomJoinLimiter.ForStatus();
        for (var i = 0; i < 30; i++) Assert.True(l.TryAdmit("1.2.3.4", 1000));
        Assert.False(l.TryAdmit("1.2.3.4", 1000));
        Assert.True(l.TryAdmit("5.6.7.8", 1000));
        Assert.True(l.TryAdmit("1.2.3.4", 62_000));
    }
}
