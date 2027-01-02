using System.Text.RegularExpressions;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Cinema.Shared.Hosting;

/// <summary>A server program Cinema downloads for hosting: pinned version and checksum (A76).</summary>
/// <param name="Sha256">Of the release zip, taken from the project's own release checksums and re-verified.</param>
public sealed record HostProgram(string Name, string Version, string Url, string Sha256, string ExeName, long ApproxBytes);

/// <summary>What kind of address the router reports as its internet address.</summary>
public enum InternetAddressKind
{
    /// <summary>A real public IPv4 address: hosting can work.</summary>
    Public,
    /// <summary>A home-network address: there is a second router in front (double NAT).</summary>
    Private,
    /// <summary>Shared by the internet provider between customers (100.64.0.0/10): hosting from home cannot work.</summary>
    Shared,
    /// <summary>Not a usable IPv4 address.</summary>
    Invalid,
}

/// <summary>
/// Easy hosting (A76): everything about the plan that needs no network, so it can be unit-tested.
/// Guests reach <c>wss://&lt;public IPv4&gt;</c>; Caddy gets a Let's Encrypt IP-address certificate
/// (the 6-day "shortlived" profile, TLS-ALPN challenge on port 443) and forwards to LiveKit on this PC.
/// </summary>
public static class HostPlan
{
    public static readonly HostProgram LiveKit = new("LiveKit server", "1.13.11",
        "https://github.com/livekit/livekit/releases/download/v1.13.11/livekit_1.13.11_windows_amd64.zip",
        "5d071ea43339f0140d24a66f0b2ff8a7bf6c4d0dceb19b30abca835670213667", "livekit-server.exe", 19_691_002);

    public static readonly HostProgram Caddy = new("Caddy", "2.11.9",
        "https://github.com/caddyserver/caddy/releases/download/v2.11.9/caddy_2.11.9_windows_amd64.zip",
        "ad93112d335ee687100c4c9f11bced16ca590377976b7fe7883882b9e797e472", "caddy.exe", 18_384_117);

    public static IReadOnlyList<HostProgram> Programs { get; } = [LiveKit, Caddy];

    /// <summary>LiveKit listens here on this PC only; Caddy forwards guests to it.</summary>
    public const int LocalPort = 7880;
    public const int TlsPort = 443;
    public const int MediaTcpPort = 7881;
    public const int MediaUdpPort = 7882;
    /// <summary>Caddy needs some HTTP port even with redirects off; an unusual one avoids clashes.</summary>
    public const int CaddyHttpPort = 47080;
    /// <summary>A81: the companion answers room-code joins here (127.0.0.1 only; Caddy passes /cinema/join to it).</summary>
    public const int RoomJoinPort = 7884; // A86: not 7890, the usual port of the Clash proxy

    /// <summary>The router forwards opened while hosting (and removed afterwards).</summary>
    public static IReadOnlyList<(int Port, ProtocolType Protocol)> Forwards { get; } =
        [(TlsPort, ProtocolType.Tcp), (MediaTcpPort, ProtocolType.Tcp), (MediaUdpPort, ProtocolType.Udp)];

    public static string LocalUrl => $"ws://127.0.0.1:{LocalPort}";

    public static string PublicUrl(IPAddress publicIp) => "wss://" + publicIp;

    public static InternetAddressKind Classify(IPAddress? ip)
    {
        if (ip is null || ip.AddressFamily != AddressFamily.InterNetwork) return InternetAddressKind.Invalid;
        var b = ip.GetAddressBytes();
        if (b[0] is 0 or 127 || b[0] >= 224 || (b[0] == 169 && b[1] == 254)) return InternetAddressKind.Invalid;
        if (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)) return InternetAddressKind.Private;
        if (b[0] == 100 && b[1] is >= 64 and <= 127) return InternetAddressKind.Shared;
        return InternetAddressKind.Public;
    }

    /// <summary>A135: the forwarded ports in words, from the same list hosting opens: "TCP 443, TCP 7881 and UDP 7882".</summary>
    public static string PortList { get; } =
        string.Join(", ", Forwards.SkipLast(1).Select(PortName)) + " and " + PortName(Forwards[^1]);

    private static string PortName((int Port, ProtocolType Protocol) f) => $"{RouterForwards.Proto(f.Protocol)} {f.Port}";

    /// <summary>
    /// A135: which of the router's internet connections to use. Some boxes list several (one for the provider's own
    /// management or phone service, with a private address): a public one wins, then any usable answer, then the first.
    /// </summary>
    public static int PickConnection(IReadOnlyList<IPAddress?> addresses)
    {
        for (var i = 0; i < addresses.Count; i++)
            if (Classify(addresses[i]) == InternetAddressKind.Public) return i;
        for (var i = 0; i < addresses.Count; i++)
            if (Classify(addresses[i]) != InternetAddressKind.Invalid) return i;
        return 0;
    }

    /// <summary>No router answered over UPnP. Ports opened by hand are not enough: hosting needs the address from the router (A135).</summary>
    public static string NoRouterProblem =>
        $"The router did not answer. Turn on UPnP in its settings, and KittyCast opens the ports itself ({PortList}). "
        + "Opening them by hand isn't enough yet: KittyCast also asks the router for your internet address.";

    /// <summary>The certificate never came: guests' port 443 does not reach this PC.</summary>
    public const string NoCertificateProblem =
        "No security certificate yet. Usually TCP 443 is not reaching this PC (another program uses it, or the router did not open it).";

    /// <summary>A145: this PC has no connection to a home router (offline, or only a VPN), so there is no router to blame.</summary>
    public const string NoNetworkProblem =
        "KittyCast found no connection to a home router on this PC. Connect by cable or Wi-Fi, then try again. A VPN alone can't be used for hosting.";

    /// <summary>
    /// A145: which connected adapter leads to the home router, given their names: a physical one, else Hyper-V's (it takes over
    /// the PC's own connection when a virtual switch shares it). Never a VPN's. -1 when there is none.
    /// </summary>
    public static int PickAdapter(IReadOnlyList<string> names)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        var shared = -1;
        for (var i = 0; i < names.Count; i++)
        {
            if (Regex.IsMatch(names[i], "Tunnel|VPN|Mullvad|WireGuard|TAP|Wintun|NordLynx|VMware|VirtualBox|Tailscale|ZeroTier", options)) continue;
            if (!Regex.IsMatch(names[i], "Virtual|Hyper-V|vEthernet", options)) return i;
            if (shared < 0 && Regex.IsMatch(names[i], "Hyper-V|vEthernet", options)) shared = i;
        }
        return shared;
    }

    private const string PrivateStart = "Your router reports a private internet address";
    private const string SharedStart = "Your internet provider shares one internet address";

    /// <summary>A175: the failure says this connection has no address of its own, so an online server is worth offering.</summary>
    public static bool IsSharedAddressProblem(string? text) => text is not null
        && (text.Contains(PrivateStart, StringComparison.Ordinal) || text.Contains(SharedStart, StringComparison.Ordinal));

    /// <summary>Plain-language reason hosting cannot work with this address, or null when it can.</summary>
    public static string? Problem(IPAddress? ip) => Classify(ip) switch
    {
        InternetAddressKind.Public => null,
        InternetAddressKind.Private => PrivateStart + $" ({ip}), so people outside can't reach this PC. "
            + "If you have only one box, your provider shares one address between customers (CGNAT): ask them for a public IPv4 address. "
            + "If you have two, set the one from your provider to bridge mode. "
            + $"KittyCast then opens the ports itself ({PortList}); opening them by hand isn't enough yet.",
        InternetAddressKind.Shared => SharedStart + " between several customers (CGNAT), "
            + "so nobody outside can reach this PC. Hosting from home cannot work on this connection; ask your provider for a public IPv4 address.",
        _ => "The router did not report a usable internet address.",
    };

    /// <summary>New server keys: a key name and a 256-bit secret. They never leave this PC.</summary>
    public static (string Key, string Secret) NewKeys() =>
        ("CINEMA" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)),
         Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));

    /// <summary>%LOCALAPPDATA%\Cinema\Host: easy hosting's programs, keys, configs and certificates.</summary>
    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cinema", "Host");

    /// <summary>The keys file inside the host folder: one "KEY: secret" line.</summary>
    public const string KeysFileName = "keys.txt";

    /// <summary>Reads "KEY: secret" from a keys file's text; null when missing or malformed.</summary>
    public static (string Key, string Secret)? ParseKeys(string? text)
    {
        var line = text?.Split('\n').FirstOrDefault(l => l.Contains(':'));
        if (line is null) return null;
        var colon = line.IndexOf(':');
        var key = line[..colon].Trim();
        var secret = line[(colon + 1)..].Trim();
        return IsKeyName(key) && IsSecret(secret) ? (key, secret) : null;
    }

    public static bool IsKeyName(string? key) =>
        key is { Length: >= 8 and <= 64 } && key.All(char.IsAsciiLetterOrDigit);

    public static bool IsSecret(string? secret) =>
        secret is { Length: >= 32 and <= 128 } && secret.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// A126: the only "find your own address" (STUN) server given to people who join: their own PC, where nothing answers.
    /// Left out, LiveKit names Twilio's and Google's, which then see every guest's IP address. Guests don't need the lookup:
    /// this server is public and sees their address when they connect. Never use this server's own media port here:
    /// clients take everything from a STUN server's address for lookup replies and drop the media (UDP then fails).
    /// </summary>
    public const string NoLookupStunServer = "127.0.0.1:9";

    /// <summary>LiveKit's config: local signalling only, media on the forwarded ports, the public IP advertised.</summary>
    /// <param name="lan">
    /// A164/A165: this PC's home network address, the only one LiveKit may use. All its addresses are announced as the same
    /// public one, and it then keeps a single one of them, picked at random at each start. What guests send arrives at the home
    /// address, so with a VPN's address or 127.0.0.1 in the list it could be ignored. This PC's own broadcast works there too.
    /// </param>
    public static string LiveKitYaml(string key, string secret, IPAddress publicIp, IPAddress lan)
    {
        if (!IsKeyName(key) || !IsSecret(secret)) throw new ArgumentException("Invalid server keys.");
        if (Classify(publicIp) != InternetAddressKind.Public) throw new ArgumentException("Not a public address.", nameof(publicIp));
        if (Classify(lan) == InternetAddressKind.Invalid) throw new ArgumentException("Not a usable address.", nameof(lan));
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"port: {LocalPort}\n");
        sb.Append("bind_addresses:\n  - 127.0.0.1\n");
        sb.Append("rtc:\n");
        sb.Append(CultureInfo.InvariantCulture, $"  tcp_port: {MediaTcpPort}\n");
        sb.Append(CultureInfo.InvariantCulture, $"  udp_port: {MediaUdpPort}\n");
        sb.Append("  use_external_ip: false\n");
        sb.Append(CultureInfo.InvariantCulture, $"  node_ip: {publicIp}\n");
        sb.Append(CultureInfo.InvariantCulture, $"  ips:\n    includes:\n      - {lan}/32\n");
        sb.Append("  stun_servers:\n    - " + NoLookupStunServer + "\n");
        // Inline keys: LiveKit refuses a key_file whose Unix permissions it cannot confirm (every file on Windows).
        sb.Append(CultureInfo.InvariantCulture, $"keys:\n  {key}: {secret}\n");
        sb.Append("logging:\n  level: info\n");
        return sb.ToString();
    }

    /// <summary>
    /// Caddy's config: no admin endpoint, no redirects, only the TLS-ALPN challenge (only 443 is forwarded),
    /// the 6-day IP-address certificate, and <c>default_sni</c> because clients send no name to an IP address.
    /// </summary>
    public static string Caddyfile(IPAddress publicIp, string dataDir)
    {
        if (Classify(publicIp) != InternetAddressKind.Public) throw new ArgumentException("Not a public address.", nameof(publicIp));
        if (string.IsNullOrWhiteSpace(dataDir) || dataDir.IndexOfAny(['"', '\n', '\r', '{', '}']) >= 0)
            throw new ArgumentException("Unusable data folder.", nameof(dataDir));
        var dir = dataDir.Replace('\\', '/');
        return $$"""
            {
            	admin off
            	persist_config off
            	storage file_system {
            		root "{{dir}}"
            	}
            	auto_https disable_redirects
            	http_port {{CaddyHttpPort}}
            	default_sni {{publicIp}}
            }

            {{publicIp}}:{{TlsPort}} {
            	tls {
            		issuer acme {
            			profile shortlived
            			disable_http_challenge
            		}
            	}
            	handle {{Cinema.Shared.Live.RoomCode.JoinPath}} {
            		reverse_proxy 127.0.0.1:{{RoomJoinPort}}
            	}
            	handle {{Cinema.Shared.Live.RoomCode.StatusPath}} {
            		reverse_proxy 127.0.0.1:{{RoomJoinPort}}
            	}
            	handle {
            		reverse_proxy 127.0.0.1:{{LocalPort}}
            	}
            }

            """.Replace("\r\n", "\n");
    }

    /// <summary>
    /// A96: the install marker next to each program: "zip &lt;sha256&gt;" (the checked download) and
    /// "exe &lt;sha256&gt;" (the extracted program, re-checked before every start).
    /// </summary>
    public static string InstallMarker(HostProgram p, string exeSha256) =>
        $"zip {p.Sha256}\nexe {exeSha256.ToLowerInvariant()}\n";

    /// <summary>The program's recorded hash from its install marker, or null when the marker is missing, old
    /// (zip hash only, before A96) or for another download, so the program counts as not installed.</summary>
    public static string? ParseInstallMarker(HostProgram p, string? text)
    {
        if (text is null) return null;
        string? zip = null, exe = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("zip ", StringComparison.Ordinal)) zip = line[4..].Trim();
            else if (line.StartsWith("exe ", StringComparison.Ordinal)) exe = line[4..].Trim();
        }
        if (zip is null || exe is null || !string.Equals(zip, p.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
        return exe.Length == 64 && exe.All(Uri.IsHexDigit) ? exe.ToLowerInvariant() : null;
    }

    /// <summary>
    /// A106: an install marker from before A96 (only the download's hash). Such programs are updated once,
    /// automatically, on the next start (downloaded and checked again) instead of asking the player to set up again.
    /// </summary>
    public static bool IsOldInstallMarker(HostProgram p, string? text) =>
        text is not null && string.Equals(text.Trim(), p.Sha256, StringComparison.OrdinalIgnoreCase);

    public static bool MatchesSha256(Stream data, string expectedHex) =>
        Convert.ToHexStringLower(SHA256.HashData(data)) == expectedHex.ToLowerInvariant();
}
