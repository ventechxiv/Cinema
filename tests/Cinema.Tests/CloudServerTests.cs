using System.Net;
using System.Text;
using System.Text.Json;
using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using Xunit;

namespace Cinema.Tests;

/// <summary>A175: the online server offered to players behind CGNAT.</summary>
public class CloudServerTests
{
    private const string Secret = "abcdefghijklmnopqrstuvwxyz0123456789ABCD";

    [Theory]
    [InlineData("wss://my-room-ab12cd34.livekit.cloud")]
    [InlineData("  wss://my-room-ab12cd34.livekit.cloud/ ")]
    [InlineData("https://my-room-ab12cd34.livekit.cloud")]
    [InlineData("my-room-ab12cd34.livekit.cloud")]
    public void Address_is_accepted_as_people_paste_it(string text)
    {
        Assert.True(CloudServer.TryAddress(text, out var url, out var problem), problem);
        Assert.Equal("wss://my-room-ab12cd34.livekit.cloud", url);
        Assert.True(CloudServer.IsCloud(url));
        Assert.Equal("https://my-room-ab12cd34.livekit.cloud/twirp/livekit.RoomService/ListRooms", CloudServer.CheckUri(url).AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("ws://my-room.livekit.cloud")]
    [InlineData("wss://livekit.cloud")]
    [InlineData("wss://my-room.livekit.cloud.example.com")]
    [InlineData("wss://evillivekit.cloud")]
    [InlineData("wss://my-room.livekit.cloud:8443")]
    [InlineData("wss://my-room.livekit.cloud/other")]
    [InlineData("wss://user:pw@my-room.livekit.cloud")]
    [InlineData("https://cloud.livekit.io/projects/p_abc/settings")]
    public void Other_addresses_are_refused(string? text)
    {
        Assert.False(CloudServer.TryAddress(text, out _, out var problem));
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Fact]
    public void Key_mistakes_are_named()
    {
        Assert.Null(CloudServer.KeyProblem("APIabcdefgh1234", Secret));
        Assert.Contains("both", CloudServer.KeyProblem("", Secret));
        Assert.Contains("swapped", CloudServer.KeyProblem(Secret, "APIabcdefgh1234"));
        Assert.Contains("cut off", CloudServer.KeyProblem("APIabcdefgh1234", "abc"));
        Assert.Contains("letters", CloudServer.KeyProblem("API key", Secret));
    }

    [Fact]
    public void Check_pass_only_lists_rooms_and_is_short_lived()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var token = CloudServer.CheckToken("APIkey", Secret, now);
        Assert.DoesNotContain(Secret, token);
        var parts = token.Split('.');
        Assert.Equal(DevToken.Sign(Secret, parts[0] + "." + parts[1]), parts[2]);
        using var body = JsonDocument.Parse(Encoding.UTF8.GetString(InviteCode.FromBase64Url(parts[1])));
        Assert.Equal(now.ToUnixTimeSeconds() + 60, body.RootElement.GetProperty("exp").GetInt64());
        var grant = Assert.Single(body.RootElement.GetProperty("video").EnumerateObject());
        Assert.Equal("roomList", grant.Name);
    }

    [Fact]
    public void Answers_are_explained()
    {
        Assert.Null(CloudServer.CheckProblem(200));
        foreach (var status in new[] { 302, 401, 403, 404, 429, 503 }) Assert.NotNull(CloudServer.CheckProblem(status));
        Assert.Contains("allowance", LiveText.Explain("signal failure: 429 Too Many Requests", watching: false));
    }

    [Fact]
    public void Free_hours_follow_the_bitrate()
    {
        Assert.Equal(18, CloudServer.FreeHours(6_000, 1)); // data runs out first
        Assert.Equal(3, CloudServer.FreeHours(6_000, 5));
        Assert.Equal(41, CloudServer.FreeHours(800, 1)); // minutes run out first
        Assert.Equal(13, CloudServer.FreeHours(800, 5));
        Assert.Equal(0, CloudServer.FreeHours(0, 1));
    }

    [Theory]
    [InlineData("10.20.30.40", true)]
    [InlineData("192.168.100.200", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("203.0.113.7", false)]
    public void Offered_only_for_a_shared_address(string ip, bool offered)
    {
        var problem = HostPlan.Problem(IPAddress.Parse(ip));
        Assert.Equal(offered, HostPlan.IsSharedAddressProblem(problem));
        Assert.Equal(offered, HostPlan.IsSharedAddressProblem("Hosting could not start: " + problem)); // as Share shows it
        Assert.True((problem?.Length ?? 0) <= 500 && (problem?.Length ?? 0) < IpcConstants.MaxStringLength); // not cut off on its way
    }

    [Fact]
    public void Not_offered_for_other_failures()
    {
        foreach (var other in new[] { null, "", HostPlan.NoRouterProblem, HostPlan.NoCertificateProblem, HostPlan.NoNetworkProblem, VpnHelp.RouterProblem(VpnHelp.Mullvad), HostPlan.Problem(null) })
            Assert.False(HostPlan.IsSharedAddressProblem(other));
    }

    [Fact]
    public void Invites_work_for_an_online_server_and_fit_in_a_tell()
    {
        var now = DateTimeOffset.UtcNow;
        var code = InviteCode.Create("APIabcdefgh1234", Secret, "wss://my-longer-project-name-ab12cd34.livekit.cloud", new string('r', 32), "Guest", TimeSpan.FromDays(1), now);
        Assert.True(InviteCode.TryParse(code, now, out var invite, out var problem), problem);
        Assert.Equal("wss://my-longer-project-name-ab12cd34.livekit.cloud", invite!.ServerUrl);
        Assert.True(code.Length < 400, code.Length.ToString());
    }

    private const string Url = "wss://my-room-ab12cd34.livekit.cloud";
    private const string Key = "APIab12CD34ef56";

    [Theory]
    [InlineData("LIVEKIT_URL=" + Url + "\nLIVEKIT_API_KEY=" + Key + "\nLIVEKIT_API_SECRET=" + Secret)]
    [InlineData("LIVEKIT_URL=\"" + Url + "\"\r\nLIVEKIT_API_KEY=\"" + Key + "\"\r\nLIVEKIT_API_SECRET=\"" + Secret + "\"\r\n")]
    [InlineData("WebSocket URL\n" + Url + "\nAPI key\n" + Key + "\nAPI secret\n" + Secret)]
    [InlineData("{\"url\":\"" + Url + "/\",\"apiKey\":\"" + Key + "\",\"apiSecret\":\"" + Secret + "\"}")]
    public void Copied_block_fills_in_all_three(string text) =>
        Assert.Equal((Url, Key, Secret), CloudServer.FindPasted(text));

    [Fact]
    public void Copied_parts_are_told_apart()
    {
        Assert.Equal((Url, null, null), CloudServer.FindPasted(" " + Url + " "));
        Assert.Equal((Url, null, null), CloudServer.FindPasted("my-room-ab12cd34.livekit.cloud"));
        Assert.Equal((null, Key, null), CloudServer.FindPasted(Key));
        Assert.Equal((null, null, Secret), CloudServer.FindPasted(Secret + "\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello there, API key and API secret")]
    [InlineData("LIVEKIT_API_KEY= LIVEKIT_API_SECRET=••••••••••••")]
    [InlineData("https://cloud.livekit.io/projects/p_ab12cd34ef/settings/keys")]
    [InlineData("wss://my-room.livekit.cloud.example.com")]
    [InlineData("https://example.com/my-room.livekit.cloud")]
    [InlineData("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJBUElhYjEyQ0QzNGVmNTYifQ.abcdefghijklmnopqrstuvwxyz0123456789ABCD")]
    public void Nothing_is_guessed_from_other_text(string? text) => Assert.Equal((null, null, null), CloudServer.FindPasted(text));

    [Fact]
    public void Two_keys_or_secrets_are_not_picked_from()
    {
        Assert.Equal((null, null, null), CloudServer.FindPasted(Key + " APIzz99YY88xx77 " + Secret + " " + Secret.ToUpperInvariant()));
        Assert.Equal((null, Key, null), CloudServer.FindPasted(Key + " " + Key)); // the same one twice is fine
        Assert.Equal((null, null, null), CloudServer.FindPasted(new string('a', 30_000)));
    }
}
