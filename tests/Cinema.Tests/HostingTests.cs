using System.Net;
using System.Text;
using System.Text.Json;
using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;

namespace Cinema.Tests;

public class HostingTests
{
    private static readonly IPAddress Public = IPAddress.Parse("203.0.113.7");
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.0.2");

    [Theory]
    [InlineData("203.0.113.7", InternetAddressKind.Public)]
    [InlineData("8.8.8.8", InternetAddressKind.Public)]
    [InlineData("192.168.1.20", InternetAddressKind.Private)]
    [InlineData("10.0.0.5", InternetAddressKind.Private)]
    [InlineData("172.20.1.1", InternetAddressKind.Private)]
    [InlineData("172.32.1.1", InternetAddressKind.Public)]
    [InlineData("100.64.0.1", InternetAddressKind.Shared)]
    [InlineData("100.127.255.254", InternetAddressKind.Shared)]
    [InlineData("100.128.0.1", InternetAddressKind.Public)]
    [InlineData("0.0.0.0", InternetAddressKind.Invalid)]
    [InlineData("127.0.0.1", InternetAddressKind.Invalid)]
    [InlineData("169.254.3.4", InternetAddressKind.Invalid)]
    [InlineData("239.255.255.250", InternetAddressKind.Invalid)]
    [InlineData("2001:db8::1", InternetAddressKind.Invalid)]
    public void Internet_addresses_are_classified(string ip, InternetAddressKind expected) =>
        Assert.Equal(expected, HostPlan.Classify(IPAddress.Parse(ip)));

    [Fact]
    public void Only_a_public_address_has_no_problem()
    {
        Assert.Null(HostPlan.Problem(IPAddress.Parse("203.0.113.7")));
        Assert.Contains("CGNAT", HostPlan.Problem(IPAddress.Parse("100.64.0.1")));
        Assert.NotNull(HostPlan.Problem(IPAddress.Parse("10.0.0.5")));
        Assert.NotNull(HostPlan.Problem(null));
    }

    [Fact]
    public void Router_problems_name_every_port_and_fit_the_status_message()
    {
        Assert.Equal("TCP 443, TCP 7881 and UDP 7882", HostPlan.PortList);
        var behind = HostPlan.Problem(IPAddress.Parse("192.168.100.200"))!;
        Assert.Contains("192.168.100.200", behind);
        foreach (var text in new[] { behind, HostPlan.NoRouterProblem })
        {
            Assert.Contains(HostPlan.PortList, text);
            Assert.Null(IpcValidator.Validate(new HostStatus(HostState.Failed, text, null, -1, true)));
        }
    }

    [Theory]
    [InlineData("10.1.2.3,203.0.113.7", 1)] // the provider's own connection is listed first
    [InlineData("203.0.113.7,10.1.2.3", 0)]
    [InlineData("0.0.0.0,192.168.0.2", 1)]
    [InlineData(",100.64.0.1", 1)]
    [InlineData(",0.0.0.0", 0)]
    public void The_public_connection_is_picked_when_a_router_lists_several(string addresses, int expected) =>
        Assert.Equal(expected, HostPlan.PickConnection(
            [.. addresses.Split(',').Select(a => a.Length == 0 ? null : IPAddress.Parse(a))]));

    [Fact]
    public void New_keys_are_valid_and_different_each_time()
    {
        var a = HostPlan.NewKeys();
        var b = HostPlan.NewKeys();
        Assert.True(HostPlan.IsKeyName(a.Key));
        Assert.True(HostPlan.IsSecret(a.Secret));
        Assert.Equal(64, a.Secret.Length);
        Assert.NotEqual(a.Secret, b.Secret);
        Assert.NotEqual(a.Key, b.Key);
    }

    [Fact]
    public void LiveKit_config_listens_locally_and_advertises_the_public_address()
    {
        var yaml = HostPlan.LiveKitYaml("CINEMA0011AABBCC", new string('a', 64), Public, Lan);
        Assert.Contains("port: 7880\n", yaml);
        Assert.Contains("bind_addresses:\n  - 127.0.0.1\n", yaml);
        Assert.Contains("tcp_port: 7881", yaml);
        Assert.Contains("udp_port: 7882", yaml);
        Assert.Contains("node_ip: 203.0.113.7", yaml);
        Assert.Contains("rtc:\n", yaml);
        Assert.Contains("  ips:\n    includes:\n      - 192.168.0.2/32\n      - 127.0.0.1/32\n  stun_servers:", yaml); // A164: never a VPN's address
        Assert.Contains("  stun_servers:\n    - 127.0.0.1:9\nkeys:", yaml); // A126: in the rtc block, and the only one
        Assert.DoesNotContain(HostPlan.MediaUdpPort.ToString(), HostPlan.NoLookupStunServer);
        Assert.Contains("keys:\n  CINEMA0011AABBCC: " + new string('a', 64) + "\n", yaml);
        Assert.Throws<ArgumentException>(() => HostPlan.LiveKitYaml("bad key!", new string('a', 64), Public, Lan));
        Assert.Throws<ArgumentException>(() => HostPlan.LiveKitYaml("CINEMA0011AABBCC", "short", Public, Lan));
        Assert.Throws<ArgumentException>(() => HostPlan.LiveKitYaml("CINEMA0011AABBCC", new string('a', 64), IPAddress.Parse("192.168.0.2"), Lan));
    }

    [Fact]
    public void Caddy_config_gets_an_ip_certificate_over_port_443_only()
    {
        var text = HostPlan.Caddyfile(Public, @"C:\Users\x\AppData\Local\Cinema\Host\caddy-data");
        Assert.Contains("admin off", text);
        Assert.Contains("persist_config off", text); // no copy of the config outside the host folder
        Assert.Contains("default_sni 203.0.113.7", text);
        Assert.Contains("203.0.113.7:443 {", text);
        Assert.Contains("profile shortlived", text);
        Assert.Contains("disable_http_challenge", text);
        Assert.Contains("reverse_proxy 127.0.0.1:7880", text);
        Assert.Contains("root \"C:/Users/x/AppData/Local/Cinema/Host/caddy-data\"", text);
        Assert.DoesNotContain("\r", text);
        Assert.Throws<ArgumentException>(() => HostPlan.Caddyfile(Public, "C:/bad\"path"));
        Assert.Throws<ArgumentException>(() => HostPlan.Caddyfile(IPAddress.Parse("100.64.1.1"), "C:/data"));
    }

    [Fact]
    public void Programs_are_pinned_to_github_releases_with_checksums()
    {
        foreach (var p in HostPlan.Programs)
        {
            Assert.StartsWith("https://github.com/", p.Url);
            Assert.Contains(p.Version, p.Url);
            Assert.Matches("^[0-9a-f]{64}$", p.Sha256);
            Assert.EndsWith(".exe", p.ExeName);
        }
        Assert.Equal("wss://203.0.113.7", HostPlan.PublicUrl(Public));
    }

    [Fact]
    public void Checksum_check_accepts_only_the_exact_bytes()
    {
        var data = Encoding.ASCII.GetBytes("hello");
        const string hash = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
        Assert.True(HostPlan.MatchesSha256(new MemoryStream(data), hash));
        Assert.True(HostPlan.MatchesSha256(new MemoryStream(data), hash.ToUpperInvariant()));
        Assert.False(HostPlan.MatchesSha256(new MemoryStream(Encoding.ASCII.GetBytes("hellO")), hash));
    }

    [Fact]
    public void Host_messages_round_trip_and_status_is_validated()
    {
        IpcMessage[] messages =
        [
            new HostPrepare(), new HostAllowFirewall(), new HostStart(), new HostStop(),
            new HostStatus(HostState.Running, "Hosting.", "wss://203.0.113.7", -1, true),
            new HostStatus(HostState.Preparing, "Downloading", null, 42, false),
        ];
        foreach (var m in messages)
        {
            Assert.Null(IpcValidator.Validate(m));
            var back = JsonSerializer.Deserialize<IpcMessage>(JsonSerializer.Serialize(m));
            Assert.Equal(m, back);
        }
        Assert.Equal("percent", IpcValidator.Validate(new HostStatus(HostState.Preparing, null, null, 101, false)));
        Assert.Equal("publicUrl", IpcValidator.Validate(new HostStatus(HostState.Running, null, "javascript:alert(1)", -1, true)));
        Assert.Equal("state", IpcValidator.Validate(new HostStatus((HostState)99, null, null, -1, false)));
    }

    [Fact]
    public void Controller_keeps_the_latest_status_and_reports_state_changes()
    {
        var sent = new List<IpcMessage>();
        var host = new HostController(sent.Add);
        var changes = new List<HostState>();
        host.StateChanged += s => changes.Add(s.State);

        host.Prepare();
        host.Start();
        Assert.IsType<HostPrepare>(sent[0]);
        Assert.IsType<HostStart>(sent[1]);
        Assert.Equal(HostState.Starting, host.State); // reads Starting as soon as it asks

        Assert.True(host.Handle(new HostStatus(HostState.Starting, "x", null, -1, true)));
        Assert.True(host.Handle(new HostStatus(HostState.Starting, "y", null, -1, true))); // same state: no event
        Assert.Null(host.PublicUrl);
        host.Handle(new HostStatus(HostState.Running, null, "wss://203.0.113.7", -1, true));
        Assert.Equal("wss://203.0.113.7", host.PublicUrl);
        Assert.Equal([HostState.Running], changes); // Starting was already the state

        host.OnDisconnected();
        Assert.False(host.IsRunning);
        Assert.Null(host.PublicUrl);
        Assert.False(host.Handle(new HostStop()));
    }

    [Fact]
    public void Keys_file_is_parsed_strictly()
    {
        var secret = new string('b', 64);
        Assert.Equal(("CINEMA0011AABBCC", secret), HostPlan.ParseKeys($"CINEMA0011AABBCC: {secret}\r\n"));
        Assert.Null(HostPlan.ParseKeys(null));
        Assert.Null(HostPlan.ParseKeys(""));
        Assert.Null(HostPlan.ParseKeys("CINEMA0011AABBCC: short"));
        Assert.Null(HostPlan.ParseKeys($"bad key!: {secret}"));
        Assert.EndsWith(Path.Combine("Cinema", "Host"), HostPlan.DefaultDir);
    }

    private static (HostController Host, List<IpcMessage> Sent, HostAutoRun Auto, Func<DateTimeOffset, DateTimeOffset> Advance) AutoRunRig()
    {
        var sent = new List<IpcMessage>();
        var host = new HostController(sent.Add);
        var clock = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var auto = new HostAutoRun(host, () => clock);
        return (host, sent, auto, t => clock = t);
    }

    private static HostStatus Status(HostState s, string? detail = null) =>
        new(s, detail, s == HostState.Running ? "wss://203.0.113.7" : null, -1, true, true);

    [Theory]
    [InlineData(LiveMode.AudioOnly, null, 7, true)]   // A118: sound only needs no screen capture
    [InlineData(LiveMode.AudioOnly, 7, null, false)]  // the audio stopped while hosting was starting
    [InlineData(LiveMode.Video, 7, null, true)]
    [InlineData(LiveMode.Video, null, 7, false)]
    public void Hosting_ready_goes_live_only_with_the_right_kind_of_session(LiveMode mode, int? capture, int? audio, bool goes)
    {
        var (host, sent, auto, _) = AutoRunRig();
        Assert.False(auto.Begin(mode, 7));
        host.Handle(Status(HostState.Running));
        Assert.Equal(goes ? HostAutoRun.Step.GoLiveNow : HostAutoRun.Step.Failed, auto.Update(false, capture, audio, out var why));
        Assert.Equal(goes, why is null);
        Assert.Equal(goes ? 0 : 1, sent.Count(m => m is HostStop)); // nothing to broadcast: don't leave the ports open
    }

    [Fact]
    public void A_capture_started_while_hosting_starts_does_not_go_live_by_itself()
    {
        var (host, sent, auto, _) = AutoRunRig();
        auto.Begin(LiveMode.Video, 1);
        host.Handle(Status(HostState.Running));
        Assert.Equal(HostAutoRun.Step.Failed, auto.Update(false, 2, null, out var why)); // capture 1 was confirmed, 2 runs now
        Assert.Contains("Go live again", why);
        Assert.Single(sent, m => m is HostStop);
    }

    [Fact]
    public void Go_live_waits_for_hosting_then_stops_it_after_the_broadcast()
    {
        var (host, sent, auto, _) = AutoRunRig();
        host.Handle(Status(HostState.Ready)); // an earlier state must not count for this attempt
        Assert.False(auto.Begin(LiveMode.Video, 1));
        Assert.IsType<HostStart>(sent[^1]);
        Assert.True(auto.IsWaiting);
        Assert.Equal(HostAutoRun.Step.None, auto.Update(false, 1, null, out _));

        host.Handle(Status(HostState.Starting, "Opening the router ports…"));
        Assert.Equal(HostAutoRun.Step.None, auto.Update(false, 1, null, out _));
        host.Handle(Status(HostState.Running));
        Assert.Equal(HostAutoRun.Step.GoLiveNow, auto.Update(false, 1, null, out _));
        Assert.False(auto.IsWaiting);

        Assert.Equal(HostAutoRun.Step.None, auto.Update(false, 1, null, out _)); // not live yet: keep hosting
        Assert.DoesNotContain(sent, m => m is HostStop);
        auto.Update(true, 1, null, out _);
        auto.Update(true, 1, null, out _);
        Assert.DoesNotContain(sent, m => m is HostStop);
        auto.Update(false, 1, null, out _); // broadcast ended
        Assert.Single(sent, m => m is HostStop);
        auto.Update(false, 1, null, out _);
        Assert.Single(sent, m => m is HostStop);
    }

    [Fact]
    public void Hosting_started_by_hand_is_used_and_stopped_after_the_broadcast()
    {
        var (host, sent, auto, _) = AutoRunRig();
        host.Handle(Status(HostState.Running));
        Assert.True(auto.Begin(LiveMode.Video, 1));
        Assert.DoesNotContain(sent, m => m is HostStart);
        auto.Update(true, 1, null, out _);
        auto.Update(false, 1, null, out _);
        Assert.Single(sent, m => m is HostStop);
    }

    [Fact]
    public void Failed_or_slow_hosting_reports_why_and_cleans_up()
    {
        var (host, sent, auto, advance) = AutoRunRig();
        auto.Begin(LiveMode.Video, 1);
        host.Handle(Status(HostState.Failed, "The router did not answer."));
        Assert.Equal(HostAutoRun.Step.Failed, auto.Update(false, 1, null, out var why));
        Assert.Contains("The router did not answer.", why);
        Assert.Single(sent, m => m is HostStop);
        Assert.False(auto.IsWaiting);

        (host, sent, auto, advance) = AutoRunRig();
        auto.Begin(LiveMode.Video, 1);
        advance(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero) + HostAutoRun.StartTimeout + TimeSpan.FromSeconds(1));
        Assert.Equal(HostAutoRun.Step.Failed, auto.Update(false, 1, null, out why));
        Assert.Contains("in time", why);

        (host, sent, auto, _) = AutoRunRig();
        auto.Begin(LiveMode.Video, 1);
        host.Handle(Status(HostState.Running));
        auto.Update(false, 1, null, out _);
        auto.GoLiveFailed(); // the broadcast could not be sent
        Assert.Single(sent, m => m is HostStop);

        (host, sent, auto, _) = AutoRunRig();
        auto.Begin(LiveMode.Video, 1);
        host.OnDisconnected(); // the companion went away while starting
        Assert.Equal(HostAutoRun.Step.Failed, auto.Update(false, 1, null, out _));
    }
}
