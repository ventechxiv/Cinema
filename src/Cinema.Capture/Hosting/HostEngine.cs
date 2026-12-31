using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;

namespace Cinema.Capture.Hosting;

/// <summary>
/// Easy hosting (A76): runs a LiveKit server and Caddy on this PC for the player's own broadcasts.
/// <list type="bullet">
/// <item>Prepare: downloads the pinned programs, checks them against checksums built into Cinema (nothing
/// unchecked ever runs), and makes this PC's server keys.</item>
/// <item>Firewall: three inbound rules for these two programs only, added once with Windows' permission prompt.</item>
/// <item>Start: reads the public address from the router, opens three router ports over UPnP, starts both
/// programs (they die with the companion), and waits for the IP-address certificate.</item>
/// <item>Stop: ends both programs and closes the router ports.</item>
/// </list>
/// </summary>
internal sealed class HostEngine : IAsyncDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly string baseDir;
    private readonly Action<HostStatus> report;
    private readonly StartStopGate gate = new(); // A95: Stop can interrupt Start
    private HostState state = HostState.NotSetUp;
    private string? detail;
    private string? publicUrl;
    private Process? liveKit, caddy;
    private Upnp? router;
    private readonly List<(int Port, ProtocolType Protocol)> opened = [];
    private nint job;

    public HostEngine(string baseDir, Action<HostStatus> report)
    {
        this.baseDir = baseDir;
        this.report = report;
    }

    /// <summary>%LOCALAPPDATA%\Cinema\Host: the programs, keys, configs and certificates.</summary>
    public static string DefaultDir => HostPlan.DefaultDir;

    private string ProgramDir => Path.Combine(baseDir, "programs");
    private string ExePath(HostProgram p) => Path.Combine(ProgramDir, p.ExeName);
    private string MarkerPath(HostProgram p) => Path.Combine(ProgramDir, p.ExeName + ".sha256");
    private string KeysPath => Path.Combine(baseDir, HostPlan.KeysFileName);
    private string LogDir => Path.Combine(baseDir, "logs");

    /// <summary>Set up: every program installed (or, A106, installed before A96 and updated on the next start) and keys made.</summary>
    public bool IsPrepared => HostPlan.Programs.All(p => IsInstalled(p) || NeedsOneTimeUpdate(p)) && ReadKeys() is not null;

    /// <summary>A106: installed before A96 (old marker): the next start downloads and checks it again, once.</summary>
    private bool NeedsOneTimeUpdate(HostProgram p)
    {
        try
        {
            return File.Exists(ExePath(p)) && File.Exists(MarkerPath(p)) && HostPlan.IsOldInstallMarker(p, File.ReadAllText(MarkerPath(p)));
        }
        catch (IOException)
        {
            return false;
        }
    }

    private bool IsInstalled(HostProgram p) => File.Exists(ExePath(p)) && RecordedExeHash(p) is not null;

    /// <summary>A96: the hash recorded at install; null for a missing or old (zip-only) marker.</summary>
    private string? RecordedExeHash(HostProgram p)
    {
        try
        {
            return File.Exists(MarkerPath(p)) ? HostPlan.ParseInstallMarker(p, File.ReadAllText(MarkerPath(p))) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>A96: true when the program on disk is still the one installed; otherwise it counts as not installed.</summary>
    private bool ExeUnchanged(HostProgram p)
    {
        var expected = RecordedExeHash(p);
        bool ok;
        try
        {
            using var exe = File.OpenRead(ExePath(p));
            ok = expected is not null && HostPlan.MatchesSha256(exe, expected);
        }
        catch (IOException)
        {
            ok = false;
        }
        if (!ok)
        {
            Log.Warn($"Hosting: {p.ExeName} does not match the copy that was installed; it must be set up again.");
            try { File.Delete(MarkerPath(p)); } catch (IOException) { }
        }
        return ok;
    }

    /// <summary>This PC's server keys, or null before Prepare.</summary>
    public (string Key, string Secret)? ReadKeys()
    {
        try
        {
            return File.Exists(KeysPath) ? HostPlan.ParseKeys(File.ReadAllText(KeysPath)) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void ReportNow() => Report();

    private void Set(HostState s, string? d = null, string? url = null, int percent = -1)
    {
        state = s;
        detail = d;
        publicUrl = url;
        Report(percent);
    }

    private int lastPercent = -2;
    private bool? firewallKnown; // the firewall check starts PowerShell, so it runs only when something changed

    private void Report(int percent = -1)
    {
        if (percent >= 0 && percent == lastPercent) return; // download progress: whole percents only
        lastPercent = percent;
        var prepared = IsPrepared;
        firewallKnown ??= FirewallReady();
        var s = state == HostState.NotSetUp && prepared ? HostState.Ready : state;
        report(new HostStatus(s, detail is { Length: > 500 } ? detail[..500] : detail, publicUrl, percent, firewallKnown.Value, prepared));
    }

    // ---------------- Prepare ----------------

    public async Task PrepareAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (state is HostState.Running or HostState.Starting) return;
            Directory.CreateDirectory(ProgramDir);
            Directory.CreateDirectory(LogDir);
            var missing = HostPlan.Programs.Where(p => !IsInstalled(p)).ToList();
            var total = missing.Sum(p => p.ApproxBytes);
            long done = 0;
            foreach (var p in missing)
            {
                Set(HostState.Preparing, $"Downloading {p.Name} {p.Version}…", percent: total == 0 ? 0 : (int)(done * 100 / total));
                await InstallAsync(p, bytes => Report(total == 0 ? 0 : (int)Math.Min(99, (done + bytes) * 100 / total)), ct);
                done += p.ApproxBytes;
            }
            if (ReadKeys() is null)
            {
                var (key, secret) = HostPlan.NewKeys();
                await File.WriteAllTextAsync(KeysPath, $"{key}: {secret}\n", ct);
                Log.Info("Hosting: made this PC's server keys.");
            }
            firewallKnown = null; // new program paths may need new rules
            Set(HostState.Ready, "Hosting is set up.");
            Log.Info("Hosting: programs checked and ready.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("Hosting: preparing failed", ex);
            Set(HostState.Failed, "Setting up hosting failed: " + ex.Message);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task InstallAsync(HostProgram p, Action<long> progress, CancellationToken ct)
    {
        var zip = Path.Combine(ProgramDir, p.ExeName + ".download");
        try
        {
            using (var response = await Http.GetAsync(p.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(zip);
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;
                    if (read > p.ApproxBytes * 2) throw new InvalidDataException($"{p.Name} download is far larger than expected.");
                    progress(read);
                }
            }
            await using (var check = File.OpenRead(zip))
            {
                if (!HostPlan.MatchesSha256(check, p.Sha256))
                    throw new InvalidDataException($"{p.Name} did not match its checksum, so it was not installed.");
            }
            using (var archive = ZipFile.OpenRead(zip))
            {
                var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals(p.ExeName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{p.Name} download has no {p.ExeName}.");
                entry.ExtractToFile(ExePath(p), overwrite: true);
            }
            string exeHash;
            await using (var exe = File.OpenRead(ExePath(p)))
                exeHash = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(exe, ct));
            await File.WriteAllTextAsync(MarkerPath(p), HostPlan.InstallMarker(p, exeHash), ct);
            Log.Info($"Hosting: installed {p.Name} {p.Version} (checksum matched).");
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { }
        }
    }

    // ---------------- Firewall ----------------

    /// <summary>True when the "Cinema host" rules exist for the current program paths.</summary>
    public bool FirewallReady()
    {
        try
        {
            if (!IsPrepared) return false;
            var marker = Path.Combine(baseDir, "firewall.txt");
            if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != FirewallFingerprint()) return false;
            // The marker is written only once the rules were there. A check that cannot run does not undo that (A133).
            var count = CountFirewallRules();
            if (count is null or FirewallStep.RuleCount) return true;
            Log.Warn($"Hosting: {count} of {FirewallStep.RuleCount} firewall rules found; they must be added again.");
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string FirewallFingerprint() => string.Join("|", HostPlan.Programs.Select(ExePath));

    /// <summary>How many of our rules exist; null when Windows gave no answer.</summary>
    private static int? CountFirewallRules()
    {
        var text = RunQuiet("powershell.exe",
            $"-NoProfile -NonInteractive -Command \"@(Get-NetFirewallRule -Group '{FirewallStep.Group}' -ErrorAction SilentlyContinue).Count\"");
        if (int.TryParse(text?.Trim(), out var n)) return n;
        Log.Warn("Hosting: the firewall rules could not be counted.");
        return null;
    }

    /// <summary>A program's output, or null if it could not start or took over 20 seconds.</summary>
    private static string? RunQuiet(string exe, string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, arguments)
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (output.Wait(TimeSpan.FromSeconds(20))) return output.Result;
            p.Kill(); // our own check, stuck
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn($"Hosting: {exe} could not run: {ex.Message}");
            return null;
        }
    }

    private int firewallBusy;

    /// <summary>Adds the three rules with one Windows permission prompt. False if they were not added; the reason is shown and logged (A133).</summary>
    public async Task<bool> AllowFirewallAsync()
    {
        if (!IsPrepared) { Set(HostState.Failed, "Set up hosting first."); return false; }
        if (Interlocked.Exchange(ref firewallBusy, 1) == 1) return false; // already asking
        try
        {
            Set(state, FirewallStep.Checking, publicUrl);
            var problem = await AddFirewallRulesAsync();
            if (problem is not null)
            {
                firewallKnown = false;
                Set(state, problem, publicUrl);
                return false;
            }
            await File.WriteAllTextAsync(Path.Combine(baseDir, "firewall.txt"), FirewallFingerprint());
            firewallKnown = true;
            Log.Info("Hosting: firewall rules added.");
            Set(state == HostState.Failed ? HostState.Ready : state, url: publicUrl);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Hosting: the firewall step failed", ex);
            firewallKnown = false;
            Set(state, FirewallStep.Prefix + "this step failed: " + ex.Message, publicUrl);
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref firewallBusy, 0);
        }
    }

    /// <summary>Null when the rules are there, otherwise what to tell the player.</summary>
    private async Task<string?> AddFirewallRulesAsync()
    {
        // Plain text, not encoded or hidden inside the command: security programs distrust that (A133).
        var script = FirewallStep.Script(ExePath(HostPlan.Caddy), ExePath(HostPlan.LiveKit));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"")
        {
            UseShellExecute = true,
            Verb = "runas", // Windows' own permission prompt
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        string problem;
        try
        {
            using var p = Process.Start(psi)!; // returns once the prompt is answered
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            try
            {
                await p.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                Log.Warn("Hosting: adding the firewall rules did not finish within a minute.");
                return FirewallStep.TimedOut;
            }
            int? exit = null;
            try { exit = p.ExitCode; } catch (Exception ex) { Log.Warn("Hosting: no result from the firewall commands: " + ex.Message); }
            if (exit == 0) return null; // the script counted the rules itself
            var running = FirewallStep.ServiceRunning(RunQuiet("sc.exe", "query mpssvc") ?? "");
            Log.Warn($"Hosting: firewall rules not added (code {exit?.ToString() ?? "unknown"}, firewall service {running switch { true => "running", false => "off", _ => "unknown" }}).");
            problem = FirewallStep.Describe(exit, running);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Warn("Hosting: Windows' firewall question was answered No.");
            return FirewallStep.SaidNo;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Warn($"Hosting: Windows would not start the firewall commands (code {ex.NativeErrorCode}: {ex.Message}).");
            problem = FirewallStep.CouldNotStart(ex.NativeErrorCode);
        }
        return CountFirewallRules() == FirewallStep.RuleCount ? null : problem; // for example added by hand
    }

    // ---------------- Start / stop ----------------

    /// <summary>Starts hosting off the caller's thread. Requests run in the order they were made (A144).</summary>
    public Task StartAsync(CancellationToken companion)
    {
        var run = gate.BeginStart(companion);
        var turn = gate.WaitAsync(run.Token);
        return Task.Run(() => StartAsync(run, turn));
    }

    private async Task StartAsync(CancellationTokenSource run, Task turn)
    {
        var ct = run.Token;
        try
        {
            await turn;
        }
        catch (OperationCanceledException)
        {
            gate.EndStart(run); // stopped before it began
            return;
        }
        try
        {
            if (state is HostState.Running) { Report(); return; }
            if (!IsPrepared) { Set(HostState.Failed, "Set up hosting first."); return; }
            var outdated = HostPlan.Programs.Where(NeedsOneTimeUpdate).ToList();
            if (outdated.Count > 0)
            {
                // A106: programs installed before A96 have no recorded program hash: download and check them again, once.
                Set(HostState.Starting, "Updating the server programs (one time)…");
                Log.Info("Hosting: updating " + string.Join(", ", outdated.Select(p => p.Name)) + " installed by an older version (one time).");
                foreach (var p in outdated) await InstallAsync(p, _ => { }, ct);
            }
            if (!HostPlan.Programs.All(ExeUnchanged))
            {
                firewallKnown = null;
                Set(HostState.Failed, "A server program changed on disk since it was installed, so it was not started. Reinstall needed: press Set up again.");
                return;
            }
            var keys = ReadKeys()!.Value;
            Set(HostState.Starting, "Asking the router for this connection's internet address…");

            router = await Upnp.FindAsync(ct);
            if (router is null)
            {
                var vpn = VpnHelp.FindActive(); // A161
                if (vpn is not null) Log.Info($"Hosting: {vpn} is on.");
                Set(HostState.Failed, Upnp.FindLanAddress() is null ? HostPlan.NoNetworkProblem
                    : vpn is not null ? VpnHelp.RouterProblem(vpn) : HostPlan.NoRouterProblem);
                return;
            }
            var ip = await router.GetExternalAddressAsync(ct);
            var kind = HostPlan.Classify(ip);
            if (HostPlan.Problem(ip) is { } problem)
            {
                Log.Warn($"Hosting: {router.Router} reports a {kind} internet address ({ip?.ToString() ?? "none"}).");
                Set(HostState.Failed, problem);
                return;
            }
            Log.Info($"Hosting: router {router.Router}; public address found; this PC {router.LocalIp}.");

            Set(HostState.Starting, "Opening the router ports…");
            leaseSeconds = RouterForwards.LeaseSeconds;
            var thisPc = router.LocalIp.ToString();
            foreach (var (port, protocol) in HostPlan.Forwards)
            {
                // A94: never take over a forward the player (or another program) made; A93: clear our own leftovers.
                RouterForward? existing = null;
                var known = false;
                try { existing = await router.GetForwardAsync(port, protocol, ct); known = true; }
                catch (UpnpException ex) { Log.Warn($"Hosting: the router could not say what {RouterForwards.Proto(protocol)} {port} forwards to ({ex.Message}); adding ours."); }
                switch (RouterForwards.Decide(existing, thisPc))
                {
                    case ForwardAction.Conflict:
                        Log.Warn($"Hosting: {RouterForwards.Proto(protocol)} {port} already forwards elsewhere; not hosting.");
                        await StopCoreAsync();
                        Set(HostState.Failed, RouterForwards.ConflictMessage(port, protocol, existing!, thisPc));
                        return;
                    case ForwardAction.RemoveLeftoverThenAdd:
                        Log.Info($"Hosting: removing a leftover {RouterForwards.Proto(protocol)} {port} forward from an earlier session.");
                        await router.RemoveForwardAsync(port, protocol, ct);
                        break;
                }
                // A146: listed first, so that a start interrupted here (the router may already have opened it) still closes it.
                // Not when the router could not say what is there: that might be somebody else's.
                if (known) opened.Add((port, protocol));
                try
                {
                    await AddForwardAsync(port, protocol, ct);
                }
                catch (UpnpException)
                {
                    opened.Remove((port, protocol)); // refused: nothing was opened
                    throw;
                }
                if (!known) opened.Add((port, protocol));
            }
            lastRenewUtc = DateTime.UtcNow;
            var listed = new List<string>();
            foreach (var (port, protocol) in HostPlan.Forwards) listed.Add(await router.DescribeForwardAsync(port, protocol, ct));
            Log.Info("Hosting: the router reports " + string.Join("; ", listed) + ".");

            Set(HostState.Starting, "Starting the server…");
            var liveKitConfig = Path.Combine(baseDir, "livekit.yaml");
            var caddyConfig = Path.Combine(baseDir, "Caddyfile");
            await File.WriteAllTextAsync(liveKitConfig, HostPlan.LiveKitYaml(keys.Key, keys.Secret, ip!, router.LocalIp), ct);
            await File.WriteAllTextAsync(caddyConfig, HostPlan.Caddyfile(ip!, Path.Combine(baseDir, "caddy-data")), ct);
            EnsureJob();
            liveKit = StartProgram(ExePath(HostPlan.LiveKit), $"--config \"{liveKitConfig}\"", "livekit");
            caddy = StartProgram(ExePath(HostPlan.Caddy), $"run --config \"{caddyConfig}\" --adapter caddyfile", "caddy");

            Set(HostState.Starting, "Getting the security certificate (first time: a few seconds)…");
            if (!await WaitForLocalServerAsync(ct)) throw new IOException("The LiveKit server did not start (see logs\\livekit.log).");
            if (!await WaitForCertificateAsync(ip!, router.LocalIp, HostPlan.TlsPort, CertificateTime, ct))
                throw new IOException(HostPlan.NoCertificateProblem);

            Set(HostState.Running, "Hosting.", HostPlan.PublicUrl(ip!));
            Log.Info("Hosting: running.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A95: Stop (or the companion closing) interrupted the start: clean up and end in Ready, not Starting.
            Log.Info("Hosting: start cancelled; cleaning up.");
            await StopCoreAsync();
            Set(HostState.Ready, "Not hosting.");
        }
        catch (Exception ex)
        {
            // Includes timeouts (TaskCanceledException without a cancel request).
            Log.Error("Hosting: start failed", ex);
            await StopCoreAsync();
            Set(HostState.Failed, ex.Message);
        }
        finally
        {
            gate.EndStart(run);
            gate.Release();
        }
    }

    /// <summary>Stops hosting off the caller's thread, before any start requested later (A144).</summary>
    public Task StopAsync()
    {
        gate.CancelStart(); // A95: a start in progress gives up the gate at its next await
        var turn = gate.WaitAsync();
        return Task.Run(() => StopAsync(turn));
    }

    private async Task StopAsync(Task turn)
    {
        await turn;
        try
        {
            if (state is not (HostState.Running or HostState.Starting or HostState.Failed)) { Report(); return; }
            Set(HostState.Stopping, "Stopping the server…");
            await StopCoreAsync();
            Set(HostState.Ready, "Not hosting.");
            Log.Info("Hosting: stopped; router ports closed.");
        }
        finally
        {
            gate.Release();
        }
    }

    private int leaseSeconds = RouterForwards.LeaseSeconds;
    private DateTime lastRenewUtc;
    private int renewing;

    /// <summary>A93: adds a forward with the current lease; routers that only take permanent forwards get lease 0.</summary>
    private async Task AddForwardAsync(int port, ProtocolType protocol, CancellationToken ct)
    {
        try
        {
            await router!.AddForwardAsync(port, protocol, RouterForwards.Description, leaseSeconds, ct);
        }
        catch (UpnpException ex) when (ex.Code == RouterForwards.OnlyPermanentLeasesSupported && leaseSeconds != 0)
        {
            Log.Warn("Hosting: the router only accepts permanent forwards (UPnP 725); using them. They are removed when hosting stops.");
            leaseSeconds = 0;
            await router!.AddForwardAsync(port, protocol, RouterForwards.Description, 0, ct);
        }
    }

    /// <summary>A93: renews the forwards' leases while running (called from the companion's 1 s loop).</summary>
    private void RenewIfDue()
    {
        if (state != HostState.Running || leaseSeconds == 0 || !RouterForwards.RenewDue(lastRenewUtc, DateTime.UtcNow)) return;
        if (Interlocked.Exchange(ref renewing, 1) == 1) return;
        lastRenewUtc = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            await gate.WaitAsync();
            try
            {
                if (state != HostState.Running || router is null) return;
                foreach (var (port, protocol) in opened)
                {
                    try { await AddForwardAsync(port, protocol, CancellationToken.None); }
                    catch (Exception ex) { Log.Warn($"Hosting: could not renew router port {RouterForwards.Proto(protocol)} {port} ({ex.Message})."); }
                }
                Log.Info($"Hosting: renewed the router ports for {(leaseSeconds == 0 ? "good" : leaseSeconds / 60 + " minutes")}.");
            }
            finally
            {
                gate.Release();
                Volatile.Write(ref renewing, 0);
            }
        });
    }

    private async Task StopCoreAsync()
    {
        foreach (var p in new[] { caddy, liveKit })
        {
            try { if (p is { HasExited: false }) { p.Kill(entireProcessTree: true); await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); } }
            catch (Exception ex) { Log.Warn($"Hosting: could not stop a server program ({ex.Message})."); }
            p?.Dispose();
        }
        caddy = liveKit = null;
        if (router is not null)
        {
            foreach (var (port, protocol) in opened)
            {
                try { await router.RemoveForwardAsync(port, protocol, CancellationToken.None); }
                catch (Exception ex) { Log.Warn($"Hosting: could not close router port {protocol} {port} ({ex.Message})."); }
            }
        }
        opened.Clear();
        publicUrl = null;
    }

    /// <summary>True while the server programs are running (checked by the companion's loop).</summary>
    public bool CheckAlive()
    {
        if (state != HostState.Running) return true;
        RenewIfDue();
        if (liveKit is { HasExited: false } && caddy is { HasExited: false }) return true;
        Log.Warn("Hosting: a server program stopped by itself.");
        _ = Task.Run(async () =>
        {
            await gate.WaitAsync();
            try { await StopCoreAsync(); Set(HostState.Failed, "The server stopped unexpectedly (see the logs in KittyCast's Host folder)."); }
            finally { gate.Release(); }
        });
        return false;
    }

    private Process StartProgram(string exe, string arguments, string logName)
    {
        var psi = new ProcessStartInfo(exe, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = baseDir,
        };
        var p = Process.Start(psi) ?? throw new IOException($"Could not start {Path.GetFileName(exe)}.");
        if (job != 0) AssignProcessToJobObject(job, p.Handle);
        var log = new StreamWriter(Path.Combine(LogDir, logName + ".log"), append: false) { AutoFlush = true };
        var sync = new object();
        var closed = false; // A147: the last lines can arrive after Exited; writing them to the closed file ended the companion
        void Line(string? l)
        {
            if (l is null) return;
            lock (sync)
            {
                if (closed) return;
                try { log.WriteLine(l); }
                catch (IOException) { } // a full disk must not end the companion either
            }
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => { lock (sync)
            {
                closed = true;
                try { log.Dispose(); } catch (IOException) { }
            }
        };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    private static async Task<bool> WaitForLocalServerAsync(CancellationToken ct)
    {
        for (var i = 0; i < 40; i++)
        {
            try
            {
                using var r = await Http.GetAsync($"http://127.0.0.1:{HostPlan.LocalPort}/", ct);
                return true;
            }
            catch (HttpRequestException) { }
            await Task.Delay(250, ct);
        }
        return false;
    }

    /// <summary>Connects to this PC's port 443 the way a guest does (no server name) and checks the certificate is valid for the IP.</summary>
    private static readonly TimeSpan CertificateTime = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Waits until Caddy answers with a valid certificate for the public address. A163: asks on this PC's own address and on its
    /// home network address. A VPN's split tunnelling moves an excluded program's port to the home address only, so 127.0.0.1
    /// stays silent although guests can get in.
    /// </summary>
    internal static async Task<bool> WaitForCertificateAsync(IPAddress ip, IPAddress lan, int port, TimeSpan patience, CancellationToken ct)
    {
        var until = DateTime.UtcNow + patience; // by the clock: a refused try alone can take 2 s on Windows
        do
        {
            var answers = await Task.WhenAll(HasCertificateAsync(IPAddress.Loopback, port, ip, ct), HasCertificateAsync(lan, port, ip, ct));
            if (answers[0] || answers[1])
            {
                if (!answers[0]) Log.Info("Hosting: the server answers on the home network address only (a VPN's split tunnelling does this).");
                return true;
            }
            await Task.Delay(1000, ct);
        }
        while (DateTime.UtcNow < until);
        return false;
    }

    private static async Task<bool> HasCertificateAsync(IPAddress at, int port, IPAddress ip, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var tcp = new TcpClient(AddressFamily.InterNetwork);
            await tcp.ConnectAsync(at, port, limit.Token);
            await using var ssl = new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = ip.ToString() }, limit.Token);
            return true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or System.Security.Authentication.AuthenticationException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; } // no answer in time
    }

    // ---------------- Job object: the server programs end with the companion ----------------

    private void EnsureJob()
    {
        if (job != 0) return;
        job = CreateJobObjectW(0, null);
        if (job == 0) return;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
    }

    public async ValueTask DisposeAsync()
    {
        await StopCoreAsync();
        if (job != 0) { CloseHandle(job); job = 0; }
        gate.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);
}
