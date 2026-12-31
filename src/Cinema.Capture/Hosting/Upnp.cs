using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Cinema.Shared.Hosting;

namespace Cinema.Capture.Hosting;

/// <summary>
/// The home router over UPnP (A76): reads its internet address and opens or closes port forwards.
/// Asks through the physical network adapter, not a VPN tunnel, so the answer is the home router's.
/// </summary>
internal sealed class Upnp
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public Uri ControlUrl { get; }
    public string ServiceType { get; }
    public IPAddress LocalIp { get; }
    public string Router { get; }

    private Upnp(Uri controlUrl, string serviceType, IPAddress localIp, string router)
    {
        ControlUrl = controlUrl;
        ServiceType = serviceType;
        LocalIp = localIp;
        Router = router;
    }

    /// <summary>The LAN address of the physical adapter that has a default gateway, or null.</summary>
    public static IPAddress? FindLanAddress()
    {
        var found = new List<(string Name, IPAddress Address)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = nic.GetIPProperties();
            if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
            var v4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (v4 is not null) found.Add((nic.Description + " " + nic.Name, v4.Address));
        }
        var pick = HostPlan.PickAdapter(found.Select(f => f.Name).ToList()); // A145
        return pick < 0 ? null : found[pick].Address;
    }

    /// <summary>Finds the router's WAN service, or null when no router answers (UPnP off or not supported).</summary>
    public static async Task<Upnp?> FindAsync(CancellationToken ct)
    {
        var local = FindLanAddress();
        if (local is null) return null;
        var location = await AskForRouterAsync(local, ct);
        if (location is null) return null;

        XDocument desc;
        try
        {
            desc = XDocument.Parse(await Http.GetStringAsync(location, ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Xml.XmlException)) // A165: the last two = garbled
        {
            Log.Warn($"Hosting: the router answered, but its description could not be read ({ex.Message}).");
            return null;
        }
        XNamespace ns = "urn:schemas-upnp-org:device-1-0";
        var device = desc.Descendants(ns + "device").FirstOrDefault();
        var router = $"{(string?)device?.Element(ns + "manufacturer")} {(string?)device?.Element(ns + "modelName")}".Trim();
        var found = new List<Upnp>();
        foreach (var service in desc.Descendants(ns + "service"))
        {
            var type = (string?)service.Element(ns + "serviceType") ?? "";
            if (!Regex.IsMatch(type, "WAN(IP|PPP)Connection")) continue;
            var control = new Uri(location, (string?)service.Element(ns + "controlURL") ?? "");
            if (!IPAddress.TryParse(control.Host, out var controlHost) || !IsLan(controlHost)) continue;
            found.Add(new Upnp(control, type, local, router.Length > 0 ? router : "router"));
            if (found.Count == MaxConnections) break;
        }
        if (found.Count <= 1) return found.FirstOrDefault();

        // A135: a box with several internet connections: use the one with a public address, not simply the first.
        var addresses = await Task.WhenAll(found.Select(async f =>
        {
            try { return await f.GetExternalAddressAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is IOException or HttpRequestException or TaskCanceledException)) { return null; }
        }));
        var pick = HostPlan.PickConnection(addresses);
        Log.Info($"Hosting: the router lists {found.Count} internet connections ("
            + string.Join(", ", addresses.Select(a => HostPlan.Classify(a).ToString())) + $"); using number {pick + 1}.");
        return found[pick];
    }

    private const int MaxConnections = 6;

    /// <summary>A161: the question can get lost (it is sent once per packet, unconfirmed), so it is asked several times.</summary>
    private const int Rounds = 4;
    private static readonly TimeSpan RoundTime = TimeSpan.FromSeconds(1.5);

    /// <summary>Asks the home network for its router, always through the home adapter. Null when nothing answers.</summary>
    private static async Task<Uri?> AskForRouterAsync(IPAddress local, CancellationToken ct)
    {
        SocketException? refused = null;
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            // Without this Windows may send the question into a VPN's tunnel.
            try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes()); }
            catch (SocketException) { } // asked the way it was before A161
            var everyone = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            for (var round = 0; round < Rounds; round++)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(RoundTime);
                try
                {
                    // Version 1 first: some routers describe both versions separately, and version 2 may refuse ports below 1024 (443).
                    // Routers must answer for the older version too, so version 2 is only for those that don't.
                    for (var version = 1; version <= (round == 0 ? 1 : 2); version++)
                        await udp.SendAsync(Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\n"
                            + $"ST: urn:schemas-upnp-org:device:InternetGatewayDevice:{version}\r\n\r\n"), everyone, ct);
                    while (true)
                    {
                        var reply = await udp.ReceiveAsync(wait.Token);
                        var m = Regex.Match(Encoding.ASCII.GetString(reply.Buffer), @"(?im)^LOCATION:\s*(\S+)");
                        // Only accept a description served from the home network (never follow a reply elsewhere).
                        if (m.Success && Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out var u) && u.Scheme == "http"
                            && IPAddress.TryParse(u.Host, out var host) && IsLan(host))
                        {
                            if (round > 0) Log.Info($"Hosting: the router answered on try {round + 1}.");
                            return u;
                        }
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // ask again
                catch (SocketException ex)
                {
                    refused = ex;
                    await Task.Delay(500, ct);
                }
            }
        }
        catch (SocketException ex)
        {
            refused = ex; // no socket at all
        }
        Log.Warn("Hosting: no router answered" + (refused is null ? "." : $"; this PC could not ask or listen ({refused.SocketErrorCode})."));
        return null;
    }

    private static bool IsLan(IPAddress ip) =>
        Cinema.Shared.Hosting.HostPlan.Classify(ip) == Cinema.Shared.Hosting.InternetAddressKind.Private;

    private async Task<string> InvokeAsync(string action, string arguments, CancellationToken ct)
    {
        var body = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" "
            + $"s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"{ServiceType}\">{arguments}</u:{action}></s:Body></s:Envelope>";
        using var request = new HttpRequestMessage(HttpMethod.Post, ControlUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/xml"),
        };
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{ServiceType}#{action}\"");
        using var response = await Http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var code = Regex.Match(text, "<errorDescription>([^<]{1,120})<").Groups[1].Value;
            throw new UpnpException(RouterForwards.ParseErrorCode(text),
                $"The router refused {action} ({(int)response.StatusCode}{(code.Length > 0 ? ": " + code : "")}).");
        }
        return text;
    }

    public async Task<IPAddress?> GetExternalAddressAsync(CancellationToken ct)
    {
        var text = await InvokeAsync("GetExternalIPAddress", "", ct);
        var m = Regex.Match(text, "<NewExternalIPAddress>([^<]+)<");
        return m.Success && IPAddress.TryParse(m.Groups[1].Value.Trim(), out var ip) ? ip : null;
    }

    /// <summary>A93: forwards with a lease (seconds; 0 = permanent) so they cannot outlive a crash for good.</summary>
    public Task AddForwardAsync(int port, ProtocolType protocol, string description, int leaseSeconds, CancellationToken ct) =>
        InvokeAsync("AddPortMapping",
            $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>{Proto(protocol)}</NewProtocol>"
            + $"<NewInternalPort>{port}</NewInternalPort><NewInternalClient>{LocalIp}</NewInternalClient><NewEnabled>1</NewEnabled>"
            + $"<NewPortMappingDescription>{SecurityElement.Escape(description)}</NewPortMappingDescription><NewLeaseDuration>{leaseSeconds}</NewLeaseDuration>", ct);

    /// <summary>A94: what the router forwards for this port, or null when nothing does (error 714).</summary>
    public async Task<RouterForward?> GetForwardAsync(int port, ProtocolType protocol, CancellationToken ct)
    {
        try
        {
            var text = await InvokeAsync("GetSpecificPortMappingEntry",
                $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>{Proto(protocol)}</NewProtocol>", ct);
            return RouterForwards.ParseEntry(text);
        }
        catch (UpnpException ex) when (ex.Code == RouterForwards.NoSuchEntry)
        {
            return null;
        }
    }

    /// <summary>A79: what the router says it forwards for this port ("TCP 7881 -> 192.168.1.5:7881, on"), or why it cannot say.</summary>
    public async Task<string> DescribeForwardAsync(int port, ProtocolType protocol, CancellationToken ct)
    {
        try
        {
            var text = await InvokeAsync("GetSpecificPortMappingEntry",
                $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>{Proto(protocol)}</NewProtocol>", ct);
            string Field(string name) => Regex.Match(text, $"<{name}>([^<]{{0,64}})<").Groups[1].Value.Trim();
            var client = Field("NewInternalClient");
            var sameClient = client == LocalIp.ToString() ? "this PC" : "ANOTHER device " + client;
            return $"{Proto(protocol)} {port} -> {sameClient}:{Field("NewInternalPort")}, {(Field("NewEnabled") is "1" or "true" ? "on" : "OFF")}";
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException)
        {
            return $"{Proto(protocol)} {port}: the router does not list it ({ex.Message})";
        }
    }

    public Task RemoveForwardAsync(int port, ProtocolType protocol, CancellationToken ct) =>
        InvokeAsync("DeletePortMapping",
            $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>{Proto(protocol)}</NewProtocol>", ct);

    private static string Proto(ProtocolType p) => p == ProtocolType.Udp ? "UDP" : "TCP";
}

/// <summary>A UPnP SOAP fault, with its error code (0 when the router gave none).</summary>
internal sealed class UpnpException(int code, string message) : IOException(message)
{
    public int Code { get; } = code;
}
