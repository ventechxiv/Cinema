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
        Assert.Equal(18, CloudServer.FreeViewerHours(6_000));
        Assert.Equal(0, CloudServer.FreeViewerHours(0));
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
}
