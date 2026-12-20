using System.Net.Sockets;
using Cinema.Shared.Hosting;

namespace Cinema.Tests;

/// <summary>A93/A94: router forward leases, leftovers and the player's own forwards.</summary>
public class RouterForwardsTests
{
    private const string ThisPc = "192.168.0.106";

    [Fact]
    public void A_free_port_is_added() =>
        Assert.Equal(ForwardAction.Add, RouterForwards.Decide(null, ThisPc));

    [Fact]
    public void Our_leftover_on_this_pc_is_removed_first() =>
        Assert.Equal(ForwardAction.RemoveLeftoverThenAdd,
            RouterForwards.Decide(new RouterForward(ThisPc, 443, "Cinema host", true, 0), ThisPc));

    [Fact]
    public void A_forward_to_another_device_is_never_touched() =>
        Assert.Equal(ForwardAction.Conflict,
            RouterForwards.Decide(new RouterForward("192.168.0.50", 443, "Cinema host", true, 0), ThisPc));

    [Fact]
    public void The_players_own_forward_to_this_pc_is_never_touched() =>
        Assert.Equal(ForwardAction.Conflict,
            RouterForwards.Decide(new RouterForward(ThisPc, 443, "My web server", true, 0), ThisPc));

    [Fact]
    public void Conflict_message_names_the_port_and_device()
    {
        var other = RouterForwards.ConflictMessage(7882, ProtocolType.Udp, new RouterForward("192.168.0.50", 7882, "NAS", true, 0), ThisPc);
        Assert.Contains("UDP port 7882", other);
        Assert.Contains("another device (192.168.0.50)", other);
        Assert.Contains("\"NAS\"", other);
        var mine = RouterForwards.ConflictMessage(443, ProtocolType.Tcp, new RouterForward(ThisPc, 443, "", true, 0), ThisPc);
        Assert.Contains("TCP port 443 to this PC.", mine);
    }

    [Fact]
    public void Leases_are_renewed_well_inside_an_hour()
    {
        Assert.Equal(3600, RouterForwards.LeaseSeconds);
        var t = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(RouterForwards.RenewDue(t, t.AddMinutes(19)));
        Assert.True(RouterForwards.RenewDue(t, t.AddMinutes(20)));
        Assert.True(RouterForwards.RenewEvery.TotalSeconds * 2 < RouterForwards.LeaseSeconds);
    }

    [Fact]
    public void Mapping_entries_are_parsed()
    {
        const string soap = """
            <?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body>
            <u:GetSpecificPortMappingEntryResponse xmlns:u="urn:schemas-upnp-org:service:WANIPConnection:1">
            <NewInternalPort>443</NewInternalPort><NewInternalClient>192.168.0.106</NewInternalClient><NewEnabled>1</NewEnabled>
            <NewPortMappingDescription>Cinema host</NewPortMappingDescription><NewLeaseDuration>3540</NewLeaseDuration>
            </u:GetSpecificPortMappingEntryResponse></s:Body></s:Envelope>
            """;
        Assert.Equal(new RouterForward(ThisPc, 443, "Cinema host", true, 3540), RouterForwards.ParseEntry(soap));
        Assert.Null(RouterForwards.ParseEntry("<NewInternalPort>443</NewInternalPort>"));
    }

    [Fact]
    public void Escaped_descriptions_are_decoded() =>
        Assert.Equal("A & B", RouterForwards.ParseEntry("<NewInternalClient>1.2.3.4</NewInternalClient><NewPortMappingDescription>A &amp; B</NewPortMappingDescription>")!.Description);

    [Theory]
    [InlineData("<s:Fault><detail><UPnPError xmlns=\"urn:schemas-upnp-org:control-1-0\"><errorCode>725</errorCode><errorDescription>OnlyPermanentLeasesSupported</errorDescription></UPnPError></detail></s:Fault>", 725)]
    [InlineData("<errorCode>714</errorCode>", 714)]
    [InlineData("<html>500</html>", 0)]
    public void Upnp_error_codes_are_read(string fault, int code) =>
        Assert.Equal(code, RouterForwards.ParseErrorCode(fault));
}
