using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace Cinema.Shared.Hosting;

/// <summary>
/// A161: hosting next to a VPN. A VPN can keep KittyCast from the home router, and it sends the server's answers to guests
/// the wrong way. Both are settings in the VPN app, so this notices a VPN that is on and says which ones.
/// Looks only at this PC's own network adapters; nothing is sent anywhere.
/// </summary>
public static class VpnHelp
{
    public const string Mullvad = "Mullvad";
    public const string NordVpn = "NordVPN";
    /// <summary>A VPN whose name isn't known.</summary>
    public const string Unnamed = "a VPN";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Which VPN is on, given the names of the connected adapters; null when none is.</summary>
    public static string? Find(IEnumerable<string> adapters)
    {
        string? found = null;
        foreach (var name in adapters)
        {
            // These only link a few PCs with each other; the internet connection stays as it is.
            if (Regex.IsMatch(name, "Tailscale|ZeroTier|Hamachi|Radmin", Options)) continue;
            if (Regex.IsMatch(name, "Mullvad", Options)) return Mullvad;
            if (Regex.IsMatch(name, "NordLynx|NordVPN", Options)) return NordVpn;
            if (Regex.IsMatch(name, @"VPN|WireGuard|Wintun|TAP-Windows|\bTunnel\b", Options)) found = Unnamed;
        }
        return found;
    }

    /// <summary>Which VPN is on right now on this PC, or null. Can take a moment: not for the game's drawing thread.</summary>
    public static string? FindActive()
    {
        try
        {
            return Find(NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.Description + " " + n.Name));
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    /// <summary>The router did not answer while this VPN is on.</summary>
    public static string RouterProblem(string vpn) =>
        RouterProblemStart + $"{vpn} is on. A VPN can keep KittyCast from reaching the router: "
        + "the steps are in KittyCast's settings, under Host from this PC. If it's the same with the VPN off, "
        + $"turn on UPnP in the router's settings, and KittyCast opens the ports itself ({HostPlan.PortList}).";

    /// <summary>Whether a VPN can be behind this failure. Not for the others, such as an address shared by the provider or a port in use.</summary>
    public static bool MayCause(string? problem) =>
        problem is not null && (problem == HostPlan.NoRouterProblem || problem == HostPlan.NoCertificateProblem
            || problem.StartsWith(RouterProblemStart, StringComparison.Ordinal));

    private const string RouterProblemStart = "The router did not answer, and ";

    /// <summary>
    /// The certificate is kept for days, so a start can succeed while the VPN still keeps guests out: only a guest can tell.
    /// </summary>
    private const string TestStep = "Press Test hosting now, then ask a friend to join. The test alone can't tell whether people get in past the VPN.";

    /// <summary>What to change in the VPN app, in order.</summary>
    public static IReadOnlyList<string> Steps(string vpn) => vpn switch
    {
        Mullvad =>
        [
            "In Mullvad, open the settings (gear icon), then VPN settings. Turn on Local network sharing.",
            "Go back to the settings and open Split tunneling. At the bottom, choose Find another app.",
            "Press Copy Caddy's path below, paste it into the File name box and press Enter. Do the same with LiveKit's. Leave the game off that list.",
            TestStep,
        ],
        NordVpn =>
        [
            "In NordVPN, open Settings, then VPN connection. Make sure Stay invisible on LAN is off.",
            "Open Split tunneling, turn it on and choose \"Don't use VPN for selected apps\".",
            "Press Add apps, then the three dots, then Browse all apps.",
            "Press Copy Caddy's path below, paste it into the File name box and press Enter. Do the same with LiveKit's, then press Done.",
            TestStep,
        ],
        _ =>
        [
            "In your VPN app's settings, allow access to your local network (often called LAN access or Local network sharing).",
            "Find split tunneling and add the two programs KittyCast hosts with, so that they don't use the VPN. "
                + "Copy their paths below and paste them where the app asks for a program.",
            TestStep,
            "If your VPN app has no such settings, turn the VPN off while you host.",
        ],
    };

    /// <summary>The program's path for a file picker. Windows fills in the user's folder, so no account name is copied.</summary>
    public static string ProgramPath(HostProgram p) => @"%LOCALAPPDATA%\Cinema\Host\programs\" + p.ExeName;
}
