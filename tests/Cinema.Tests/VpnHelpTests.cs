using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;
using Xunit;

namespace Cinema.Tests;

/// <summary>A161: noticing a VPN and saying what to change in it.</summary>
public class VpnHelpTests
{
    [Theory]
    [InlineData(null, "Intel(R) Ethernet Controller Ethernet", "WAN Miniport (IP) Local Area Connection* 7")]
    [InlineData(null, "Teredo Tunneling Pseudo-Interface", "VMware Virtual Ethernet Adapter VMnet8")]
    [InlineData(null, "Tailscale Tunnel Tailscale", "Radmin VPN")]
    [InlineData(VpnHelp.NordVpn, "Realtek PCIe GbE Ethernet", "NordLynx Tunnel NordLynx")]
    [InlineData(VpnHelp.NordVpn, "TAP-NordVPN Windows Adapter V9 Ethernet 3")]
    [InlineData(VpnHelp.Mullvad, "Mullvad Tunnel Mullvad", "Realtek PCIe GbE Ethernet")]
    [InlineData(VpnHelp.Mullvad, "WireGuard Tunnel Mullvad")]
    [InlineData(VpnHelp.Mullvad, "WireGuard Tunnel home", "Mullvad Tunnel Mullvad")]
    [InlineData(VpnHelp.Unnamed, "WireGuard Tunnel home")]
    [InlineData(VpnHelp.Unnamed, "TAP-Windows Adapter V9 Ethernet 4")]
    public void A_running_vpn_is_noticed(string? expected, params string[] adapters) =>
        Assert.Equal(expected, VpnHelp.Find(adapters));

    [Theory]
    [InlineData(VpnHelp.Mullvad)]
    [InlineData(VpnHelp.NordVpn)]
    [InlineData(VpnHelp.Unnamed)]
    public void Every_vpn_has_a_message_that_fits_and_steps(string vpn)
    {
        var text = VpnHelp.RouterProblem(vpn);
        Assert.Contains(HostPlan.PortList, text);
        Assert.True(text.Length <= 500); // the companion cuts longer ones
        Assert.Null(IpcValidator.Validate(new HostStatus(HostState.Failed, text, null, -1, true)));
        Assert.NotEmpty(VpnHelp.Steps(vpn));
    }

    [Fact]
    public void Only_failures_a_vpn_can_cause_are_blamed_on_it()
    {
        Assert.True(VpnHelp.MayCause(VpnHelp.RouterProblem(VpnHelp.Mullvad)));
        Assert.True(VpnHelp.MayCause(HostPlan.NoRouterProblem));
        Assert.True(VpnHelp.MayCause(HostPlan.NoCertificateProblem));
        Assert.False(VpnHelp.MayCause(HostPlan.Problem(System.Net.IPAddress.Parse("100.64.0.1"))));
        Assert.False(VpnHelp.MayCause("Set up hosting first."));
        Assert.False(VpnHelp.MayCause(null));
    }

    [Fact]
    public void The_copied_paths_are_the_programs_hosting_runs()
    {
        foreach (var p in HostPlan.Programs)
            Assert.Equal(Path.Combine(HostPlan.DefaultDir, "programs", p.ExeName), Environment.ExpandEnvironmentVariables(VpnHelp.ProgramPath(p)));
    }
}
