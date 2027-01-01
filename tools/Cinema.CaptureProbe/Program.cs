using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Player;
using HostState = Cinema.Shared.Ipc.HostState;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;
using Win32 = TerraFX.Interop.Windows.Windows;

// Usage: Cinema.CaptureProbe <path to Cinema.Capture.dll> [output dir for a sample frame]
// Radio only (A113): CINEMA_PROBE_RADIO=<ws url> runs just the Radio sound analysis (keys from CINEMA_PROBE_KEYS);
// CINEMA_PROBE_RADIO_SPC=1 publishes in single-peer-connection mode.
if (Environment.GetEnvironmentVariable("CINEMA_PROBE_RADIO") is { Length: > 0 } radioUrl)
{
    var line = File.ReadLines(Environment.GetEnvironmentVariable("CINEMA_PROBE_KEYS")!).First(l => l.Contains(':'));
    var radioFailures = 0;
    RadioAnalysis.Run(radioUrl, line[..line.IndexOf(':')].Trim(), line[(line.IndexOf(':') + 1)..].Trim(),
        (ok, what) => { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) radioFailures++; },
        singlePeerConnection: Environment.GetEnvironmentVariable("CINEMA_PROBE_RADIO_SPC") == "1");
    Console.WriteLine(radioFailures == 0 ? "ALL RADIO CHECKS PASSED" : $"{radioFailures} RADIO CHECK(S) FAILED");
    return radioFailures == 0 ? 0 : 1;
}

// Audio cost (A114 follow-up): CINEMA_PROBE_AUDIOCOST=<ws url> publishes a 720p30 video broadcast with music
// three ways (RED on 128, RED off 128, RED on 96 kbps) and measures the sound's rate at both ends (keys from CINEMA_PROBE_KEYS).
// CINEMA_PROBE_AUDIOCOST_SET=on:96,off:128 measures those RED:kbps settings instead,
// as audio-only broadcasts (no picture), all at the same time.
if (Environment.GetEnvironmentVariable("CINEMA_PROBE_AUDIOCOST") is { Length: > 0 } costUrl)
{
    var line = File.ReadLines(Environment.GetEnvironmentVariable("CINEMA_PROBE_KEYS")!).First(l => l.Contains(':'));
    AudioCost.Run(costUrl, line[..line.IndexOf(':')].Trim(), line[(line.IndexOf(':') + 1)..].Trim());
    return 0;
}

// Join test (A79): CINEMA_PROBE_JOIN_CONFIG=<Cinema.json> joins the saved watch invite with a 45 s limit and reports.
if (Environment.GetEnvironmentVariable("CINEMA_PROBE_JOIN_CONFIG") is { Length: > 0 } joinConfig)
{
    var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(joinConfig));
    var saved = json.RootElement.GetProperty("WatchInvite").GetString();
    if (!Cinema.Shared.Live.InviteCode.TryParse(saved, DateTimeOffset.UtcNow, out var inv, out var why)) { Console.WriteLine("invite: " + why); return 2; }
    Console.WriteLine($"joining room \"{inv!.Room}\" ({inv.ServerUrl.Length} char address) with a 45 s limit…");
    var room = new LiveKit.Rtc.Room();
    var sw = Stopwatch.StartNew();
    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        room.ConnectAsync(inv.ServerUrl, inv.Token, new LiveKit.Rtc.RoomOptions(), cts.Token).GetAwaiter().GetResult();
        Console.WriteLine($"CONNECTED after {sw.Elapsed.TotalSeconds:0.0} s; connected={room.IsConnected}");
        Thread.Sleep(3000);
        room.DisconnectAsync().GetAwaiter().GetResult();
        return 0;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAILED after {sw.Elapsed.TotalSeconds:0.0} s: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

unsafe
{
    var companionDll = Path.GetFullPath(args[0]);
    var outDir = args.Length > 1 ? args[1] : Path.GetTempPath();
    var failures = new List<string>();
    Task<IpcMessage?>? pendingRead = null;
    var lastDistinct = 0; // distinct colours in 2000 samples of the last frame Consume read
    void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failures.Add(what); }

    // Own D3D11 device (stands in for the game's).
    ID3D11Device* dev0; ID3D11DeviceContext* ctx0;
    Marshal.ThrowExceptionForHR(D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, HMODULE.NULL,
        (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, D3D11.D3D11_SDK_VERSION, &dev0, null, &ctx0));
    var device = dev0; var ctx = ctx0;
    long luid;
    {
        IDXGIDevice* dxgi; IDXGIAdapter* adapter; DXGI_ADAPTER_DESC desc;
        device->QueryInterface(Win32.__uuidof<IDXGIDevice>(), (void**)&dxgi);
        dxgi->GetAdapter(&adapter); adapter->GetDesc(&desc);
        luid = ((long)desc.AdapterLuid.HighPart << 32) | desc.AdapterLuid.LowPart;
        Console.WriteLine("Probe adapter: " + new string(&desc.Description.e0).TrimEnd('\0'));
        adapter->Release(); dxgi->Release();
    }

    var pipeName = "Cinema_" + Guid.NewGuid().ToString("N");
    var token = IpcValidator.NewToken();
    using var pipe = Cinema.Plugin.Companion.CompanionPipe.Create(pipeName); // exactly what the plugin uses
    // Launch exactly as the plugin does (apphost exe + XIVLauncher runtime via DOTNET_ROOT).
    var xlRuntime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "runtime");
    var psi = Cinema.Plugin.Companion.CompanionLaunch.Build(Path.GetDirectoryName(companionDll)!, xlRuntime, pipeName, token, Environment.ProcessId);
    psi.RedirectStandardOutput = false;
    using var proc = Process.Start(psi)!;
    var companionLines = new System.Collections.Concurrent.ConcurrentQueue<string>(); // A114: some checks read the companion's log
    proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) { Console.WriteLine("  [companion] " + e.Data); companionLines.Enqueue(e.Data); } };
    proc.BeginErrorReadLine();

    var sw = Stopwatch.StartNew();
    pipe.WaitForConnectionAsync().Wait(TimeSpan.FromSeconds(20));
    Check(pipe.IsConnected, $"companion connected ({sw.ElapsedMilliseconds} ms after launch, runtime {psi.FileName})");
    Check(Cinema.Plugin.Companion.CompanionPipe.ClientIs(pipe, proc.Id), "pipe client process is the launched companion");
    Check(proc.ProcessName == "Cinema.Capture", $"shows in Task Manager as {proc.ProcessName}");
    var clr = proc.Modules.Cast<ProcessModule>().FirstOrDefault(m => m.ModuleName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase))?.FileName ?? "?";
    Check(!Cinema.Plugin.Companion.CompanionLaunch.IsRuntimeRoot(xlRuntime) || clr.StartsWith(xlRuntime, StringComparison.OrdinalIgnoreCase), $"runs on the XIVLauncher runtime ({clr})");
    var hello = Read();
    Check(hello is Hello h && IpcValidator.TokensMatch(token, h.Token) && h.ProcessId == proc.Id, "handshake token and pid match");
    Write(new Welcome(IpcConstants.ProtocolVersion, luid));

    // CINEMA_TEST_LOST (test builds of the companion only): it takes its graphics device for lost after that many seconds (A148).
    if (Environment.GetEnvironmentVariable("CINEMA_TEST_LOST") is { Length: > 0 })
    {
        Check(ReadUntil(m => m is IpcError { Code: "graphicsLost" }, 20000) is not null, "lost graphics: reported");
        var left = Stopwatch.StartNew();
        Check(proc.WaitForExit(15000), $"lost graphics: the helper ends ({left.ElapsedMilliseconds} ms)");
        Console.WriteLine(failures.Count == 0 ? "ALL CHECKS PASSED" : $"{failures.Count} CHECK(S) FAILED");
        return failures.Count == 0 ? 0 : 1;
    }

    // ---- A76: easy hosting, end to end on the real router (CINEMA_PROBE_HOST=1; runs alone) ----
    // CINEMA_PROBE_HOST=joins runs only the join check (A126), with CINEMA_PROBE_JOINS joins (default 10).
    var hostMode = Environment.GetEnvironmentVariable("CINEMA_PROBE_HOST");
    void CheckJoins(string? publicAddress)
    {
        if (publicAddress is null) { Check(false, "join check: hosting did not start"); return; }
        var (jk, js) = Cinema.Shared.Hosting.HostPlan.ParseKeys(File.ReadAllText(Path.Combine(Cinema.Shared.Hosting.HostPlan.DefaultDir, Cinema.Shared.Hosting.HostPlan.KeysFileName)))!.Value;
        JoinCheck.Run(Cinema.Shared.Hosting.HostPlan.LocalUrl, publicAddress, jk, js,
            int.TryParse(Environment.GetEnvironmentVariable("CINEMA_PROBE_JOINS"), out var jn) ? Math.Clamp(jn, 1, 50) : 10, Check);
    }
    if (hostMode == "joins")
    {
        Write(new HostStart());
        CheckJoins((ReadUntil(m => m is HostStatus { State: HostState.Running or HostState.Failed }, 180000) as HostStatus)?.PublicUrl);
        Write(new HostStop());
        Check(ReadUntil(m => m is HostStatus { State: HostState.Ready }, 30000) is not null, "hosting stops");
        Write(new Shutdown());
        proc.WaitForExit(20000);
        return failures.Count == 0 ? 0 : 1;
    }
    if (hostMode == "1")
    {
        Write(new HostPrepare());
        var prepared = ReadUntil(m => m is HostStatus { State: HostState.Ready or HostState.Failed }, 300000) as HostStatus;
        Check(prepared?.State == HostState.Ready, $"hosting set up: programs downloaded, checksums matched, keys made ({prepared?.Detail})");
        if (prepared is { State: HostState.Ready, FirewallReady: false })
        {
            Console.WriteLine("  Windows asks for permission to add the firewall rules: click Yes.");
            Write(new HostAllowFirewall());
            Check(ReadUntil(m => m is HostStatus { FirewallReady: true }, 180000) is not null, "firewall rules added after one permission prompt");
        }
        // A95: Stop interrupts a start in progress and it ends in Ready, not Starting.
        Write(new HostStart());
        Check(ReadUntil(m => m is HostStatus { State: HostState.Starting }, 30000) is not null, "hosting starts");
        var stopWatch = System.Diagnostics.Stopwatch.StartNew();
        Write(new HostStop());
        var interrupted = ReadUntil(m => m is HostStatus { State: HostState.Ready or HostState.Failed or HostState.Running }, 20000) as HostStatus;
        Check(interrupted?.State == HostState.Ready && stopWatch.ElapsedMilliseconds < 15000,
            $"Stop during Start ends in Ready within {stopWatch.ElapsedMilliseconds} ms ({interrupted?.State})");
        // A106: programs installed before A96 (old markers) are updated once by the next start, with no Set up.
        var programDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cinema", "Host", "programs");
        foreach (var p in Cinema.Shared.Hosting.HostPlan.Programs) File.WriteAllText(Path.Combine(programDir, p.ExeName + ".sha256"), p.Sha256);
        Write(new HostStart());
        var updating = ReadUntil(m => m is HostStatus { Detail: "Updating the server programs (one time)…" } or HostStatus { State: HostState.Running or HostState.Failed }, 60000) as HostStatus;
        Check(updating?.Detail == "Updating the server programs (one time)…" && updating.Prepared,
            $"with old install records (still counted as set up) the next start updates the server programs once ({updating?.Detail})");
        var running = updating?.State is HostState.Running or HostState.Failed ? updating
            : ReadUntil(m => m is HostStatus { State: HostState.Running or HostState.Failed }, 300000) as HostStatus;
        Check(Cinema.Shared.Hosting.HostPlan.Programs.All(p => Cinema.Shared.Hosting.HostPlan.ParseInstallMarker(p, File.ReadAllText(Path.Combine(programDir, p.ExeName + ".sha256"))) is not null),
            "after the update the install records carry the program hash");
        Check(running?.State == HostState.Running, $"hosting runs: router ports open, certificate valid for the public address ({running?.Detail})");
        if (running?.PublicUrl is { } publicUrl)
        {
            var keyLine = File.ReadAllLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cinema", "Host", "keys.txt"))
                .First(l => l.Contains(':'));
            var (hk, hs) = (keyLine[..keyLine.IndexOf(':')].Trim(), keyLine[(keyLine.IndexOf(':') + 1)..].Trim());
            var hostInvite = Cinema.Shared.Live.InviteCode.Create(hk, hs, publicUrl, "host-check", "Host check", TimeSpan.FromHours(1), DateTimeOffset.UtcNow);
            Cinema.Shared.Live.InviteCode.TryParse(hostInvite, DateTimeOffset.UtcNow, out var parsedInvite, out _);
            var guest = new LiveKit.Rtc.Room();
            try
            {
                using var joinCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                guest.ConnectAsync(parsedInvite!.ServerUrl, parsedInvite.Token, new LiveKit.Rtc.RoomOptions(), joinCts.Token).GetAwaiter().GetResult();
                Check(guest.IsConnected, $"a guest joins through a {hostInvite.Length}-character invite to wss://<public IP>");
                guest.DisconnectAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Check(false, $"a guest joins through an invite to the public address ({ex.GetType().Name}: {ex.Message})");
            }
        }
        // A81: a room code, end to end through Caddy's /cinema/join to the companion, then a real join with the pass.
        if (running?.PublicUrl is { } roomUrl)
        {
            var keyLine2 = File.ReadAllLines(Path.Combine(Cinema.Shared.Hosting.HostPlan.DefaultDir, Cinema.Shared.Hosting.HostPlan.KeysFileName)).First(l => l.Contains(':'));
            var (rk, rs) = (keyLine2[..keyLine2.IndexOf(':')].Trim(), keyLine2[(keyLine2.IndexOf(':') + 1)..].Trim());
            var password = Cinema.Shared.Live.RoomCode.NewPassword();
            Write(new RoomCodeOpen("Probe room", password, rk, rs));
            Check(ReadUntil(m => m is RoomCodeStatus { Open: true }, 5000) is not null, "room codes open on the companion");
            var roomCode = Cinema.Shared.Live.RoomCode.Create(roomUrl, "Probe room", password);
            Cinema.Shared.Live.RoomCode.TryParse(roomCode, out var roomInfo, out _);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var joinUri = Cinema.Shared.Live.RoomCode.JoinUri(roomInfo!.ServerUrl);
            var wrongReply = http.PostAsync(joinUri, System.Net.Http.Json.JsonContent.Create(new Cinema.Shared.Live.RoomJoinRequest("Probe room", Cinema.Shared.Live.RoomCode.NewPassword(), "Probe friend"))).GetAwaiter().GetResult();
            Check((int)wrongReply.StatusCode == 403, $"a wrong room password is refused over the internet path ({(int)wrongReply.StatusCode})");
            // A103: live status through Caddy's /cinema/status route.
            var hostStatusUri = Cinema.Shared.Live.RoomCode.StatusUri(roomInfo.ServerUrl);
            using (var st = http.PostAsync(hostStatusUri, System.Net.Http.Json.JsonContent.Create(new Cinema.Shared.Live.RoomStatusRequest(roomInfo.Room, roomInfo.Password))).GetAwaiter().GetResult())
            {
                var body = st.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Check((int)st.StatusCode == 200 && body == "{\"live\":false,\"viewers\":0}", $"status answers through https://<public IP>{Cinema.Shared.Live.RoomCode.StatusPath} ({(int)st.StatusCode} {body})");
            }
            using (var st = http.PostAsync(hostStatusUri, System.Net.Http.Json.JsonContent.Create(new Cinema.Shared.Live.RoomStatusRequest(roomInfo.Room, Cinema.Shared.Live.RoomCode.NewPassword()))).GetAwaiter().GetResult())
                Check((int)st.StatusCode == 403, $"status with a wrong password is refused over the internet path ({(int)st.StatusCode})");
            var okReply = http.PostAsync(joinUri, System.Net.Http.Json.JsonContent.Create(new Cinema.Shared.Live.RoomJoinRequest(roomInfo.Room, roomInfo.Password, "Probe friend"))).GetAwaiter().GetResult();
            var pass = okReply.IsSuccessStatusCode ? System.Text.Json.JsonSerializer.Deserialize<Cinema.Shared.Live.RoomJoinReply>(okReply.Content.ReadAsStringAsync().GetAwaiter().GetResult())?.Token : null;
            Check(pass is not null, $"a {roomCode.Length}-character room code gets a pass from https://<public IP>{Cinema.Shared.Live.RoomCode.JoinPath} ({(int)okReply.StatusCode})");
            Check(ReadUntil(m => m is RoomCodeStatus { Joined: >= 1, LastJoiner: "Probe friend" }, 5000) is not null, "the host sees who joined with the room code");
            if (pass is not null)
            {
                var friend = new LiveKit.Rtc.Room();
                try
                {
                    using var joinCts2 = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    friend.ConnectAsync(roomInfo.ServerUrl, pass, new LiveKit.Rtc.RoomOptions(), joinCts2.Token).GetAwaiter().GetResult();
                    Check(friend.IsConnected && friend.LocalParticipant?.Name == "Probe friend", $"joins the room with the pass, under the name they chose ({friend.LocalParticipant?.Name})");
                    friend.DisconnectAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex) { Check(false, $"joins the room with the room-code pass ({ex.GetType().Name}: {ex.Message})"); }
            }
            Write(new RoomCodeClose());
            Check(ReadUntil(m => m is RoomCodeStatus { Open: false }, 5000) is not null, "room codes close");
        }

        CheckJoins(running?.PublicUrl);
        Write(new HostStop());
        Check(ReadUntil(m => m is HostStatus { State: HostState.Ready }, 30000) is not null, "hosting stops");
        SoundOnlyHosting();
        Thread.Sleep(500);
        var leftovers = Process.GetProcessesByName("livekit-server").Concat(Process.GetProcessesByName("caddy"))
            .Count(p => { try { return p.MainModule?.FileName?.Contains(Path.Combine("Cinema", "Host"), StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } });
        Check(leftovers == 0, $"no server program is left running ({leftovers})");
        Write(new Shutdown());
        proc.WaitForExit(20000);
        Console.WriteLine(failures.Count == 0 ? "ALL CHECKS PASSED" : $"{failures.Count} CHECK(S) FAILED");
        return failures.Count == 0 ? 0 : 1;
    }

    // A134: broadcasting while watching, both pictures read as the game reads them. CINEMA_PROBE_BOTH=<seconds> runs only this
    // (needs the server URL argument), so it can be pointed at any companion build.
    var bothOnly = int.TryParse(Environment.GetEnvironmentVariable("CINEMA_PROBE_BOTH"), out var bothSeconds) ? Math.Clamp(bothSeconds, 5, 600) : 0;
    if (bothOnly > 0 && args.Length > 2)
    {
        Write(new ListSources());
        var screens = ((SourceList)ReadUntil(m => m is SourceList)!).Sources.Where(s => s.Kind == CaptureSourceKind.Monitor).ToList();
        Check(MotionWindow.Show(), "the probe's moving window is on screen");
        BroadcastAndWatch((screens.FirstOrDefault(m => m.IsPrimary) ?? screens[0]).Id, args[2], "devkey", "secret", bothOnly);
        StillWindowLive(args[2], "devkey", "secret");
        var leaving = Stopwatch.StartNew();
        Write(new Shutdown());
        if (!proc.WaitForExit(15000)) { Console.WriteLine("FAIL companion did not exit; ending it"); proc.Kill(); return 1; }
        Check(leaving.ElapsedMilliseconds < 5000, $"companion exits on Shutdown ({leaving.ElapsedMilliseconds} ms)");
        Console.WriteLine(failures.Count == 0 ? "ALL CHECKS PASSED" : $"{failures.Count} CHECK(S) FAILED");
        return failures.Count == 0 ? 0 : 1;
    }

    Write(new ListSources());
    var list = (SourceList)ReadUntil(m => m is SourceList)!;
    var monitors = list.Sources.Where(s => s.Kind == CaptureSourceKind.Monitor).ToList();
    var windows = list.Sources.Where(s => s.Kind == CaptureSourceKind.Window).ToList();
    Console.WriteLine($"Sources: {monitors.Count} monitors, {windows.Count} windows");
    foreach (var m in monitors) Console.WriteLine("  " + m.Id + " " + m.Name);
    Check(monitors.Count > 0, "at least one monitor enumerated");
    Check(list.Sources.All(s => IpcValidator.IsSourceId(s.Id)), "all source ids valid");

    // A123: Windows sends frames only when the screen changes, so the probe keeps a small window moving instead of
    // relying on what happens to be on the desktop. It sits inside every crop the checks use.
    Check(MotionWindow.Show(), "the probe's moving window is on screen");

    var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    // First: later checks switch the companion to shared memory, which this one does not read.
    if (args.Length > 2)
    {
        var (bothKey, bothSecret) = ("devkey", "secret");
        if (Environment.GetEnvironmentVariable("CINEMA_PROBE_KEYS") is { Length: > 0 } bothKeys)
        {
            var line = File.ReadLines(bothKeys).First(l => l.Contains(':'));
            (bothKey, bothSecret) = (line[..line.IndexOf(':')].Trim(), line[(line.IndexOf(':') + 1)..].Trim());
        }
        BroadcastAndWatch(primary.Id, args[2], bothKey, bothSecret, 15);
        StillWindowLive(args[2], bothKey, bothSecret);
    }

    // ---- Monitor capture ----
    Write(new StartCapture(1, primary.Id, new CaptureOptions(false, null, 30)));
    var surface = ReadUntil(m => m is CaptureSurface or CaptureStopped) as CaptureSurface;
    Check(surface is not null, $"monitor capture announced a surface ({surface?.Width}×{surface?.Height})");
    if (surface is not null)
    {
        var (frames, fps, nonBlack) = Consume(surface, TimeSpan.FromSeconds(3), saveAs: Path.Combine(outDir, "cinema-probe-monitor.bmp"));
        Check(frames > 45, $"received {frames} frames in 3 s ({fps:0.0} FPS, cap 30)");
        Check(fps <= 33, "FPS cap respected");
        Check(nonBlack, "frame content is not blank");

        // A69: the plugin's fallback (same code) opens the texture by a handle duplicated from the companion.
        ID3D11Device1* hd1; device->QueryInterface(Win32.__uuidof<ID3D11Device1>(), (void**)&hd1);
        var byHandle = Cinema.Plugin.Rendering.SharedHandleOpener.Open(hd1, proc.Handle, surface.SharedHandle, out var handleTex);
        hd1->Release();
        var handleOk = byHandle >= 0 && handleTex is not null;
        if (handleOk)
        {
            D3D11_TEXTURE2D_DESC hdesc; handleTex->GetDesc(&hdesc);
            handleOk = hdesc.Width == (uint)surface.Width && hdesc.Height == (uint)surface.Height;
            handleTex->Release();
        }
        Check(surface.SharedHandle != 0 && handleOk, $"texture opens by duplicated handle too (0x{byHandle:X8}, handle {surface.SharedHandle:X})");

        // Region change applies live → new generation at the crop size.
        Write(new UpdateCaptureOptions(new CaptureOptions(true, new CaptureRegion(100, 100, 640, 360), 30)));
        var cropped = ReadUntil(m => m is CaptureSurface cs && cs.Generation > surface.Generation, 5000) as CaptureSurface;
        Check(cropped is { Width: 640, Height: 360 }, "region change re-announced a 640×360 surface without restarting");
        if (cropped is not null)
        {
            var (f2, _, _) = Consume(cropped, TimeSpan.FromSeconds(1), null);
            Check(f2 > 10, $"cropped frames flow ({f2} in 1 s)");
        }
        // A region entirely outside the source must deliver nothing (not silently fall back to the full source).
        Write(new UpdateCaptureOptions(new CaptureOptions(false, new CaptureRegion(60000, 60000, 640, 360), 30)));
        var warn = ReadUntil(m => m is IpcError { Code: "regionOutsideSource" }, 4000);
        Check(warn is not null, "region outside the source is reported, not replaced by the full source");
        Write(new UpdateCaptureOptions(new CaptureOptions(false, null, 30)));
        var stats = ReadUntil(m => m is CaptureStats, 3000) as CaptureStats;
        Check(stats is not null, $"stats reported (source {stats?.SourceFps:0.0} FPS, copy {stats?.AvgCopyMs:0.000} ms)");
    }
    Write(new StopCapture());
    Check(ReadUntil(m => m is CaptureStopped { Reason: StopReason.UserRequested }, 3000) is not null, "stop acknowledged");
    Write(new StopCapture()); // A134: the plugin waits for an answer, so there must always be one
    Check(ReadUntil(m => m is CaptureStopped { SessionId: null, Reason: StopReason.UserRequested }, 3000) is not null, "a stop with nothing running is answered too");

    // ---- Audio (Phase 2) ----
    // The probe plays a quiet 440 Hz tone itself (-20 dBFS), so "one application" = the probe's own process.
    // The companion is the probe's child here, as it is FFXIV's child in game, so "desktop" mode excludes the probe.
    var probePid = Environment.ProcessId;
    var tone = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Frequency = 440, Gain = 0.1 };
    using var player = new NAudio.Wave.WasapiPlayerBuilder().WithSharedMode().Build();
    player.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(tone));
    player.Play();
    Thread.Sleep(400);
    Write(new ListAudioSources());
    var audioList = ReadUntil(m => m is AudioSourceList, 8000) as AudioSourceList;
    Check(audioList is not null && IpcValidator.Validate(audioList) is null, $"audio sources listed ({audioList?.Apps.Count} apps, {audioList?.Mics.Count} microphones)");
    Check(audioList?.Apps.Any(a => a.ProcessId == probePid && a.IsPlaying) == true, "the probe's own playing audio session is listed");
    foreach (var a in audioList?.Apps ?? []) Console.WriteLine($"  app {a.ProcessId} {a.ProcessName}{(a.IsPlaying ? " (playing)" : "")}");

    BrowserSound();
    MediaButtons();

    var appAudio = new Cinema.Shared.Audio.AudioOptions(Cinema.Shared.Audio.AudioCaptureMode.Application, probePid, 1f, false, false, null, 1f, false);
    Write(new StartCapture(3, primary.Id, new CaptureOptions(false, null, 30, appAudio)));
    var toneLevel = Levels(3, 1500, l => l.Source);
    Check(toneLevel.Active && Math.Abs(toneLevel.PeakDb - -20f) < 3, $"one application's audio captured at the expected level (peak {toneLevel.PeakDb:0.0} dBFS, expected -20)");
    var last = toneLevel.Last;
    Check(last is not null && last.CaptureLatencyMs is > 0 and < 250, $"audio age at capture reported ({last?.CaptureLatencyMs:0.0} ms; video {last?.VideoLatencyMs:0.0} ms)");
    Check(last is not null && last.Mix.PeakDb > -30, $"mix carries the source ({last?.Mix.PeakDb:0.0} dBFS)");

    Write(new UpdateCaptureOptions(new CaptureOptions(false, null, 30, appAudio with { Volume = 0.5f })));
    Levels(3, 400, l => l.Mix); // drain levels measured before the change
    var half = Levels(3, 1000, l => l.Source);
    Check(Math.Abs(half.PeakDb - -26f) < 3, $"volume 50% applied live (peak {half.PeakDb:0.0} dBFS, expected -26)");

    Write(new UpdateCaptureOptions(new CaptureOptions(false, null, 30, appAudio with { Muted = true })));
    Levels(3, 400, l => l.Mix); // drain levels measured before the change
    var muted = Levels(3, 1000, l => l.Source);
    Check(muted.PeakDb < -90, $"mute applied live (peak {muted.PeakDb:0.0} dBFS)");

    // Desktop = everything except the companion's parent tree (FFXIV in game; the probe here).
    var desktopAudio = appAudio with { Mode = Cinema.Shared.Audio.AudioCaptureMode.Desktop, ProcessId = 0 };
    player.Pause();
    Write(new UpdateCaptureOptions(new CaptureOptions(false, null, 30, desktopAudio)));
    Thread.Sleep(600);
    var baseline = Levels(3, 1000, l => l.Source);
    player.Play();
    Levels(3, 400, l => l.Mix); // drain levels measured before the change
    var withTone = Levels(3, 1500, l => l.Source);
    if (baseline.PeakDb < -60)
        Check(withTone.PeakDb < -60, $"desktop audio excludes the parent process tree (tone not heard: {withTone.PeakDb:0.0} dBFS)");
    else
        Console.WriteLine($"SKIP desktop exclusion check: other audio is playing (baseline {baseline.PeakDb:0.0} dBFS, with tone {withTone.PeakDb:0.0} dBFS)");
    Check(withTone.Active, "desktop audio stream is flowing");

    if (audioList?.Mics.Count > 0)
    {
        Write(new UpdateCaptureOptions(new CaptureOptions(false, null, 30, desktopAudio with { MicEnabled = true })));
        var mic = Levels(3, 1500, l => l.Mic);
        Check(mic.Active, $"microphone (default device) delivers audio (peak {mic.PeakDb:0.0} dBFS)");
        Write(new UpdateCaptureOptions(new CaptureOptions(false, null, 30, desktopAudio with { MicEnabled = false })));
        Levels(3, 400, l => l.Mix); // drain levels measured before the change
        var micOff = Levels(3, 800, l => l.Mic);
        Check(!micOff.Active, "microphone turned off live");
    }
    else Console.WriteLine("SKIP microphone check: no recording device");

    var counters = Levels(3, 700, l => l.Mix).Last;
    Console.WriteLine($"  audio counters (last 66 ms): underruns {counters?.Underruns}, resyncs {counters?.Resyncs}, clipped {counters?.ClippedSamples}");
    player.Stop();
    Write(new StopCapture());
    Check(ReadUntil(m => m is CaptureStopped { SessionId: 3 }, 4000) is not null, "audio capture stop acknowledged");
    Check(ReadUntil(m => m is AudioLevels { SessionId: 3 }, 600) is null, "no audio levels after stop");

    // ---- Window capture + automatic stop when the window closes ----
    using var notepad = Process.Start(new ProcessStartInfo("mspaint.exe") { UseShellExecute = true });
    CaptureSourceInfo? target = null;
    for (var i = 0; i < 20 && target is null; i++)
    {
        Thread.Sleep(500);
        Write(new ListSources());
        var l = (SourceList)ReadUntil(m => m is SourceList)!;
        target = l.Sources.FirstOrDefault(s => s.Kind == CaptureSourceKind.Window && string.Equals(s.ProcessName, "mspaint", StringComparison.OrdinalIgnoreCase));
    }
    Check(target is not null, "test window (Paint) enumerated");
    if (target is not null)
    {
        Write(new StartCapture(2, target.Id, CaptureOptions.Default));
        var ws = ReadUntil(m => m is CaptureSurface or CaptureStopped) as CaptureSurface;
        Check(ws is not null, $"window capture surface ({ws?.Width}×{ws?.Height})");
        if (ws is not null) Check(Consume(ws, TimeSpan.FromSeconds(1), Path.Combine(outDir, "cinema-probe-window.bmp")).Frames > 0, "window frames flow");
        if (ws is not null)
        {
            // A window that is not changing produces no new frames. Changing the region (Apply in the editor)
            // and lifting it (opening the editor) must still show up at once, without waiting for the app to redraw.
            Thread.Sleep(1500);
            Write(new UpdateCaptureOptions(new CaptureOptions(false, new CaptureRegion(50, 50, 320, 200), 30)));
            var cropped = ReadUntil(m => m is CaptureSurface cs && cs.Generation > ws.Generation, 3000) as CaptureSurface;
            Check(cropped is { Width: 320, Height: 200 }, "static window: applying a region re-delivers the picture cropped at once");
            if (cropped is not null) Check(Consume(cropped, TimeSpan.FromSeconds(1), null).Frames > 0, "static window: cropped frame is readable");
            Write(new UpdateCaptureOptions(CaptureOptions.Default));
            var full = ReadUntil(m => m is CaptureSurface cs && cs.Generation > (cropped?.Generation ?? ws.Generation), 3000) as CaptureSurface;
            Check(full is not null && full.Width == ws.Width && full.Height == ws.Height, "static window: lifting the region shows the full window at once");
            if (full is not null) Check(Consume(full, TimeSpan.FromSeconds(1), null).Frames > 0, "static window: full frame is readable");
        }
        foreach (var p in Process.GetProcessesByName("mspaint")) { try { p.CloseMainWindow(); } catch { } }
        Thread.Sleep(500);
        foreach (var p in Process.GetProcessesByName("mspaint")) { try { if (!p.HasExited) p.Kill(); } catch { } }
        var closed = ReadUntil(m => m is CaptureStopped, 5000) as CaptureStopped;
        Check(closed?.Reason == StopReason.SourceClosed, $"closing the window stops capture automatically ({closed?.Reason})");
    }

    // ---- Live (Phase 4): broadcast and watch through a local LiveKit dev server ----
    // Only with a third argument (the server URL, e.g. ws://127.0.0.1:7880 from `livekit-server --dev`).
    // The same companion broadcasts and watches, so this checks the whole loop on one PC.
    if (args.Length > 2)
    {
        var liveUrl = args[2];
        // Optional 4th argument: seconds to watch (default 4). Longer runs log the 5-second encoder/decoder stats.
        var watchSeconds = args.Length > 3 && int.TryParse(args[3], out var ws) ? Math.Clamp(ws, 4, 600) : 4;
        const string room = "probe-room";
        var now = DateTimeOffset.UtcNow;
        // Keys: the dev server's unless CINEMA_PROBE_KEYS names a LiveKit keys file ("key: secret", M3 hosting).
        var (apiKey, apiSecret) = ("devkey", "secret");
        var keysFile = Environment.GetEnvironmentVariable("CINEMA_PROBE_KEYS");
        if (!string.IsNullOrEmpty(keysFile))
        {
            var line = File.ReadLines(keysFile).First(l => l.Contains(':'));
            (apiKey, apiSecret) = (line[..line.IndexOf(':')].Trim(), line[(line.IndexOf(':') + 1)..].Trim());
        }
        var pubToken = Cinema.Shared.Live.DevToken.Mint(apiKey, apiSecret, room, "probe-broadcaster", "Probe broadcaster", true, false, now, null, roomAdmin: true); // A167
        var subToken = Cinema.Shared.Live.DevToken.Mint(apiKey, apiSecret, room, "probe-viewer", "Probe viewer", false, true, now);
        // Optional 5th argument: the public address for invites (e.g. wss://name.duckdns.org). The viewer then
        // joins exactly as a guest does: through an invite code, parsed, over that address.
        var watchUrl = liveUrl;
        var viewerName = "Probe viewer";
        if (args.Length > 4)
        {
            var code = Cinema.Shared.Live.InviteCode.Create(apiKey, apiSecret, args[4], room, "Probe guest", TimeSpan.FromHours(1), now);
            var parsed = Cinema.Shared.Live.InviteCode.TryParse(code, now, out var invite, out var inviteProblem);
            Check(parsed && invite!.ServerUrl == args[4] && invite.Room == room, $"invite code made and read back ({code.Length} chars{(parsed ? "" : ": " + inviteProblem)})");
            if (parsed) (watchUrl, subToken, viewerName) = (invite!.ServerUrl, invite.Token, invite.GuestName);

            // A81: a room code through this server's /cinema/join (Caddy → companion), as a joiner asks.
            var password = Cinema.Shared.Live.RoomCode.NewPassword();
            Write(new RoomCodeOpen(room, password, apiKey, apiSecret));
            Check(ReadUntil(m => m is RoomCodeStatus { Open: true }, 5000) is not null, "room codes open on the companion");
            Cinema.Shared.Live.RoomCode.TryParse(Cinema.Shared.Live.RoomCode.Create(args[4], room, password), out var roomInfo, out _);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var reply = http.PostAsync(Cinema.Shared.Live.RoomCode.JoinUri(roomInfo!.ServerUrl),
                System.Net.Http.Json.JsonContent.Create(new Cinema.Shared.Live.RoomJoinRequest(room, password, "Probe room friend"))).GetAwaiter().GetResult();
            var roomPass = reply.IsSuccessStatusCode
                ? System.Text.Json.JsonSerializer.Deserialize<Cinema.Shared.Live.RoomJoinReply>(reply.Content.ReadAsStringAsync().GetAwaiter().GetResult())?.Token : null;
            Check(Cinema.Shared.Live.DevToken.LooksLikeToken(roomPass), $"a room code gets a pass through the server's {Cinema.Shared.Live.RoomCode.JoinPath} ({(int)reply.StatusCode})");
            Write(new RoomCodeClose());
            ReadUntil(m => m is RoomCodeStatus { Open: false }, 5000);
        }
        var video = new Cinema.Shared.Live.LiveVideoSettings(1280, 720, 30, 2500);

        // Refused without a matching capture session.
        Write(new StartLive(1, 99, liveUrl, pubToken, video, null, false));
        Check(ReadUntil(m => m is LiveStatus { LiveId: 1, State: Cinema.Shared.Live.LiveState.Failed }, 4000) is not null, "going live without that capture running is refused");

        player.Play(); // the tone again, so there is sound to send
        Write(new StartCapture(5, primary.Id, new CaptureOptions(false, null, 30, appAudio)));
        Check(ReadUntil(m => m is CaptureSurface { SessionId: 5 }, 5000) is not null, "capture for the broadcast started");
        var goLive = Stopwatch.StartNew();
        Write(new StartLive(2, 5, liveUrl, pubToken, video, null, true));
        var live = ReadUntil(m => m is LiveStatus { LiveId: 2, State: Cinema.Shared.Live.LiveState.Live or Cinema.Shared.Live.LiveState.Failed }, 20000) as LiveStatus;
        Check(live?.State == Cinema.Shared.Live.LiveState.Live, $"broadcast live in {goLive.ElapsedMilliseconds} ms ({live?.Detail ?? "no detail"})");

        Write(new StartWatch(1, watchUrl, subToken, 1f, true)); // muted: the probe doesn't need to hear itself
        var watchSurface = ReadUntil(m => m is WatchSurface { WatchId: 1 }, 15000) as WatchSurface;
        Check(watchSurface is not null, $"watching announced a surface ({watchSurface?.Width}×{watchSurface?.Height})");
        Check(watchSurface is { Width: <= 1280, Height: <= 720 }, "watched picture fits the 720p limit");
        if (watchSurface is not null)
        {
            var asCapture = new CaptureSurface(0, "watch", watchSurface.SharedTextureName, watchSurface.Width, watchSurface.Height, watchSurface.Generation);
            var (wf, wfps, wNonBlack) = Consume(asCapture, TimeSpan.FromSeconds(watchSeconds), Path.Combine(outDir, "cinema-probe-watch.bmp"));
            Check(wf > 5 * watchSeconds, $"watched frames flow ({wf} in {watchSeconds} s, {wfps:0.0} FPS)");
            Check(wNonBlack, "watched picture is not blank");
            Check(lastDistinct >= 32, $"watched picture has detail, not one colour ({lastDistinct} distinct colours in 2000 samples)");

            // Latency: a change on screen, timed until the viewer's picture shows it.
            if (FlashWindow.Show())
            {
                var lat = MeasureLatency(watchSurface, primary.Width, 10);
                FlashWindow.Close();
                var seen = lat.Where(double.IsFinite).OrderBy(x => x).ToList();
                var median = seen.Count > 0 ? seen[seen.Count / 2] : double.NaN;
                Console.WriteLine($"  latency per switch (ms): {string.Join(", ", lat.Select(x => double.IsFinite(x) ? x.ToString("0") : "missed"))}");
                Check(seen.Count == lat.Count, $"every screen change reached the viewer ({seen.Count}/{lat.Count})");
                Check(median < 1000, $"screen-to-viewer latency median {median:0} ms, max {(seen.Count > 0 ? seen[^1] : double.NaN):0} ms (local server)");
            }
            else Check(false, "latency test window opened");
        }
        var watchStatus = ReadUntil(m => m is WatchStatus { WatchId: 1, Broadcaster: not null, HasAudio: true }, 4000) as WatchStatus;
        Check(watchStatus is not null, $"watch status names the broadcaster and has sound ({watchStatus?.Broadcaster}, {watchStatus?.Fps:0.0} FPS)");
        var liveStatus = ReadUntil(m => m is LiveStatus { LiveId: 2, Viewers: >= 1, SentFps: > 0 }, 4000) as LiveStatus;
        Check(liveStatus is not null, $"broadcast reports the viewer and frames sent ({liveStatus?.Viewers} viewer(s), {liveStatus?.SentFps:0.0} FPS, {liveStatus?.Width}×{liveStatus?.Height})");
        Check(liveStatus?.Encoder is { Length: > 0 }, $"broadcast names its encoder ({liveStatus?.Encoder})");
        Check(liveStatus?.ViewerNames?.Contains(viewerName) == true, $"broadcast lists who is watching ({string.Join(", ", liveStatus?.ViewerNames ?? [])})");
        var watchNames = ReadUntil(m => m is WatchStatus { ViewerNames.Count: > 0 }, 4000) as WatchStatus;
        Check(watchNames?.ViewerNames?.Contains(viewerName) == true, $"the viewer sees who is in the room ({string.Join(", ", watchNames?.ViewerNames ?? [])})");

        // A114: a video broadcast's sound: the encoder targets the cap (BroadcastAudio) and DTX is not negotiated
        // (the server adds usedtx=1 to the Opus settings when it is on). From the companion's 5-second audio line.
        {
            string? audioLine = null;
            var lineUntil = Environment.TickCount64 + 12_000;
            while (audioLine is null && Environment.TickCount64 < lineUntil)
            {
                ReadUntil(_ => false, 500);
                audioLine = companionLines.LastOrDefault(l => l.Contains("Live 2 audio:") && !l.Contains("encoder target 0 kbps"));
            }
            var cap = Cinema.Shared.Audio.BroadcastAudio.VideoBitrateKbps;
            Check(audioLine is not null && audioLine.Contains($"encoder target {cap} kbps") && audioLine.Contains("audio/opus") && !audioLine.Contains("usedtx=1"),
                $"video broadcast sound is capped at {cap} kbps with DTX off ({audioLine?[(audioLine.IndexOf("audio:") + 7)..] ?? "no audio line"})");
        }

        // A103: /cinema/status on the companion's join port: live with the viewer count while broadcasting.
        var statusPassword = Cinema.Shared.Live.RoomCode.NewPassword();
        Write(new RoomCodeOpen(room, statusPassword, apiKey, apiSecret));
        ReadUntil(m => m is RoomCodeStatus { Open: true }, 5000);
        var statusUri = new Uri($"http://127.0.0.1:{Cinema.Shared.Hosting.HostPlan.RoomJoinPort}{Cinema.Shared.Live.RoomCode.StatusPath}");
        using var statusHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        (int Code, string Body) AskStatus(string pw)
        {
            using var r = statusHttp.PostAsync(statusUri, System.Net.Http.Json.JsonContent.Create(new Cinema.Shared.Live.RoomStatusRequest(room, pw))).GetAwaiter().GetResult();
            return ((int)r.StatusCode, r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        }
        var liveAnswer = AskStatus(statusPassword);
        Check(liveAnswer.Code == 200 && liveAnswer.Body.StartsWith("{\"live\":true,\"viewers\":", StringComparison.Ordinal) && !liveAnswer.Body.Contains("viewers\":0"),
            $"status says live with the viewer while broadcasting ({liveAnswer.Code} {liveAnswer.Body})");
        var wrongAnswer = AskStatus(Cinema.Shared.Live.RoomCode.NewPassword());
        Check(wrongAnswer is (403, "{}"), $"status with a wrong password is 403 with no detail ({wrongAnswer.Code} {wrongAnswer.Body})");

        // A broadcast crop republishes at the crop's size; the viewer gets a new surface.
        Write(new UpdateLive(2, new CaptureRegion(0, 0, 640, 360)));
        var resized = ReadUntil(m => m is WatchSurface { WatchId: 1, Width: 640, Height: 360 }, 10000) as WatchSurface;
        Check(resized is not null, "broadcast crop reaches the viewer as a 640×360 picture");

        // Stopping the capture ends the broadcast; the viewer is told it's waiting again.
        Write(new StopCapture());
        Check(ReadUntil(m => m is CaptureStopped { SessionId: 5 }, 8000) is not null, "capture stop acknowledged while live");
        var ended = ReadUntil(m => m is WatchStatus { WatchId: 1, Broadcaster: null }, 10000) as WatchStatus;
        Check(ended is not null, $"viewer sees the broadcast end ({ended?.Detail})");
        var offAnswer = AskStatus(statusPassword);
        Check(offAnswer is (200, "{\"live\":false,\"viewers\":0}"), $"status says not live after the broadcast ends ({offAnswer.Code} {offAnswer.Body})");
        Write(new RoomCodeClose());
        ReadUntil(m => m is RoomCodeStatus { Open: false }, 5000);

        // A61: the broadcaster goes live again in the same room, same identity and the same picture size
        // (the saved crop), while the viewer stays. The viewer must pick the new broadcast up by itself.
        // The crop is the main monitor's top-left 640×360, whatever is on screen there; the probe's own grey window
        // sits inside it, so a black picture means the pipeline lost it, not that the desktop was black there.
        var greyShown = FlashWindow.Show();
        if (greyShown) FlashWindow.Paint(128);
        Write(new StartCapture(7, primary.Id, new CaptureOptions(false, null, 30, appAudio)));
        Check(ReadUntil(m => m is CaptureSurface { SessionId: 7 }, 5000) is not null, "capture for the second broadcast started");
        Write(new StartLive(4, 7, liveUrl, pubToken, video, new CaptureRegion(0, 0, 640, 360), true));
        var again = ReadUntil(m => m is LiveStatus { LiveId: 4, State: Cinema.Shared.Live.LiveState.Live or Cinema.Shared.Live.LiveState.Failed }, 20000) as LiveStatus;
        Check(again?.State == Cinema.Shared.Live.LiveState.Live, $"second broadcast live in the same room ({again?.Detail ?? "no detail"})");
        var back = ReadUntil(m => m is WatchStatus { WatchId: 1, Broadcaster: not null }, 15000) as WatchStatus;
        Check(back is not null, $"viewer sees the broadcaster again ({back?.Broadcaster})");
        var current = ReadUntil(m => m is WatchSurface { WatchId: 1 }, 3000) as WatchSurface ?? resized;
        if (current is not null)
        {
            var (af, afps, aNonBlack) = Consume(new CaptureSurface(0, "watch", current.SharedTextureName, current.Width, current.Height, current.Generation),
                TimeSpan.FromSeconds(3), Path.Combine(outDir, "cinema-probe-watch-again.bmp"));
            Check(af > 15 && aNonBlack, $"second broadcast's picture reaches the same viewer ({af} frames in 3 s, {afps:0.0} FPS, {current.Width}×{current.Height}, generation {current.Generation}{(greyShown ? ", probe window in the crop" : ", probe window NOT shown")})");
        }
        else Check(false, "second broadcast's picture reaches the same viewer (no surface)");
        if (greyShown) FlashWindow.Close();
        Write(new StopCapture());
        Check(ReadUntil(m => m is CaptureStopped { SessionId: 7 }, 8000) is not null, "second broadcast's capture stopped");
        Write(new StopWatch(1));
        Check(ReadUntil(m => m is WatchStatus { WatchId: 1, State: Cinema.Shared.Live.LiveState.Off }, 6000) is not null, "watch stop acknowledged");

        // The same with the hardware encoder switched off: the software path (LiveKit encodes) still works.
        Write(new StartCapture(6, primary.Id, new CaptureOptions(false, null, 30, null)));
        Check(ReadUntil(m => m is CaptureSurface { SessionId: 6 }, 5000) is not null, "capture for the software broadcast started");
        Write(new StartLive(3, 6, liveUrl, pubToken, video with { HardwareEncoder = false }, null, false));
        var soft = ReadUntil(m => m is LiveStatus { LiveId: 3, State: Cinema.Shared.Live.LiveState.Live or Cinema.Shared.Live.LiveState.Failed }, 20000) as LiveStatus;
        Check(soft?.State == Cinema.Shared.Live.LiveState.Live, $"software broadcast live ({soft?.Detail ?? "no detail"})");
        Write(new StartWatch(2, watchUrl, subToken, 1f, true));
        var softSurface = ReadUntil(m => m is WatchSurface { WatchId: 2 }, 15000) as WatchSurface;
        if (softSurface is not null)
        {
            var (sf, sfps, sNonBlack) = Consume(new CaptureSurface(0, "watch", softSurface.SharedTextureName, softSurface.Width, softSurface.Height, softSurface.Generation),
                TimeSpan.FromSeconds(3), Path.Combine(outDir, "cinema-probe-watch-software.bmp"));
            Check(sf > 15 && sNonBlack, $"software-encoded picture reaches the viewer ({sf} frames in 3 s, {sfps:0.0} FPS)");
            if (FlashWindow.Show())
            {
                var slat = MeasureLatency(softSurface, primary.Width, 6);
                FlashWindow.Close();
                var sseen = slat.Where(double.IsFinite).OrderBy(x => x).ToList();
                Console.WriteLine($"  software latency per switch (ms): {string.Join(", ", slat.Select(x => double.IsFinite(x) ? x.ToString("0") : "missed"))}"
                    + (sseen.Count > 0 ? $"; median {sseen[sseen.Count / 2]:0} ms" : ""));
            }
        }
        else Check(false, "software-encoded picture reaches the viewer (no surface)");

        // A70: a game that refuses shared textures asks for shared memory; pictures then come through it.
        Write(new UseFrameMemory(2));
        var memSurface = ReadUntil(m => m is WatchSurface { WatchId: 2, MemoryName: not null }, 5000) as WatchSurface;
        Check(memSurface is not null, $"viewer switches to shared memory on request ({memSurface?.Width}×{memSurface?.Height})");
        if (memSurface is not null) CheckMemoryPictures(memSurface.MemoryName!, memSurface.Width, memSurface.Height, "pictures arrive through shared memory");
        var softStatus = ReadUntil(m => m is LiveStatus { LiveId: 3, SentFps: > 0 }, 4000) as LiveStatus;
        Check(softStatus?.Encoder?.StartsWith("software") == true, $"switched-off hardware encoder means software ({softStatus?.Encoder})");

        // A167: the host bans the viewer: they are out, are told why, and can't come back with the same pass.
        var viewerAt = softStatus?.ViewerNames?.ToList().IndexOf(viewerName) ?? -1;
        var viewerId = viewerAt >= 0 && softStatus?.ViewerIds?.Count > viewerAt ? softStatus.ViewerIds[viewerAt] : "";
        Check(viewerId.Length > 0, "the host gets an id for the viewer");
        Write(new RoomBans(Cinema.Shared.Live.GuestBans.NewSalt(), []));
        Write(new RemoveGuest(3, viewerId.Length > 0 ? viewerId : "nobody", viewerName, true));
        IpcMessage? banned = null, told = null;
        ReadUntil(m => { if (m is GuestRemoved) banned = m; if (m is WatchStatus { WatchId: 2, State: Cinema.Shared.Live.LiveState.Failed }) told = m; return banned is not null && told is not null; }, 8000);
        Check(banned is GuestRemoved { Ban: true, Problem: null, BanKeys.Count: > 0 }, $"ban confirmed to the host ({(banned as GuestRemoved)?.Problem ?? "no problem"})");
        Check((told as WatchStatus)?.Detail == Cinema.Shared.Live.LiveText.RemovedByHost, $"the viewer is told that the host removed them ({(told as WatchStatus)?.Detail})");
        Write(new StartWatch(20, watchUrl, subToken, 1f, true));
        Check(ReadUntil(m => m is WatchStatus { WatchId: 20, State: Cinema.Shared.Live.LiveState.Failed }, 20000) is not null, "a banned viewer with the old pass is taken out again");
        Write(new StopWatch(20));
        ReadUntil(m => m is WatchStatus { WatchId: 20, State: Cinema.Shared.Live.LiveState.Off }, 6000);
        Write(new RoomBans(Cinema.Shared.Live.GuestBans.NewSalt(), [])); // unban for the parts that follow
        Write(new StopCapture());
        Check(ReadUntil(m => m is CaptureStopped { SessionId: 6 }, 8000) is not null, "software broadcast stopped");

        // ---- A110/A111: audio-only sessions (Radio), through the same companion messages the plugin sends ----
        {
            Write(new StartAudioOnly(20, appAudio));
            Check(ReadUntil(m => m is AudioOnlyStarted { SessionId: 20 } or AudioOnlyStopped, 5000) is AudioOnlyStarted, "audio-only session started (no screen capture)");
            var radioLevel = Levels(20, 1500, l => l.Source);
            Check(radioLevel.Active && Math.Abs(radioLevel.PeakDb - -20f) < 3, $"audio-only session has meters at the tone's level (peak {radioLevel.PeakDb:0.0} dBFS, expected -20)");

            Write(new StartLive(10, 20, liveUrl, pubToken, video, null, true, LiveMode.AudioOnly, 96)); // Standard, RED on (A121)
            var radioLive = ReadUntil(m => m is LiveStatus { LiveId: 10, State: Cinema.Shared.Live.LiveState.Live or Cinema.Shared.Live.LiveState.Failed }, 20000) as LiveStatus;
            Check(radioLive?.State == Cinema.Shared.Live.LiveState.Live, $"audio-only broadcast live ({radioLive?.Detail ?? "no detail"}, {radioLive?.Encoder})");
            Check(radioLive is { Width: 0, Height: 0, Encoder: "audio only" }, "audio-only broadcast has no picture and no encoder");

            Write(new StartWatch(3, watchUrl, subToken, 1f, true));
            var radioWatch = ReadUntil(m => m is WatchStatus { WatchId: 3, Broadcaster: not null, HasAudio: true }, 15000) as WatchStatus;
            Check(radioWatch is { HasVideo: false }, $"probe listener receives sound and no picture (broadcaster {radioWatch?.Broadcaster}, picture {radioWatch?.HasVideo})");
            Check(ReadUntil(m => m is WatchSurface { WatchId: 3 }, 3000) is null, "no picture surface is announced to the listener");
            var radioRate = ReadUntil(m => m is LiveStatus { LiveId: 10, AudioKbps: > 0 }, 12000) as LiveStatus;
            var listenRate = ReadUntil(m => m is WatchStatus { WatchId: 3, AudioKbps: > 0 }, 12000) as WatchStatus;
            Check(radioRate is not null && listenRate is not null,
                $"audio rates reported (sent {radioRate?.AudioKbps} kbps, received {listenRate?.AudioKbps} kbps, {listenRate?.AudioConcealedPercent:0.0}% concealed, {radioRate?.Viewers} listening)");

            // The emergency hotkey ends the audio-only session and its broadcast.
            // The companion ends the broadcast first, then reports the session stopped: watch for both in one pass.
            EmergencyKeys.Press();
            AudioOnlyStopped? radioStop = null;
            var radioLiveOff = false;
            ReadUntil(m =>
            {
                if (m is LiveStatus { LiveId: 10, State: Cinema.Shared.Live.LiveState.Off }) radioLiveOff = true;
                if (m is AudioOnlyStopped { SessionId: 20 } s) radioStop = s;
                return radioStop is not null && radioLiveOff;
            }, 8000);
            Check(radioStop?.Reason == StopReason.EmergencyStop, $"emergency hotkey ends the audio-only session ({radioStop?.Reason})");
            Check(radioLiveOff, "emergency hotkey ends the audio-only broadcast");

            // One at a time: a screen capture ends audio only, and audio only ends a screen capture.
            Write(new StartAudioOnly(21, appAudio));
            Check(ReadUntil(m => m is AudioOnlyStarted { SessionId: 21 }, 5000) is not null, "second audio-only session started");
            // A121: "Save upload" sends it without the redundant copy: about half the rate for the same tone.
            Write(new StartLive(11, 21, liveUrl, pubToken, video, null, true, LiveMode.AudioOnly, 96, AudioRed: false));
            ReadUntil(m => m is LiveStatus { LiveId: 11, State: Cinema.Shared.Live.LiveState.Live or Cinema.Shared.Live.LiveState.Failed }, 20000);
            Check(ReadUntil(m => m is WatchStatus { WatchId: 3, HasAudio: true, Broadcaster: not null }, 15000) is not null, "the listener hears the broadcast without RED");
            var singleRate = ReadUntil(m => m is LiveStatus { LiveId: 11, AudioKbps: > 0 }, 12000) as LiveStatus;
            var redRatio = singleRate is null || radioRate is null ? 0 : radioRate.AudioKbps / (double)singleRate.AudioKbps;
            Check(redRatio is > 1.6 and < 2.4, $"RED on sends about twice the sound of RED off ({radioRate?.AudioKbps} and {singleRate?.AudioKbps} kbps)");
            Write(new StopLive(11));
            ReadUntil(m => m is LiveStatus { LiveId: 11, State: Cinema.Shared.Live.LiveState.Off }, 8000);
            Write(new StartCapture(22, primary.Id, new CaptureOptions(false, null, 30)));
            Check(ReadUntil(m => m is AudioOnlyStopped { SessionId: 21 }, 6000) is not null, "a screen capture started during audio only stops it");
            Check(ReadUntil(m => m is CaptureSurface { SessionId: 22 }, 5000) is not null, "the screen capture runs after that");
            Write(new StartAudioOnly(23, appAudio));
            Check(ReadUntil(m => m is CaptureStopped { SessionId: 22 }, 6000) is not null, "audio only started during a screen capture stops it");
            Check(ReadUntil(m => m is AudioOnlyStarted { SessionId: 23 }, 5000) is not null, "the audio-only session runs after that");
            Write(new StopAudioOnly(21)); // late stop from an old session
            Check(ReadUntil(m => m is AudioOnlyStopped { SessionId: not 21 }, 1500) is null, "a stop for an old audio-only session does not end the running one");
            Write(new StopAudioOnly(23));
            Check(ReadUntil(m => m is AudioOnlyStopped { SessionId: 23, Reason: StopReason.UserRequested }, 5000) is not null, "audio-only stop acknowledged");
            Write(new StopWatch(3));
            ReadUntil(m => m is WatchStatus { WatchId: 3, State: Cinema.Shared.Live.LiveState.Off }, 6000);
        }
        player.Stop();

        // A108: Radio's audio-only path: is music sent through the server untouched, and in stereo?
        RadioAnalysis.Run(liveUrl, apiKey, apiSecret, Check);
    }
    else Console.WriteLine("SKIP live checks: pass a LiveKit server URL as the third argument");

    // ---- A71: the local preview through shared memory (last: the companion keeps this mode for later captures) ----
    {
        Write(new StartCapture(8, primary.Id, new CaptureOptions(false, null, 30)));
        var gpu = ReadUntil(m => m is CaptureSurface { SessionId: 8 } or CaptureStopped, 5000) as CaptureSurface;
        Check(gpu is { MemoryName: null }, "preview starts on a shared texture");
        Write(new UseCaptureFrameMemory(8));
        var memSurf = ReadUntil(m => m is CaptureSurface { SessionId: 8, MemoryName: not null }, 5000) as CaptureSurface;
        Check(memSurf is not null, $"preview switches to shared memory on request ({memSurf?.Width}×{memSurf?.Height})");
        if (memSurf is not null) CheckMemoryPictures(memSurf.MemoryName!, memSurf.Width, memSurf.Height, "preview pictures arrive through shared memory");
        Write(new StopCapture());
        ReadUntil(m => m is CaptureStopped { SessionId: 8 }, 3000);

        Write(new StartCapture(9, primary.Id, new CaptureOptions(false, null, 30)));
        var next = ReadUntil(m => m is CaptureSurface { SessionId: 9 } or CaptureStopped, 5000) as CaptureSurface;
        Check(next?.MemoryName is not null, "the next capture starts in shared memory by itself");
        Write(new StopCapture());
        ReadUntil(m => m is CaptureStopped { SessionId: 9 }, 3000);
    }

    MotionWindow.Close();

    // ---- Shutdown releases the process ----
    Console.WriteLine($"  Shutdown sent at {DateTime.UtcNow:HH:mm:ss.fff}");
    Write(new Shutdown());
    var exitWatch = Stopwatch.StartNew(); var exited = proc.WaitForExit(20000); Console.WriteLine($"  process gone at {DateTime.UtcNow:HH:mm:ss.fff}");
    Check(exited && exitWatch.ElapsedMilliseconds < 5000, $"companion exits on Shutdown ({(exited ? exitWatch.ElapsedMilliseconds + " ms" : "not within 20 s")})");
    Console.WriteLine(failures.Count == 0 ? "ALL CHECKS PASSED" : $"{failures.Count} CHECK(S) FAILED");
    ctx->Release(); device->Release();
    return failures.Count == 0 ? 0 : 1;

    // ---- helpers ----
    // A129: the companion finds a media session of the probe's own as "the captured app", and its buttons work.
    // Only ever presses the probe's own session: whatever else is playing on this PC is left alone.
    void MediaButtons()
    {
        ProbeMediaSession own;
        try { own = new ProbeMediaSession("Probe\u202e song", "Probe artist"); }
        catch (Exception ex) { Console.WriteLine($"SKIP media buttons: Windows could not play the probe's silent track ({ex.GetType().Name}: {ex.Message})"); return; }
        using (own)
        {
            var playingBy = DateTime.UtcNow.AddSeconds(5);
            while (!own.IsPlaying && DateTime.UtcNow < playingBy) Thread.Sleep(50);
            if (!own.IsPlaying) { Console.WriteLine("SKIP media buttons: the probe's silent track did not start (Windows media features missing?)"); return; }
            Write(new WatchPlayer(true, null));
            Write(new StartCapture(31, primary.Id, new CaptureOptions(false, null, 30, new Cinema.Shared.Audio.AudioOptions(Cinema.Shared.Audio.AudioCaptureMode.Application, probePid, 1f, false, false, null, 1f, false))));
            var found = ReadUntil(m => m is PlayerStatus { Captured: true, State: PlayerPlayState.Playing, Title: not null }, 8000) as PlayerStatus;
            Check(found is { Title: "Probe song", Artist: "Probe artist", CanPause: true, CanNext: true, CanPrevious: false }, $"the captured app's media session is found ({found?.AppName}, next {found?.CanNext}, previous {found?.CanPrevious})");
            if (found is not null)
            {
                Write(new PlayerCommand(1, PlayerButton.Pause, found.AppId));
                Check(ReadUntil(m => m is PlayerStatus { Captured: true, State: PlayerPlayState.Paused }, 5000) is not null && !own.IsPlaying, "Pause pauses it, and the new state is reported");
                Write(new PlayerCommand(2, PlayerButton.PlayPause, found.AppId));
                Check(ReadUntil(m => m is PlayerStatus { Captured: true, State: PlayerPlayState.Playing }, 5000) is not null, "Play/Pause plays it again");
                Write(new PlayerCommand(3, PlayerButton.Next, found.AppId));
                Check(ReadUntil(m => m is PlayerCommandResult { CommandId: 3 }, 5000) is PlayerCommandResult { Ok: true }, "Next is taken");
                Thread.Sleep(300);
                Check(own.NextPresses == 1, $"and pressed once ({own.NextPresses})");
                Write(new PlayerCommand(4, PlayerButton.Previous, found.AppId));
                Check(ReadUntil(m => m is PlayerCommandResult { CommandId: 4 }, 5000) is PlayerCommandResult { Ok: false, Detail: PlayerController.NoControls }, "Previous, which it doesn't have, is refused with a reason");
            }
            Write(new WatchPlayer(false, null));
            Write(new StopCapture());
            ReadUntil(m => m is CaptureStopped { SessionId: 31 }, 5000);
        }
        Check(ReadUntil(m => m is PlayerStatus, 1500) is null, "no media reports after the window is closed");
    }

    // A128: a browser (Edge, with a throwaway profile) is listed before it plays anything, and choosing it then also
    // captures sound that starts later, from the helper process the browser starts for it.
    void BrowserSound()
    {
        var edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
        if (!File.Exists(edge)) { Console.WriteLine("SKIP browser sound: Edge is not installed"); return; }
        var dir = Directory.CreateTempSubdirectory("cinema-probe-edge");
        var page = Path.Combine(dir.FullName, "tone.html");
        File.WriteAllText(page, "<title>probe</title><script>setTimeout(()=>{const a=new AudioContext(),o=a.createOscillator(),g=a.createGain();g.gain.value=0.1;o.frequency.value=440;o.connect(g).connect(a.destination);o.start();},7000)</script>");
        var start = new ProcessStartInfo(edge) { UseShellExecute = false };
        foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(dir.FullName, "profile"), "--no-first-run", "--no-default-browser-check", "--disable-sync", "--autoplay-policy=no-user-gesture-required",
            "--disable-features=msEdgeStartupBoost", "--window-size=400,300", "--window-position=20,520", "--app=" + new Uri(page).AbsoluteUri })
            start.ArgumentList.Add(arg);
        using var browser = Process.Start(start)!;
        try
        {
            Thread.Sleep(3000);
            Write(new ListAudioSources());
            var before = (ReadUntil(m => m is AudioSourceList, 8000) as AudioSourceList)?.Apps.Where(a => a.ProcessId == browser.Id).ToList();
            Check(before is [{ ProcessName: "msedge", IsPlaying: false }], $"an open browser is listed before it plays anything ({before?.Count} entry)");
            Write(new StartCapture(30, primary.Id, new CaptureOptions(false, null, 30, new Cinema.Shared.Audio.AudioOptions(Cinema.Shared.Audio.AudioCaptureMode.Application, browser.Id, 1f, false, false, null, 1f, false))));
            var quiet = Levels(30, 1500, l => l.Source);
            Thread.Sleep(5000);
            Levels(30, 1500, l => l.Mix); // drain levels measured before the tone
            var heard = Levels(30, 1500, l => l.Source);
            Check(quiet.PeakDb < -60 && Math.Abs(heard.PeakDb - -20f) < 4, $"sound a browser starts later is captured (before {quiet.PeakDb:0.0}, after {heard.PeakDb:0.0} dBFS, expected about -20)");
            Write(new ListAudioSources());
            var after = (ReadUntil(m => m is AudioSourceList, 8000) as AudioSourceList)?.Apps.Where(a => a.ProcessId == browser.Id).ToList();
            Check(after is [{ IsPlaying: true }], "the browser shows as playing, under its main process");
            Write(new StopCapture());
            ReadUntil(m => m is CaptureStopped { SessionId: 30 }, 5000);
        }
        finally
        {
            try { browser.Kill(entireProcessTree: true); browser.WaitForExit(5000); } catch { }
            try { dir.Delete(true); } catch { }
        }
    }

    // A122 (the A118 bug): Sound only with "Host from this PC". The same controllers the plugin uses, with the
    // companion's real messages: start audio, press Go live, hosting starts by itself, the broadcast goes live and
    // stays live for a guest on the public address, and hosting stops by itself when the audio ends.
    void SoundOnlyHosting()
    {
        const string hostRoom = "Probe radio";
        var hostCtl = new Cinema.Shared.Hosting.HostController(Write);
        var liveCtl = new Cinema.Shared.Live.LiveController(Write);
        var audioCtl = new AudioOnlyController(Write, new MediaSessionIds());
        var auto = new Cinema.Shared.Hosting.HostAutoRun(hostCtl);
        audioCtl.OnConnected();
        liveCtl.OnConnected();
        string? hostFailure = null;
        // One "frame" of the plugin: hand messages over, end a broadcast whose media is gone, step the hosting run.
        Cinema.Shared.Hosting.HostAutoRun.Step Frame()
        {
            if (Read(20) is { } m && !liveCtl.Handle(m) && !hostCtl.Handle(m)) audioCtl.Handle(m);
            liveCtl.EndIfMediaGone(null, audioCtl.ActiveSessionId);
            var step = auto.Update(liveCtl.IsLive, null, audioCtl.ActiveSessionId, out var why);
            if (why is not null) hostFailure = why;
            return step;
        }
        bool Until(Func<bool> done, int ms)
        {
            var until = Environment.TickCount64 + ms;
            while (!done() && Environment.TickCount64 < until) Frame();
            return done();
        }

        using var hostPlayer = new NAudio.Wave.WasapiPlayerBuilder().WithSharedMode().Build();
        hostPlayer.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Frequency = 440, Gain = 0.1 }));
        hostPlayer.Play();
        audioCtl.SetOptions(new Cinema.Shared.Audio.AudioOptions(Cinema.Shared.Audio.AudioCaptureMode.Application, Environment.ProcessId, 1f, false, false, null, 1f, false));
        audioCtl.RequestStart(userConsented: true, micConsented: false, "the probe's tone");
        Check(Until(() => audioCtl.State == AudioOnlyState.Running, 8000), $"sound only: audio session runs ({audioCtl.State})");

        // Go live, as MainWindow.ConfirmGoLive and SendGoLive do.
        var sentLive = Cinema.Shared.Live.GoLiveResult.NotConnected;
        var (key, secret) = Cinema.Shared.Hosting.HostPlan.ParseKeys(File.ReadAllText(Path.Combine(Cinema.Shared.Hosting.HostPlan.DefaultDir, Cinema.Shared.Hosting.HostPlan.KeysFileName)))!.Value;
        void SendGoLive() => sentLive = liveCtl.RequestGoLive(true, audioCtl.ActiveSessionId, Cinema.Shared.Hosting.HostPlan.LocalUrl,
            Cinema.Shared.Live.DevToken.Mint(key, secret, hostRoom, "probe-host-pub", "Probe host", true, false, DateTimeOffset.UtcNow), hostRoom,
            new Cinema.Shared.Live.LiveVideoSettings(1280, 720, 30, 2500), null, true, LiveMode.AudioOnly,
            Cinema.Shared.Audio.RadioAudio.BitrateKbps(Cinema.Shared.Audio.RadioQuality.Standard));
        if (auto.Begin(LiveMode.AudioOnly, audioCtl.ActiveSessionId)) SendGoLive();
        var startUntil = Environment.TickCount64 + 120_000;
        while (sentLive != Cinema.Shared.Live.GoLiveResult.Sent && hostFailure is null && Environment.TickCount64 < startUntil)
            if (Frame() == Cinema.Shared.Hosting.HostAutoRun.Step.GoLiveNow) SendGoLive();
        Check(sentLive == Cinema.Shared.Live.GoLiveResult.Sent, $"sound only: hosting started by itself and Go live was sent ({hostFailure ?? sentLive.ToString()})");
        Check(Until(() => liveCtl.BroadcastState is Cinema.Shared.Live.LiveState.Live or Cinema.Shared.Live.LiveState.Failed, 20000)
            && liveCtl.BroadcastState == Cinema.Shared.Live.LiveState.Live, $"sound only: live through this PC ({liveCtl.BroadcastState}, {liveCtl.BroadcastStatus?.Detail ?? "no detail"})");

        if (liveCtl.IsLive && hostCtl.PublicUrl is { } url)
        {
            var guest = new LiveKit.Rtc.Room();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                guest.ConnectAsync(url, Cinema.Shared.Live.DevToken.Mint(key, secret, hostRoom, "probe-guest", "Probe guest", false, true, DateTimeOffset.UtcNow),
                    new LiveKit.Rtc.RoomOptions { AutoSubscribe = true }, cts.Token).GetAwaiter().GetResult();
                LiveKit.Rtc.RemoteAudioTrack? Heard() => guest.RemoteParticipants.Values.SelectMany(p => p.TrackPublications.Values).Select(p => p.Track).OfType<LiveKit.Rtc.RemoteAudioTrack>().FirstOrDefault();
                long Bytes() => Heard()?.GetStatsAsync(CancellationToken.None).GetAwaiter().GetResult().Sum(s => (long)(s.InboundRtp?.Inbound.BytesReceived ?? 0)) ?? 0;
                Check(Until(() => Heard() is not null, 10000), "sound only: a guest on the public address gets the sound");
                // Stays live: 25 s, looking every frame, with sound still arriving in the last 5.
                var dropped = 0;
                void Watch(int ms) { var until = Environment.TickCount64 + ms; while (Environment.TickCount64 < until) { Frame(); if (!liveCtl.IsLive || !hostCtl.IsRunning) dropped++; } }
                Watch(20000);
                var before = Bytes();
                Watch(5000);
                var after = Bytes();
                Check(dropped == 0 && after > before + 10_000, $"sound only: still live after 25 s, sound still arriving ({(after - before) * 8 / 5000.0:0} kbps in the last 5 s, not live in {dropped} frames)");
            }
            catch (Exception ex) { Check(false, $"sound only: guest check failed ({ex.GetType().Name}: {ex.Message})"); }
            finally { try { guest.DisconnectAsync().Wait(5000); } catch { } }
        }
        else Check(false, "sound only: stays live (never went live)");

        audioCtl.RequestStop();
        Check(Until(() => !liveCtl.IsLive && hostCtl.State == HostState.Ready, 30000), $"sound only: stopping the audio ends the broadcast and hosting by itself ({liveCtl.BroadcastState}, {hostCtl.State})");
        hostPlayer.Stop();
        if (hostCtl.State != HostState.Ready) { Write(new HostStop()); ReadUntil(m => m is HostStatus { State: HostState.Ready }, 30000); } // never leave the ports open
    }

    // A70/A71: reads pictures from shared memory for 3 s, as the plugin does.
    void CheckMemoryPictures(string name, int width, int height, string what)
    {
        using var mem = FrameMemory.Open(name, width, height);
        long lastSeq = 0, pictures = 0, lit = 0;
        var until = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < until)
        {
            var seq = mem.TryCopy(lastSeq, p =>
            {
                var px = (byte*)p;
                var n = width * height * 4;
                for (var i = 0; i < n; i += 4 * 997) if (px[i] + px[i + 1] + px[i + 2] > 30) { lit++; break; }
            });
            if (seq != lastSeq) { pictures++; lastSeq = seq; }
            Thread.Sleep(5);
        }
        Check(pictures > 15 && lit > 0, $"{what} ({pictures} in 3 s, {lit} not black)");
    }

    // Loudest reading of one meter over a time window (session's AudioLevels only).
    (float PeakDb, bool Active, AudioLevels? Last) Levels(int session, int ms, Func<AudioLevels, Cinema.Shared.Audio.AudioMeterReading> pick)
    {
        var until = Environment.TickCount64 + ms;
        var peak = Cinema.Shared.Audio.AudioLimits.FloorDb;
        var active = false;
        AudioLevels? lastSeen = null;
        while (Environment.TickCount64 < until)
        {
            if (ReadUntil(m => m is AudioLevels l && l.SessionId == session, (int)Math.Max(1, until - Environment.TickCount64)) is not AudioLevels l) break;
            var reading = pick(l);
            peak = Math.Max(peak, reading.PeakDb);
            active |= reading.Active;
            lastSeen = l;
        }
        return (peak, active, lastSeen);
    }
    // One read stays in flight across timeouts: cancelling a read could stop it between a frame's
    // header and body and leave the stream out of step.
    IpcMessage? Read(int timeoutMs = 10000)
    {
        pendingRead ??= IpcFraming.ReadAsync(pipe, CancellationToken.None);
        if (!pendingRead.Wait(timeoutMs)) return null;
        var done = pendingRead;
        pendingRead = null;
        return done.GetAwaiter().GetResult();
    }
    IpcMessage? ReadUntil(Func<IpcMessage, bool> pred, int timeoutMs = 10000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            var m = Read((int)Math.Max(1, until - Environment.TickCount64));
            if (m is null) return null;
            if (m is IpcError e) Console.WriteLine($"  [error] {e.Code}: {e.Message}");
            if (pred(m)) return m;
        }
        return null;
    }
    // A134: goes live, watches, and reads both shared pictures from one thread and one device, as the game does. Both must
    // keep moving to the end, and stopping must be answered quickly.
    void BroadcastAndWatch(string sourceId, string url, string key, string secret, int seconds)
    {
        const string bothRoom = "probe-both";
        var at = DateTimeOffset.UtcNow;
        Write(new StartCapture(90, sourceId, new CaptureOptions(false, null, 60)));
        var mine = ReadUntil(m => m is CaptureSurface { SessionId: 90 }, 8000) as CaptureSurface;
        Write(new StartLive(90, 90, url, Cinema.Shared.Live.DevToken.Mint(key, secret, bothRoom, "probe-both-a", "Probe A", true, false, at),
            new Cinema.Shared.Live.LiveVideoSettings(1280, 720, 60, 4000), null, false));
        Check(ReadUntil(m => m is LiveStatus { LiveId: 90, State: Cinema.Shared.Live.LiveState.Live }, 20000) is not null, "both at once: live");
        Write(new StartWatch(90, url, Cinema.Shared.Live.DevToken.Mint(key, secret, bothRoom, "probe-both-b", "Probe B", false, true, at), 1f, true));
        var theirs = ReadUntil(m => m is WatchSurface { WatchId: 90 }, 15000) as WatchSurface;
        Check(mine is not null && theirs is not null, "both at once: two pictures announced");
        if (mine is not null && theirs is not null)
        {
            var frozen = (Mine: 0L, Theirs: 0L);
            var counts = (Mine: 0L, Theirs: 0L);
            var reader = new Thread(() =>
            {
                var a = OpenShared(mine.SharedTextureName, out var mutexA, out var copyA);
                var b = OpenShared(theirs.SharedTextureName, out var mutexB, out var copyB);
                var run = Stopwatch.StartNew();
                long lastA = 0, lastB = 0;
                while (run.Elapsed.TotalSeconds < seconds)
                {
                    if (((IDXGIKeyedMutex*)mutexA)->AcquireSync(1, 0).Value == 0)
                    {
                        ctx->CopyResource((ID3D11Resource*)copyA, (ID3D11Resource*)a);
                        ((IDXGIKeyedMutex*)mutexA)->ReleaseSync(0);
                        counts.Mine++; lastA = run.ElapsedMilliseconds;
                    }
                    if (((IDXGIKeyedMutex*)mutexB)->AcquireSync(1, 0).Value == 0)
                    {
                        ctx->CopyResource((ID3D11Resource*)copyB, (ID3D11Resource*)b);
                        ((IDXGIKeyedMutex*)mutexB)->ReleaseSync(0);
                        counts.Theirs++; lastB = run.ElapsedMilliseconds;
                    }
                    ctx->Flush();
                    Thread.Sleep(1);
                }
                frozen = (run.ElapsedMilliseconds - lastA, run.ElapsedMilliseconds - lastB);
                foreach (var p in new[] { copyA, mutexA, a, copyB, mutexB, b }) ((IUnknown*)p)->Release();
            }) { IsBackground = true, Name = "probe game" };
            reader.Start();
            ReadUntil(_ => false, seconds * 1000 + 500); // the plugin keeps reading its pipe meanwhile
            Check(reader.Join(5000), "both at once: the reader finished");
            if (Environment.GetEnvironmentVariable("CINEMA_TEST_STALL") is not { Length: > 0 }) Check(frozen.Mine < 2000 && counts.Mine > 10 * seconds, $"both at once: own picture kept moving ({counts.Mine} in {seconds} s, last {frozen.Mine} ms before the end)");
            if (Environment.GetEnvironmentVariable("CINEMA_TEST_STALL") is not { Length: > 0 }) Check(frozen.Theirs < 2000 && counts.Theirs > 5 * seconds, $"both at once: watched picture kept moving ({counts.Theirs} in {seconds} s, last {frozen.Theirs} ms before the end)");
        }
        // CINEMA_TEST_STALL (test builds of the companion only): its graphics work hangs on purpose; stopping must still end the capture.
        if (Environment.GetEnvironmentVariable("CINEMA_TEST_STALL") is { Length: > 0 })
        {
            Check(ReadUntil(m => m is IpcError { Code: "graphicsStuck" }, 20000) is not null, "a hang is noticed and reported");
            var ending = Stopwatch.StartNew();
            var byHotkey = Environment.GetEnvironmentVariable("CINEMA_PROBE_STALL_HOTKEY") == "1"; // Ctrl+Shift+F12 instead of Stop
            if (byHotkey)
            {
                byte[] keys = [0x11, 0x10, 0x7B];
                foreach (var k in keys) Win32.keybd_event(k, 0, 0, 0);
                foreach (var k in keys.Reverse()) Win32.keybd_event(k, 0, 2, 0);
            }
            else
            {
                Write(new StopLive(90));
                Write(new StopCapture());
            }
            var gone = proc.WaitForExit(15000);
            Check(gone, $"{(byHotkey ? "Ctrl+Shift+F12" : "stopping")} ends a stuck helper, and its capture with it ({ending.ElapsedMilliseconds} ms)");
            Console.WriteLine(failures.Count == 0 ? "ALL CHECKS PASSED" : $"{failures.Count} CHECK(S) FAILED");
            if (!gone) proc.Kill();
            Environment.Exit(failures.Count == 0 ? 0 : 1);
        }
        var stopping = Stopwatch.StartNew();
        Write(new StopLive(90));
        Write(new StopCapture());
        Check(ReadUntil(m => m is CaptureStopped { SessionId: 90 }, 10000) is not null && stopping.ElapsedMilliseconds < 7000,
            $"both at once: stop broadcast then capture is answered ({stopping.ElapsedMilliseconds} ms)");
        Write(new StopWatch(90));
        ReadUntil(m => m is WatchStatus { WatchId: 90, State: Cinema.Shared.Live.LiveState.Off }, 8000);
    }

    // A139: Windows sends no pictures while the source doesn't change. Going live on a still window must show viewers a picture,
    // a new crop must reach them, and so must a picture for someone who joins later.
    void StillWindowLive(string url, string key, string secret)
    {
        const string stillRoom = "probe-still";
        var at = DateTimeOffset.UtcNow;
        string Pass(string who, bool publish) => Cinema.Shared.Live.DevToken.Mint(key, secret, stillRoom, who, who, publish, !publish, at);
        Check(StillWindow.Show(out var handle), "still window: on screen");
        Write(new ListSources());
        var id = ((SourceList)ReadUntil(m => m is SourceList)!).Sources.FirstOrDefault(s => s.Name.Contains(StillWindow.Title, StringComparison.Ordinal))?.Id;
        Check(id is not null, $"still window: listed as a source (window {handle:X})");
        if (id is null) { StillWindow.Close(); return; }
        Write(new StartCapture(95, id, new CaptureOptions(false, null, 60)));
        ReadUntil(m => m is CaptureSurface { SessionId: 95 }, 8000);
        ReadUntil(_ => false, 1500); // whatever the new window still had to draw is over
        Write(new StartWatch(95, url, Pass("probe-still-b", false), 1f, true));
        ReadUntil(m => m is WatchStatus { WatchId: 95, State: Cinema.Shared.Live.LiveState.Live }, 15000);
        Write(new StartLive(95, 95, url, Pass("probe-still-a", true), new Cinema.Shared.Live.LiveVideoSettings(1280, 720, 60, 4000), null, false));
        Check(ReadUntil(m => m is LiveStatus { LiveId: 95, State: Cinema.Shared.Live.LiveState.Live }, 20000) is not null, "still window: live");
        var full = ReadUntil(m => m is WatchSurface { WatchId: 95 }, 8000) as WatchSurface;
        Check(full is not null, $"still window: viewers get its picture ({full?.Width}×{full?.Height})");

        var changed = Stopwatch.StartNew();
        Write(new UpdateLive(95, new CaptureRegion(20, 20, 200, 240)));
        // A87 first shows the crop inside the old frame with black bars, so the left edge (light grey before) turns black:
        // that is when what was cropped out is gone for viewers. The new picture size follows about two seconds later.
        var hidden = full is null ? -1 : LeftEdgeBlackAfter(full.SharedTextureName, 6000);
        Check(hidden >= 0 && hidden < 1000, $"still window: what was cropped out is gone for viewers after {hidden} ms");
        var cropped = ReadUntil(m => m is WatchSurface { WatchId: 95 } w && w.Width < w.Height, 8000) as WatchSurface;
        Check(cropped is not null && full is { } f && f.Width > f.Height, $"still window: a new crop reaches viewers ({cropped?.Width}×{cropped?.Height} after {changed.ElapsedMilliseconds} ms)");

        // Leaves and comes back while nothing changes: a late joiner.
        Write(new StopWatch(95));
        ReadUntil(m => m is WatchStatus { WatchId: 95, State: Cinema.Shared.Live.LiveState.Off }, 8000);
        var joined = Stopwatch.StartNew();
        Write(new StartWatch(96, url, Pass("probe-still-c", false), 1f, true));
        Check(ReadUntil(m => m is WatchSurface { WatchId: 96 }, 8000) is not null, $"still window: someone who joins later gets a picture ({joined.ElapsedMilliseconds} ms)");
        Write(new StopWatch(96));
        ReadUntil(m => m is WatchStatus { WatchId: 96, State: Cinema.Shared.Live.LiveState.Off }, 8000);
        Write(new StopLive(95));
        Write(new StopCapture());
        Check(ReadUntil(m => m is CaptureStopped { SessionId: 95 }, 10000) is not null, "still window: stopped");

        // A143: two changes in quick succession, then nothing: the second one is over the frame limit, but it is what stays.
        Write(new StartCapture(97, id, new CaptureOptions(false, null, 5)));
        if (ReadUntil(m => m is CaptureSurface { SessionId: 97 }, 8000) is CaptureSurface last)
        {
            LeftEdgeBlackAfter(last.SharedTextureName, 1500); // takes the first pictures
            StillWindow.Paint(200);
            Thread.Sleep(50);
            StillWindow.Paint(0);
            var shown = LeftEdgeBlackAfter(last.SharedTextureName, 4000);
            Check(shown >= 0 && shown < 1500, $"last picture: a change right after another still shows ({shown} ms)");
        }
        else Check(false, "last picture: the capture started");
        Write(new StopCapture());
        ReadUntil(m => m is CaptureStopped { SessionId: 97 }, 10000);
        StillWindow.Close();

        // A142: a server that never answers. The failed attempt must end by itself, without a Stop from the plugin.
        var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        var port = ((System.Net.IPEndPoint)silent.LocalEndpoint).Port;
        Write(new StartWatch(98, $"ws://127.0.0.1:{port}", Pass("probe-silent", false), 1f, true));
        var gaveUp = ReadUntil(m => m is WatchStatus { WatchId: 98, State: Cinema.Shared.Live.LiveState.Failed }, 25000) as WatchStatus;
        Check(gaveUp?.Detail is { Length: > 20 } why && !why.EndsWith('…'), $"silent server: the reason is complete (\"{gaveUp?.Detail}\")");
        Check(ReadUntil(m => m is WatchStatus { WatchId: 98, State: Cinema.Shared.Live.LiveState.Off }, 10000) is not null, "silent server: the attempt is ended by itself");
        silent.Stop();
    }

    // Milliseconds until the left edge of a shared picture is black, or -1.
    int LeftEdgeBlackAfter(string name, int limitMs)
    {
        var shared = (ID3D11Texture2D*)OpenShared(name, out var keyed, out var copy);
        D3D11_TEXTURE2D_DESC desc; shared->GetDesc(&desc);
        desc.MiscFlags = 0; desc.BindFlags = 0; desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING; desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
        ID3D11Texture2D* staging; Marshal.ThrowExceptionForHR(device->CreateTexture2D(&desc, null, &staging));
        var watch = Stopwatch.StartNew();
        var result = -1;
        while (result < 0 && watch.ElapsedMilliseconds < limitMs)
        {
            if (((IDXGIKeyedMutex*)keyed)->AcquireSync(1, 50).Value != 0) continue;
            ctx->CopyResource((ID3D11Resource*)staging, (ID3D11Resource*)shared);
            ((IDXGIKeyedMutex*)keyed)->ReleaseSync(0);
            D3D11_MAPPED_SUBRESOURCE map;
            if (ctx->Map((ID3D11Resource*)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &map) < 0) continue;
            var p = (byte*)map.pData + desc.Height / 2 * map.RowPitch + 8 * 4;
            if (p[0] + p[1] + p[2] < 90) result = (int)watch.ElapsedMilliseconds;
            ctx->Unmap((ID3D11Resource*)staging, 0);
        }
        staging->Release();
        foreach (var x in new[] { copy, keyed, (nint)shared }) ((IUnknown*)x)->Release();
        return result;
    }

    nint OpenShared(string name, out nint keyed, out nint copy)
    {
        ID3D11Device1* d1; device->QueryInterface(Win32.__uuidof<ID3D11Device1>(), (void**)&d1);
        ID3D11Texture2D* shared; int hr;
        fixed (char* n = name)
            hr = d1->OpenSharedResourceByName(n, DXGI.DXGI_SHARED_RESOURCE_READ | DXGI.DXGI_SHARED_RESOURCE_WRITE, Win32.__uuidof<ID3D11Texture2D>(), (void**)&shared);
        d1->Release();
        Marshal.ThrowExceptionForHR(hr);
        IDXGIKeyedMutex* km; shared->QueryInterface(Win32.__uuidof<IDXGIKeyedMutex>(), (void**)&km);
        D3D11_TEXTURE2D_DESC desc; shared->GetDesc(&desc);
        desc.MiscFlags = 0; desc.BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE;
        ID3D11Texture2D* local; Marshal.ThrowExceptionForHR(device->CreateTexture2D(&desc, null, &local));
        (keyed, copy) = ((nint)km, (nint)local);
        return (nint)shared;
    }

    void Write(IpcMessage m)
    {
        try { IpcFraming.WriteAsync(pipe, m, CancellationToken.None).GetAwaiter().GetResult(); }
        catch (IOException)
        {
            proc.WaitForExit(3000);
            Console.WriteLine($"FAIL companion went away (exited: {proc.HasExited}, code: {(proc.HasExited ? proc.ExitCode : -1)})");
            Environment.Exit(2);
        }
    }

    // Switches the flash window between two greys and times each change until the watched picture shows it
    // (screen → capture → encode → server → decode → shared texture). Milliseconds per switch; NaN = not seen in 3 s.
    List<double> MeasureLatency(WatchSurface s, int monitorWidth, int switches)
    {
        var results = new List<double>();
        ID3D11Device1* d1; device->QueryInterface(Win32.__uuidof<ID3D11Device1>(), (void**)&d1);
        ID3D11Texture2D* shared; int hr;
        fixed (char* n = s.SharedTextureName)
            hr = d1->OpenSharedResourceByName(n, DXGI.DXGI_SHARED_RESOURCE_READ | DXGI.DXGI_SHARED_RESOURCE_WRITE, Win32.__uuidof<ID3D11Texture2D>(), (void**)&shared);
        d1->Release();
        if (hr < 0) return results;
        IDXGIKeyedMutex* km; shared->QueryInterface(Win32.__uuidof<IDXGIKeyedMutex>(), (void**)&km);
        // A 4×4 patch at the middle of the flash window, as it appears in the scaled broadcast picture.
        var scale = s.Width / (double)monitorWidth;
        var cx = (uint)Math.Clamp((int)(FlashWindow.Size / 2 * scale), 0, s.Width - 4);
        var cy = (uint)Math.Clamp((int)(FlashWindow.Size / 2 * scale), 0, s.Height - 4);
        var desc = new D3D11_TEXTURE2D_DESC { Width = 4, Height = 4, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0), Usage = D3D11_USAGE.D3D11_USAGE_STAGING, CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ };
        ID3D11Texture2D* patch; device->CreateTexture2D(&desc, null, &patch);
        var box = new D3D11_BOX { left = cx, top = cy, front = 0, right = cx + 4, bottom = cy + 4, back = 1 };

        static double? Seen(ID3D11DeviceContext* ctx, IDXGIKeyedMutex* km, ID3D11Texture2D* shared, ID3D11Texture2D* patch, D3D11_BOX box, byte want, long since, int timeoutMs)
        {
            while (Stopwatch.GetElapsedTime(since).TotalMilliseconds < timeoutMs)
            {
                if (km->AcquireSync(1, 20).Value != 0) continue;
                ctx->CopySubresourceRegion((ID3D11Resource*)patch, 0, 0, 0, 0, (ID3D11Resource*)shared, 0, &box);
                km->ReleaseSync(0);
                D3D11_MAPPED_SUBRESOURCE map;
                if (ctx->Map((ID3D11Resource*)patch, 0, D3D11_MAP.D3D11_MAP_READ, 0, &map) < 0) continue;
                var p = (byte*)map.pData + map.RowPitch + 4; // pixel (1,1) of the patch
                var grey = (p[0] + p[1] + p[2]) / 3;
                ctx->Unmap((ID3D11Resource*)patch, 0);
                if (Math.Abs(grey - want) < 40) return Stopwatch.GetElapsedTime(since).TotalMilliseconds;
            }
            return null;
        }

        const byte dark = 40, light = 200;
        Seen(ctx, km, shared, patch, box, dark, FlashWindow.Paint(dark), 3000); // settle on dark first
        for (var i = 0; i < switches; i++)
        {
            var want = i % 2 == 0 ? light : dark;
            var t0 = FlashWindow.Paint(want);
            results.Add(Seen(ctx, km, shared, patch, box, want, t0, 3000) ?? double.NaN);
            while (Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 900) Thread.Sleep(10); // at most ~1 switch per second
        }
        patch->Release(); km->Release(); shared->Release();
        return results;
    }

    (long Frames, double Fps, bool NonBlack) Consume(CaptureSurface s, TimeSpan duration, string? saveAs)
    {
        ID3D11Device1* d1; device->QueryInterface(Win32.__uuidof<ID3D11Device1>(), (void**)&d1);
        ID3D11Texture2D* shared; int hr;
        fixed (char* n = s.SharedTextureName)
            hr = d1->OpenSharedResourceByName(n, DXGI.DXGI_SHARED_RESOURCE_READ | DXGI.DXGI_SHARED_RESOURCE_WRITE, Win32.__uuidof<ID3D11Texture2D>(), (void**)&shared);
        d1->Release();
        if (hr < 0) { Console.WriteLine($"  open failed 0x{hr:X8}"); return (0, 0, false); }
        IDXGIKeyedMutex* km; shared->QueryInterface(Win32.__uuidof<IDXGIKeyedMutex>(), (void**)&km);
        D3D11_TEXTURE2D_DESC desc; shared->GetDesc(&desc);
        desc.MiscFlags = 0; desc.BindFlags = 0; desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING; desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
        ID3D11Texture2D* staging; device->CreateTexture2D(&desc, null, &staging);
        long frames = 0;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < duration)
        {
            if (km->AcquireSync(1, 50).Value == 0)
            {
                ctx->CopyResource((ID3D11Resource*)staging, (ID3D11Resource*)shared);
                km->ReleaseSync(0);
                frames++;
            }
        }
        var fps = frames / watch.Elapsed.TotalSeconds;
        var nonBlack = false;
        D3D11_MAPPED_SUBRESOURCE map;
        if (frames > 0 && ctx->Map((ID3D11Resource*)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &map) >= 0)
        {
            var bytes = new byte[desc.Width * desc.Height * 4];
            for (var y = 0; y < desc.Height; y++)
                new ReadOnlySpan<byte>((byte*)map.pData + y * map.RowPitch, (int)desc.Width * 4).CopyTo(bytes.AsSpan((int)(y * desc.Width * 4)));
            ctx->Unmap((ID3D11Resource*)staging, 0);
            for (var i = 0; i < bytes.Length && !nonBlack; i += 4) nonBlack = bytes[i] > 8 || bytes[i + 1] > 8 || bytes[i + 2] > 8;
            lastDistinct = Enumerable.Range(0, 2000).Select(k => BitConverter.ToInt32(bytes, (int)((long)k * (bytes.Length / 4 - 1) / 1999) * 4) & 0xFFFFFF).Distinct().Count();
            if (saveAs is not null) { SaveBmp(saveAs, bytes, (int)desc.Width, (int)desc.Height); Console.WriteLine("  sample frame: " + saveAs); }
        }
        staging->Release(); km->Release(); shared->Release();
        return (frames, fps, nonBlack);
    }

    static void SaveBmp(string path, byte[] bgra, int w, int h)
    {
        using var f = new BinaryWriter(File.Create(path));
        f.Write((ushort)0x4D42); f.Write(54 + bgra.Length); f.Write(0); f.Write(54);
        f.Write(40); f.Write(w); f.Write(-h); f.Write((ushort)1); f.Write((ushort)32); f.Write(0); f.Write(bgra.Length); f.Write(2835); f.Write(2835); f.Write(0); f.Write(0);
        f.Write(bgra);
    }
}

/// <summary>
/// A126: what a guest's join looks like on the public address while someone broadcasts sound and a moving picture:
/// which address servers the join answer names, how long each step of several joins takes, and whether the media
/// path is UDP or TCP. Prints no addresses.
/// </summary>
internal static class JoinCheck
{
    private sealed record Join(double Connected, double Sound, double Picture, string Path, string Via);

    /// <summary>The STUN/TURN addresses in the server's first answer to a joining guest.</summary>
    private static List<string> AddressServers(string url, string token)
    {
        using var ws = new System.Net.WebSockets.ClientWebSocket();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        ws.ConnectAsync(new Uri($"{url}/rtc?access_token={token}&protocol=9&sdk=cpp&version=1"), cts.Token).GetAwaiter().GetResult();
        using var all = new MemoryStream();
        var buffer = new byte[65536];
        System.Net.WebSockets.WebSocketReceiveResult got;
        do
        {
            got = ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token).GetAwaiter().GetResult();
            all.Write(buffer, 0, got.Count);
        }
        while (!got.EndOfMessage);
        var text = System.Text.Encoding.Latin1.GetString(all.ToArray());
        return System.Text.RegularExpressions.Regex.Matches(text, @"(?:stuns?|turns?):([A-Za-z0-9.\-]+|\[[0-9A-Fa-f:]+\]):\d+").Select(m => m.Groups[1].Value).ToList();
    }

    public static void Run(string localUrl, string publicUrl, string key, string secret, int joins, Action<bool, string> check)
    {
        const string room = "Probe joins";
        string Token(string id, bool publish) => Cinema.Shared.Live.DevToken.Mint(key, secret, room, id, id, publish, !publish, DateTimeOffset.UtcNow);

        var servers = AddressServers(publicUrl, Token("probe-look", false));
        check(servers.Count > 0 && servers.All(s => s == "127.0.0.1"), $"the join answer names no outside address server ({string.Join(", ", servers.Select(s => s == "127.0.0.1" || !System.Net.IPAddress.TryParse(s, out _) ? s : "<an IP address>"))})");

        var host = new LiveKit.Rtc.Room();
        using var stop = new CancellationTokenSource();
        Task[] loops = [];
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                host.ConnectAsync(localUrl, Token("probe-join-host", true), new LiveKit.Rtc.RoomOptions { AutoSubscribe = false }, cts.Token).GetAwaiter().GetResult();
            var video = new LiveKit.Rtc.VideoSource(640, 360, isScreencast: true);
            host.LocalParticipant!.PublishTrackAsync(video.CreateTrack("probe-join-screen"), new LiveKit.Rtc.TrackPublishOptions
            {
                Source = LiveKit.Proto.TrackSource.SourceScreenshare,
                VideoCodec = LiveKit.Proto.VideoCodec.H264,
                Simulcast = false,
                VideoEncoding = new LiveKit.Rtc.VideoEncodingOptions { MaxBitrate = 800_000, MaxFramerate = 30 },
            }, CancellationToken.None).GetAwaiter().GetResult();
            var audio = new LiveKit.Rtc.AudioSource(48000, 2, 200);
            host.LocalParticipant!.PublishTrackAsync(audio.CreateTrack("probe-join-audio"), new LiveKit.Rtc.TrackPublishOptions
            {
                Source = LiveKit.Proto.TrackSource.SourceScreenshareAudio,
                AudioEncoding = new LiveKit.Rtc.AudioEncodingOptions { MaxBitrate = 96_000 },
                Dtx = false,
                Red = true,
            }, CancellationToken.None).GetAwaiter().GetResult();
            loops =
            [
                Task.Run(() =>
                {
                    var clock = Stopwatch.StartNew();
                    for (long n = 0; !stop.IsCancellationRequested; n++)
                    {
                        var frame = LiveKit.Rtc.VideoFrame.Create(640, 360, LiveKit.Proto.VideoBufferType.Bgra);
                        var px = frame.DataMutable;
                        for (var i = 0; i < px.Length; i += 4) { var v = (byte)(100 + (i / 4 % 640 + n * 4) % 640 / 10); px[i] = px[i + 1] = px[i + 2] = v; px[i + 3] = 255; }
                        video.CaptureFrame(frame, clock.ElapsedTicks * 1_000_000 / Stopwatch.Frequency, LiveKit.Proto.VideoRotation._0);
                        var wait = (n + 1) * 1000 / 30 - clock.ElapsedMilliseconds;
                        if (wait > 0) Thread.Sleep((int)wait);
                    }
                }),
                Task.Run(() =>
                {
                    var clock = Stopwatch.StartNew();
                    for (long n = 0; !stop.IsCancellationRequested; n++)
                    {
                        var frame = LiveKit.Rtc.AudioFrame.Create(48000, 2, 480);
                        var d = frame.DataMutable;
                        for (var i = 0; i < 480; i++) d[i * 2] = d[i * 2 + 1] = (short)(Math.Sin(2 * Math.PI * 440 * (n * 480 + i) / 48000) * 6000);
                        audio.CaptureFrame(frame);
                        var wait = (n + 1) * 10 - clock.ElapsedMilliseconds;
                        if (wait > 0) Thread.Sleep((int)wait);
                    }
                }),
            ];
            Thread.Sleep(1500);

            var publicIp = new Uri(publicUrl).Host;
            var results = new List<Join>();
            for (var n = 0; n < joins; n++)
            {
                results.Add(One(publicUrl, Token($"probe-guest-{n}", false), publicIp));
                Thread.Sleep(500);
            }
            static string Range(IEnumerable<double> v) { var s = v.Order().ToList(); return $"median {(s[(s.Count - 1) / 2] + s[s.Count / 2]) / 2:0} ms ({s[0]:0}–{s[^1]:0})"; }
            Console.WriteLine("  joins, connected/sound/picture (ms): " + string.Join("; ", results.Select(r => $"{r.Connected:0}/{r.Sound:0}/{r.Picture:0}")));
            Console.WriteLine($"JOINS {joins}: connected {Range(results.Select(r => r.Connected))}, first sound {Range(results.Select(r => r.Sound))}, first picture {Range(results.Select(r => r.Picture))}");
            check(results.All(r => r.Path == "udp"), $"every guest on the public address is connected over UDP, not TCP ({string.Join(", ", results.GroupBy(r => r.Path + " via " + r.Via).Select(g => $"{g.Count()}× {g.Key}"))})");
            check(results.All(r => r.Sound >= 0 && r.Picture >= 0), $"every guest gets sound and picture ({results.Count(r => r.Sound >= 0)} and {results.Count(r => r.Picture >= 0)} of {joins})");
        }
        catch (Exception ex) { check(false, $"join check ({ex.GetType().Name}: {ex.Message})"); }
        finally
        {
            stop.Cancel();
            try { Task.WaitAll(loops, 3000); } catch { }
            try { host.DisconnectAsync().Wait(5000); } catch { }
        }
    }

    private static Join One(string url, string token, string publicIp)
    {
        var guest = new LiveKit.Rtc.Room();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var clock = Stopwatch.StartNew();
        guest.ConnectAsync(url, token, new LiveKit.Rtc.RoomOptions { AutoSubscribe = true }, cts.Token).GetAwaiter().GetResult();
        var connected = clock.Elapsed.TotalMilliseconds;
        T? Wait<T>() where T : class
        {
            while (clock.ElapsedMilliseconds < 20000)
            {
                if (guest.RemoteParticipants.Values.SelectMany(p => p.TrackPublications.Values).Select(p => p.Track).OfType<T>().FirstOrDefault() is { } t) return t;
                Thread.Sleep(2);
            }
            return null;
        }
        var sound = Task.Run(async () =>
        {
            if (Wait<LiveKit.Rtc.RemoteAudioTrack>() is not { } track) return -1.0;
            using var stream = new LiveKit.Rtc.AudioStream(track, 48000, 2, null, 200, null!, null!);
            try
            {
                await foreach (var e in stream.WithCancellation(cts.Token))
                {
                    var peak = 0;
                    foreach (var v in e.Frame.Data) peak = Math.Max(peak, Math.Abs((int)v));
                    if (peak > 1000) return clock.Elapsed.TotalMilliseconds;
                }
            }
            catch (OperationCanceledException) { }
            return -1.0;
        });
        var picture = Task.Run(async () =>
        {
            if (Wait<LiveKit.Rtc.RemoteVideoTrack>() is not { } track) return -1.0;
            using var stream = LiveKit.Rtc.VideoStream.FromTrack(track, LiveKit.Proto.VideoBufferType.Bgra, 2);
            try { await foreach (var _ in stream.WithCancellation(cts.Token)) return clock.Elapsed.TotalMilliseconds; }
            catch (OperationCanceledException) { }
            return -1.0;
        });
        Task.WaitAll(sound, picture);
        var (path, via) = ("unknown", "unknown");
        if (Wait<LiveKit.Rtc.RemoteAudioTrack>() is { } any)
        {
            var stats = any.GetStatsAsync(CancellationToken.None).GetAwaiter().GetResult();
            var selected = stats.Select(s => s.Transport?.Transport_?.SelectedCandidatePairId).FirstOrDefault(id => !string.IsNullOrEmpty(id));
            var pair = stats.Where(s => s.CandidatePair is not null).Select(s => s.CandidatePair).FirstOrDefault(p => p.Rtc.Id == selected);
            var local = stats.Where(s => s.LocalCandidate is not null).Select(s => s.LocalCandidate).FirstOrDefault(c => c.Rtc.Id == pair?.CandidatePair_.LocalCandidateId);
            var remote = stats.Where(s => s.RemoteCandidate is not null).Select(s => s.RemoteCandidate).FirstOrDefault(c => c.Rtc.Id == pair?.CandidatePair_.RemoteCandidateId);
            path = local?.Candidate.Protocol ?? "unknown";
            via = remote?.Candidate.Address is not { Length: > 0 } a ? "unknown" : a == publicIp ? "the public address" : a.StartsWith("127.", StringComparison.Ordinal) ? "loopback" : "another address";
        }
        try { guest.DisconnectAsync().Wait(5000); } catch { }
        return new Join(connected, sound.Result, picture.Result, path, via);
    }
}

/// <summary>A139: an ordinary window that never redraws, so Windows sends no new pictures of it.</summary>
internal static unsafe class StillWindow
{
    public const string Title = "KittyCast probe still window";
    private static HWND hwnd;
    private static volatile bool closing;
    private static readonly ManualResetEventSlim Ready = new();

    public static bool Show(out nint handle)
    {
        new Thread(Run) { IsBackground = true, Name = "probe still window" }.Start();
        var ok = Ready.Wait(3000) && hwnd != HWND.NULL;
        handle = (nint)hwnd.Value;
        return ok;
    }

    public static void Close() => closing = true;

    public static void Paint(byte grey)
    {
        var dc = Win32.GetDC(hwnd);
        var brush = Win32.CreateSolidBrush(Win32.RGB(grey, grey, grey));
        var rect = new RECT { left = 0, top = 0, right = 640, bottom = 360 };
        Win32.FillRect(dc, &rect, brush);
        Win32.DeleteObject((HGDIOBJ)brush);
        Win32.ReleaseDC(hwnd, dc);
        Win32.GdiFlush();
    }

    [UnmanagedCallersOnly]
    private static LRESULT WndProc(HWND h, uint msg, WPARAM w, LPARAM l) => Win32.DefWindowProcW(h, msg, w, l);

    private static void Run()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
            Win32.SetThreadDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        fixed (char* name = "CinemaProbeStill")
        fixed (char* title = Title)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = Win32.GetModuleHandleW(null),
                lpszClassName = name,
                hbrBackground = (HBRUSH)Win32.GetStockObject(Win32.LTGRAY_BRUSH),
            };
            Win32.RegisterClassExW(&wc);
            hwnd = Win32.CreateWindowExW((uint)WS.WS_EX_NOACTIVATE, name, title, WS.WS_POPUP | (uint)WS.WS_VISIBLE, 620, 120, 640, 360, HWND.NULL, HMENU.NULL, wc.hInstance, null);
        }
        Ready.Set();
        if (hwnd == HWND.NULL) return;
        while (!closing)
        {
            MSG msg;
            while (Win32.PeekMessageW(&msg, HWND.NULL, 0, 0, PM.PM_REMOVE)) { Win32.TranslateMessage(&msg); Win32.DispatchMessageW(&msg); }
            Thread.Sleep(15);
        }
        Win32.DestroyWindow(hwnd);
    }
}

/// <summary>
/// A123: a small always-on-top window with a bar that slides across it about 60 times a second, so a monitor capture
/// always has new frames. Two mid greys and a slow, steady movement: nothing flashes. Right of <see cref="FlashWindow"/>.
/// </summary>
internal static unsafe class MotionWindow
{
    private const int X = 260, Y = 120, W = 300, H = 200, Bar = 40;
    private static HWND hwnd;
    private static volatile bool closing;
    private static readonly ManualResetEventSlim Ready = new();

    public static bool Show()
    {
        new Thread(Run) { IsBackground = true, Name = "probe moving window" }.Start();
        return Ready.Wait(3000) && hwnd != HWND.NULL;
    }

    public static void Close() => closing = true;

    [UnmanagedCallersOnly]
    private static LRESULT WndProc(HWND h, uint msg, WPARAM w, LPARAM l) => Win32.DefWindowProcW(h, msg, w, l);

    private static void Run()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
            Win32.SetThreadDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); // physical pixels
        fixed (char* name = "CinemaProbeMotion")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = Win32.GetModuleHandleW(null),
                lpszClassName = name,
                hbrBackground = (HBRUSH)Win32.GetStockObject(Win32.GRAY_BRUSH),
            };
            Win32.RegisterClassExW(&wc);
            hwnd = Win32.CreateWindowExW((uint)(WS.WS_EX_TOPMOST | WS.WS_EX_TOOLWINDOW | WS.WS_EX_NOACTIVATE), name, name,
                WS.WS_POPUP | (uint)WS.WS_VISIBLE, X, Y, W, H, HWND.NULL, HMENU.NULL, wc.hInstance, null);
        }
        Ready.Set();
        if (hwnd == HWND.NULL) return;
        var back = Win32.CreateSolidBrush(Win32.RGB(100, 100, 100));
        var bar = Win32.CreateSolidBrush(Win32.RGB(150, 150, 150));
        var x = 0;
        while (!closing)
        {
            MSG msg;
            while (Win32.PeekMessageW(&msg, HWND.NULL, 0, 0, PM.PM_REMOVE)) { Win32.TranslateMessage(&msg); Win32.DispatchMessageW(&msg); }
            x = (x + 2) % (W - Bar);
            var dc = Win32.GetDC(hwnd);
            RECT left = new() { left = 0, top = 0, right = x, bottom = H }, mid = new() { left = x, top = 0, right = x + Bar, bottom = H },
                right = new() { left = x + Bar, top = 0, right = W, bottom = H };
            Win32.FillRect(dc, &left, back); Win32.FillRect(dc, &mid, bar); Win32.FillRect(dc, &right, back);
            Win32.ReleaseDC(hwnd, dc);
            Win32.GdiFlush();
            Thread.Sleep(15);
        }
        Win32.DestroyWindow(hwnd);
        Win32.DeleteObject((HGDIOBJ)back);
        Win32.DeleteObject((HGDIOBJ)bar);
    }
}

/// <summary>
/// A small always-on-top window in the main monitor's top-left corner whose colour the probe switches,
/// to time how long a change on screen takes to reach the viewer (the "clap test" for the picture).
/// Two greys, switched at most about once a second: no flashing at photosensitive rates.
/// </summary>
internal static unsafe class FlashWindow
{
    public const int Size = 240;
    private static HWND hwnd;
    private static readonly ManualResetEventSlim Ready = new();

    public static bool Show()
    {
        // Shown more than once per run: without the reset, a later Show returned at once with the closed window's handle.
        Ready.Reset();
        hwnd = HWND.NULL;
        new Thread(Run) { IsBackground = true, Name = "probe flash window" }.Start();
        return Ready.Wait(3000) && hwnd != HWND.NULL;
    }

    [UnmanagedCallersOnly]
    private static LRESULT WndProc(HWND h, uint msg, WPARAM w, LPARAM l) => Win32.DefWindowProcW(h, msg, w, l);

    private static void Run()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
            Win32.SetThreadDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); // physical pixels
        fixed (char* name = "CinemaProbeFlash")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = Win32.GetModuleHandleW(null),
                lpszClassName = name,
                hbrBackground = (HBRUSH)Win32.GetStockObject(Win32.BLACK_BRUSH),
            };
            Win32.RegisterClassExW(&wc);
            hwnd = Win32.CreateWindowExW((uint)(WS.WS_EX_TOPMOST | WS.WS_EX_TOOLWINDOW | WS.WS_EX_NOACTIVATE), name, name,
                WS.WS_POPUP | (uint)WS.WS_VISIBLE, 0, 0, Size, Size, HWND.NULL, HMENU.NULL, wc.hInstance, null);
        }
        Ready.Set();
        MSG msg;
        while (Win32.GetMessageW(&msg, HWND.NULL, 0, 0) > 0)
        {
            Win32.TranslateMessage(&msg);
            Win32.DispatchMessageW(&msg);
        }
    }

    /// <summary>Fills the window with a grey; returns the Stopwatch time the change was handed to the compositor.</summary>
    public static long Paint(byte grey)
    {
        var dc = Win32.GetDC(hwnd);
        var brush = Win32.CreateSolidBrush(Win32.RGB(grey, grey, grey));
        var rect = new RECT { left = 0, top = 0, right = Size, bottom = Size };
        Win32.FillRect(dc, &rect, brush);
        Win32.DeleteObject((HGDIOBJ)brush);
        Win32.ReleaseDC(hwnd, dc);
        Win32.GdiFlush();
        return Stopwatch.GetTimestamp();
    }

    public static void Close() => Win32.PostMessageW(hwnd, (uint)WM.WM_CLOSE, default, default);
}

/// <summary>A108: plays known signals through LiveKit and measures what the listener got (all levels in dBFS).</summary>
static class RadioAnalysis
{
    // ---- Radio Part 1 (A108): is music sent through LiveKit untouched? ----
    // A publisher and a listener in this process, on the real server. Known signals go in as 48 kHz stereo
    // with the Radio publish settings (max bitrate, DTX off, RED on); the listener measures what arrives.
    public static void Run(string url, string apiKey, string apiSecret, Action<bool, string> check, bool singlePeerConnection = false)
    {
        const string radioRoom = "probe-radio";
        const int rate = 48000, chans = 2, frameSamples = 480; // 10 ms frames
        var now = DateTimeOffset.UtcNow;
        var pubTok = Cinema.Shared.Live.DevToken.Mint(apiKey, apiSecret, radioRoom, "probe-radio-dj", "Probe DJ", true, false, now);
        var subTok = Cinema.Shared.Live.DevToken.Mint(apiKey, apiSecret, radioRoom, "probe-radio-ear", "Probe listener", false, true, now);
        var bitrate = Cinema.Shared.Audio.RadioAudio.BitrateKbps(Cinema.Shared.Audio.RadioQuality.Studio);
        var dj = new LiveKit.Rtc.Room();
        var ear = new LiveKit.Rtc.Room();
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                dj.ConnectAsync(url, pubTok, new LiveKit.Rtc.RoomOptions { AutoSubscribe = false, SinglePeerConnection = singlePeerConnection }, cts.Token).GetAwaiter().GetResult();
                Console.WriteLine($"  publisher connected ({(singlePeerConnection ? "single peer connection" : "normal mode")})");
                ear.ConnectAsync(url, subTok, new LiveKit.Rtc.RoomOptions { AutoSubscribe = true }, cts.Token).GetAwaiter().GetResult();
            }
            var source = new LiveKit.Rtc.AudioSource(rate, chans, 200);
            var track = source.CreateTrack("probe-radio-music");
            var publication = dj.LocalParticipant!.PublishTrackAsync(track, new LiveKit.Rtc.TrackPublishOptions
            {
                Source = LiveKit.Proto.TrackSource.SourceScreenshareAudio,
                AudioEncoding = new LiveKit.Rtc.AudioEncodingOptions { MaxBitrate = (uint)bitrate * 1000 },
                Dtx = Cinema.Shared.Audio.RadioAudio.Dtx,
                Red = true, // the shipped default (A121)
            }, CancellationToken.None).GetAwaiter().GetResult();
            check(publication is not null, $"audio-only track published ({bitrate} kbps, DTX off, RED on, 48 kHz stereo)");

            // Wait for the listener to get the track.
            LiveKit.Rtc.RemoteAudioTrack? remote = null;
            var waited = Stopwatch.StartNew();
            while (remote is null && waited.ElapsedMilliseconds < 15000)
            {
                remote = ear.RemoteParticipants.Values.SelectMany(p => p.TrackPublications.Values)
                    .Select(p => p.Track).OfType<LiveKit.Rtc.RemoteAudioTrack>().FirstOrDefault();
                if (remote is null) Thread.Sleep(100);
            }
            check(remote is not null, $"listener receives the audio track ({waited.ElapsedMilliseconds} ms)");
            if (remote is null) return;

            // Received samples, both channels, kept as they arrive.
            var received = new List<short>(rate * chans * 80);
            var receiving = true;
            var stream = new LiveKit.Rtc.AudioStream(remote, rate, chans, null, 200, null!, null!);
            var reader = Task.Run(async () =>
            {
                try
                {
                    await foreach (var e in stream)
                    {
                        if (!Volatile.Read(ref receiving)) break;
                        var d = e.Frame.Data;
                        lock (received) for (var i = 0; i < d.Length; i++) received.Add(d[i]);
                    }
                }
                catch (OperationCanceledException) { } // the stream was closed: everything up to here is kept
            });

            // The program: what goes in, second by second (all real time).
            var sent = new List<(string Part, int Start, int Length)>();
            var clock = Stopwatch.StartNew();
            long frameNo = 0;
            var rng = new Random(7);
            var phase = 0.0;
            void Play(string part, double seconds, Func<int, (double L, double R)> sample)
            {
                var frames = (int)(seconds * 100);
                sent.Add((part, (int)frameNo * frameSamples, frames * frameSamples));
                for (var f = 0; f < frames; f++)
                {
                    var frame = LiveKit.Rtc.AudioFrame.Create(rate, chans, frameSamples);
                    var data = frame.DataMutable;
                    for (var i = 0; i < frameSamples; i++)
                    {
                        var (l, r) = sample(i);
                        data[i * 2] = (short)Math.Clamp(l * 32767, -32768, 32767);
                        data[i * 2 + 1] = (short)Math.Clamp(r * 32767, -32768, 32767);
                    }
                    source.CaptureFrame(frame);
                    frameNo++;
                    var due = frameNo * 10;
                    var wait = due - clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait);
                }
            }
            double Tone(double amplitude)
            {
                phase += 2 * Math.PI * 1000 / rate;
                if (phase > 2 * Math.PI) phase -= 2 * Math.PI;
                return amplitude * Math.Sin(phase);
            }
            const double toneAmp = 0.25;   // −12 dBFS peak
            const double noiseAmp = 0.1;   // uniform noise, about −25 dBFS RMS
            Play("lead-in", 2, _ => (0, 0));
            Play("tone", 30, _ => { var s = Tone(toneAmp); return (s, s); });
            Play("gap", 1, _ => (0, 0));
            Play("noise", 10, _ => { var n = (rng.NextDouble() * 2 - 1) * noiseAmp; return (n, n); });
            Play("gap", 1, _ => (0, 0));
            for (var k = 0; k < 4; k++)
            {
                Play("burst", 2, _ => { var s = Tone(toneAmp); return (s, s); });
                Play("silence", 2, _ => (0, 0));
            }
            Play("left", 6, _ => (Tone(toneAmp), 0));
            Play("tail", 2, _ => (0, 0));

            // Stats while still connected: codec, channels and bitrate as negotiated.
            try
            {
                var pubStats = track.GetStatsAsync(CancellationToken.None).GetAwaiter().GetResult();
                foreach (var s in pubStats)
                {
                    if (s.Codec is { } c) Console.WriteLine($"  sender codec: {c.Codec_.MimeType}, {c.Codec_.ClockRate} Hz, {c.Codec_.Channels} channel(s), fmtp \"{c.Codec_.SdpFmtpLine}\"");
                    if (s.OutboundRtp is { } o) Console.WriteLine($"  sender: {o.Sent.BytesSent * 8 / 1000.0 / clock.Elapsed.TotalSeconds:0} kbps average, target {o.Outbound.TargetBitrate / 1000:0} kbps");
                }
                var subStats = remote.GetStatsAsync(CancellationToken.None).GetAwaiter().GetResult();
                foreach (var s in subStats)
                {
                    if (s.Codec is { } c) Console.WriteLine($"  listener codec: {c.Codec_.MimeType}, {c.Codec_.ClockRate} Hz, {c.Codec_.Channels} channel(s), fmtp \"{c.Codec_.SdpFmtpLine}\"");
                    if (s.InboundRtp is { } i) Console.WriteLine($"  listener: {i.Inbound.BytesReceived * 8 / 1000.0 / clock.Elapsed.TotalSeconds:0} kbps average received, {i.Inbound.ConcealedSamples} concealed of {i.Inbound.TotalSamplesReceived} samples");
                }
            }
            catch (Exception ex) { Console.WriteLine("  stats unavailable: " + ex.Message); }

            Thread.Sleep(1500);
            Volatile.Write(ref receiving, false);
            stream.Dispose();
            reader.Wait(3000);
            short[] got;
            lock (received) got = received.ToArray();
            RadioAnalysis.Report(got, rate, sent, toneAmp, noiseAmp, check);
        }
        catch (Exception ex)
        {
            check(false, "radio audio checks failed: " + ex.Message);
        }
        finally
        {
            try { ear.DisconnectAsync().GetAwaiter().GetResult(); } catch { }
            try { dj.DisconnectAsync().GetAwaiter().GetResult(); } catch { }
        }
    }

    public static void Report(short[] got, int rate, List<(string Part, int Start, int Length)> sent, double toneAmp, double noiseAmp,
        Action<bool, string> check)
    {
        const int ch = 2;
        var frames = got.Length / ch;
        Console.WriteLine($"  received {frames / (double)rate:0.0} s of audio");
        (string Part, int Start, int Length) Part(string name, int n = 0) => sent.Where(s => s.Part == name).ElementAt(n);
        var tone = Part("tone");
        // Align: the first loud sample is the tone's start.
        var onset = Cinema.Shared.Audio.SignalStats.FindOnset(got, ch, 0, 0.05, 0, frames);
        check(onset >= 0, $"the tone arrives (at {(onset < 0 ? "never" : (onset / (double)rate).ToString("0.00") + " s")})");
        if (onset < 0) return;
        var shift = onset - tone.Start;
        // Later parts: find each start again near where it should be (concealment can shift timing slightly).
        int Start(int expected, int channel = 0)
        {
            var at = Cinema.Shared.Audio.SignalStats.FindOnset(got, ch, channel, 0.02, Math.Max(0, expected + shift - rate / 2), Math.Min(frames, expected + shift + rate / 2));
            return at >= 0 ? at : expected + shift;
        }
        double Rms(int from, int length, int channel) =>
            from < 0 || from + length > frames ? double.NaN : Cinema.Shared.Audio.SignalStats.RmsDb(got.AsSpan(from * ch, length * ch), ch, channel);

        var expectedTone = 20 * Math.Log10(toneAmp / Math.Sqrt(2));
        var toneLevels = Enumerable.Range(2, 27).Select(s => Rms(onset + s * rate, rate, 0)).ToList();
        var spread = toneLevels.Max() - toneLevels.Min();
        Console.WriteLine($"  tone per second (L, dBFS): {string.Join(" ", toneLevels.Select(x => x.ToString("0.00")))}");
        check(spread <= 1.0 && Math.Abs(toneLevels.Average() - expectedTone) <= 1.5,
            $"30 s steady tone arrives at a steady level: {toneLevels.Average():0.00} dBFS (sent {expectedTone:0.00}), spread {spread:0.00} dB over 27 s (no AGC)");

        var noise = Part("noise");
        var ns = Start(noise.Start);
        var expectedNoise = 20 * Math.Log10(noiseAmp / Math.Sqrt(3));
        var noiseLevels = Enumerable.Range(1, 8).Select(s => Rms(ns + s * rate, rate, 0)).ToList();
        Console.WriteLine($"  noise per second (L, dBFS): {string.Join(" ", noiseLevels.Select(x => x.ToString("0.00")))}");
        // Judged on the median, so one second with a lost packet (a brief dip the decoder conceals) doesn't fail it;
        // a noise suppressor pulls every second down, or keeps changing the level, which this still catches:
        // the median must be within 2 dB of what was sent and at least 6 of the 8 seconds within 0.75 dB of it.
        var sortedNoise = noiseLevels.Order().ToList();
        var noiseMedian = (sortedNoise[3] + sortedNoise[4]) / 2;
        var steadySeconds = noiseLevels.Count(x => Math.Abs(x - noiseMedian) <= 0.75);
        var noiseOutliers = string.Join(", ", noiseLevels.Select((x, k) => (x, k)).Where(p => Math.Abs(p.x - noiseMedian) > 0.75).Select(p => $"second {p.k + 1}: {p.x:0.00}"));
        check(Math.Abs(noiseMedian - expectedNoise) <= 2.0 && steadySeconds >= 6,
            $"steady noise is not reduced: median {noiseMedian:0.00} dBFS (sent {expectedNoise:0.00}), {steadySeconds} of 8 seconds within 0.75 dB of it"
            + (noiseOutliers.Length > 0 ? $" (outside: {noiseOutliers})" : "") + " (no noise suppression)");

        var onsets = new List<string>();
        var gatingOk = true;
        for (var k = 0; k < 4; k++)
        {
            var b = Part("burst", k);
            var bs = Start(b.Start);
            var first = Rms(bs + rate / 50, rate / 10, 0);        // 20–120 ms after the start
            var steady = Rms(bs + rate / 2, rate * 14 / 10, 0);   // 0.5–1.9 s
            var silence = Rms(bs + 2 * rate + rate / 5, rate * 16 / 10, 0);
            onsets.Add($"{first:0.0}/{steady:0.0}/{silence:0}");
            if (!(first >= steady - 1.0 && Math.Abs(steady - expectedTone) <= 1.5)) gatingOk = false;
        }
        Console.WriteLine($"  bursts after 2 s silences, first 100 ms / steady / silence (dBFS): {string.Join(", ", onsets)}");
        check(gatingOk, "tone after 2 s silences starts at full level with no fade-in or pumping (no gating)");

        var left = Part("left");
        var ls = Start(left.Start);
        var l = Rms(ls + rate / 2, rate * 5, 0);
        var r = Rms(ls + rate / 2, rate * 5, 1);
        Console.WriteLine($"  left-only tone: L {l:0.0} dBFS, R {r:0.0} dBFS");
        check(r <= l - 30, $"a left-only tone stays in the left channel (L {l:0.0}, R {r:0.0} dBFS){(Math.Abs(l - r) < 3 ? ": it arrived as MONO" : "")}");
    }
}

/// <summary>A110: presses Ctrl+Shift+F12 like a player would, to test the companion's emergency hotkey.</summary>
static partial class EmergencyKeys
{
    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial void keybd_event(byte vk, byte scan, uint flags, nuint extra);

    private const uint KeyUp = 2;

    public static void Press()
    {
        const byte ctrl = 0x11, shift = 0x10, f12 = 0x7B;
        keybd_event(ctrl, 0, 0, 0);
        keybd_event(shift, 0, 0, 0);
        keybd_event(f12, 0, 0, 0);
        keybd_event(f12, 0, KeyUp, 0);
        keybd_event(shift, 0, KeyUp, 0);
        keybd_event(ctrl, 0, KeyUp, 0);
    }
}

/// <summary>
/// A114 follow-up: what a video broadcast's sound costs with RED on or off and at 96 or 128 kbps. Publisher and
/// listener in this process on the real server; a 720p30 H.264 picture (2500 kbps cap, the default preset) and a
/// music-like stereo signal (chords that change every quarter second, a beat, some noise; no silence, so DTX
/// would not matter). Measures payload and header bytes per second at both ends over 20 s after a 6 s settle.
/// No packet loss can be added here: the loopback path to the local server loses nothing.
/// </summary>
static class AudioCost
{
    public static void Run(string url, string apiKey, string apiSecret)
    {
        var chosen = Environment.GetEnvironmentVariable("CINEMA_PROBE_AUDIOCOST_SET");
        var settings = string.IsNullOrWhiteSpace(chosen) ? [(true, 128), (false, 128), (true, 96)]
            : chosen.Split(',').Select(s => s.Split(':')).Select(p => (p[0].Trim() == "on", int.Parse(p[1]))).ToArray();
        var withVideo = string.IsNullOrWhiteSpace(chosen);
        void One((bool Red, int Kbps) s)
        {
            try { Measure(url, apiKey, apiSecret, s.Red, s.Kbps, withVideo); }
            catch (Exception ex) { Console.WriteLine($"RESULT RED {(s.Red ? "on" : "off")} {s.Kbps} kbps: failed ({ex.Message})"); }
        }
        if (withVideo) foreach (var s in settings) One(s); // one at a time: each encodes a 720p picture
        else Task.WaitAll(settings.Select(s => Task.Factory.StartNew(() => One(s), TaskCreationOptions.LongRunning)).ToArray());
    }

    private static void Measure(string url, string apiKey, string apiSecret, bool red, int kbps, bool withVideo)
    {
        const int rate = 48000, chans = 2, frameSamples = 480, width = 1280, height = 720;
        var room = $"probe-cost-{(red ? "red" : "nored")}-{kbps}";
        var now = DateTimeOffset.UtcNow;
        var pubTok = Cinema.Shared.Live.DevToken.Mint(apiKey, apiSecret, room, "probe-cost-host", "Probe host", true, false, now);
        var subTok = Cinema.Shared.Live.DevToken.Mint(apiKey, apiSecret, room, "probe-cost-viewer", "Probe viewer", false, true, now);
        var host = new LiveKit.Rtc.Room();
        var viewer = new LiveKit.Rtc.Room();
        using var stop = new CancellationTokenSource();
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                host.ConnectAsync(url, pubTok, new LiveKit.Rtc.RoomOptions { AutoSubscribe = false }, cts.Token).GetAwaiter().GetResult();
                viewer.ConnectAsync(url, subTok, new LiveKit.Rtc.RoomOptions { AutoSubscribe = true }, cts.Token).GetAwaiter().GetResult();
            }
            // Picture: published like LiveBroadcaster's software path.
            var video = new LiveKit.Rtc.VideoSource(width, height, isScreencast: true);
            var videoTrack = video.CreateTrack("probe-cost-screen");
            if (withVideo) host.LocalParticipant!.PublishTrackAsync(videoTrack, new LiveKit.Rtc.TrackPublishOptions
            {
                Source = LiveKit.Proto.TrackSource.SourceScreenshare,
                VideoCodec = LiveKit.Proto.VideoCodec.H264,
                Simulcast = false,
                VideoEncoding = new LiveKit.Rtc.VideoEncodingOptions { MaxBitrate = 2_500_000, MaxFramerate = 30 },
            }, CancellationToken.None).GetAwaiter().GetResult();
            // Sound: LiveBroadcaster's video-broadcast options (A114) with this run's RED and cap.
            var audio = new LiveKit.Rtc.AudioSource(rate, chans, 200);
            var audioTrack = audio.CreateTrack("probe-cost-audio");
            host.LocalParticipant!.PublishTrackAsync(audioTrack, new LiveKit.Rtc.TrackPublishOptions
            {
                Source = LiveKit.Proto.TrackSource.SourceScreenshareAudio,
                AudioEncoding = new LiveKit.Rtc.AudioEncodingOptions { MaxBitrate = (uint)kbps * 1000 },
                Dtx = Cinema.Shared.Audio.BroadcastAudio.VideoDtx,
                Red = red,
            }, CancellationToken.None).GetAwaiter().GetResult();

            var videoLoop = !withVideo ? Task.CompletedTask : Task.Run(() =>
            {
                var clock = Stopwatch.StartNew();
                long n = 0;
                while (!stop.IsCancellationRequested)
                {
                    var frame = LiveKit.Rtc.VideoFrame.Create(width, height, LiveKit.Proto.VideoBufferType.Bgra);
                    var px = frame.DataMutable;
                    var shift = (int)(n * 8 % width);
                    for (var y = 0; y < height; y += 1)
                        for (var x = 0; x < width; x++)
                        {
                            var o = (y * width + x) * 4;
                            px[o] = (byte)((x + shift) & 0xFF); px[o + 1] = (byte)(y & 0xFF); px[o + 2] = (byte)((x ^ y) & 0xFF); px[o + 3] = 255;
                        }
                    video.CaptureFrame(frame, clock.ElapsedTicks * 1_000_000 / Stopwatch.Frequency, LiveKit.Proto.VideoRotation._0);
                    n++;
                    var wait = n * 1000 / 30 - clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait);
                }
            });
            var audioLoop = Task.Run(() =>
            {
                var clock = Stopwatch.StartNew();
                var rng = new Random(3);
                double[] roots = [220, 261.63, 196, 246.94, 293.66, 174.61];
                var phases = new double[6];
                long f = 0;
                while (!stop.IsCancellationRequested)
                {
                    var frame = LiveKit.Rtc.AudioFrame.Create(rate, chans, frameSamples);
                    var d = frame.DataMutable;
                    var root = roots[(int)(f / 25 % roots.Length)];
                    double[] freqs = [root, root * 1.25, root * 1.5, root * 2];
                    for (var i = 0; i < frameSamples; i++)
                    {
                        var t = (f * frameSamples + i) / (double)rate;
                        var beat = Math.Exp(-((t % 0.5) * 12)); // a soft kick twice a second
                        double l = 0, r = 0;
                        for (var k = 0; k < freqs.Length; k++)
                        {
                            phases[k] += 2 * Math.PI * freqs[k] / rate;
                            var s = Math.Sin(phases[k]) * 0.08;
                            l += s * (k % 2 == 0 ? 1.0 : 0.6);
                            r += s * (k % 2 == 0 ? 0.6 : 1.0);
                        }
                        var kick = Math.Sin(2 * Math.PI * 55 * t) * 0.25 * beat;
                        var hiss = (rng.NextDouble() * 2 - 1) * 0.02;
                        d[i * 2] = (short)Math.Clamp((l + kick + hiss) * 32767, -32768, 32767);
                        d[i * 2 + 1] = (short)Math.Clamp((r + kick + hiss) * 32767, -32768, 32767);
                    }
                    audio.CaptureFrame(frame);
                    f++;
                    var wait = f * 10 - clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait);
                }
            });

            LiveKit.Rtc.RemoteAudioTrack? remoteAudio = null;
            LiveKit.Rtc.RemoteVideoTrack? remoteVideo = null;
            var waited = Stopwatch.StartNew();
            while ((remoteAudio is null || (withVideo && remoteVideo is null)) && waited.ElapsedMilliseconds < 15000)
            {
                var tracks = viewer.RemoteParticipants.Values.SelectMany(p => p.TrackPublications.Values).Select(p => p.Track).ToList();
                remoteAudio ??= tracks.OfType<LiveKit.Rtc.RemoteAudioTrack>().FirstOrDefault();
                remoteVideo ??= tracks.OfType<LiveKit.Rtc.RemoteVideoTrack>().FirstOrDefault();
                Thread.Sleep(100);
            }
            if (remoteAudio is null || (withVideo && remoteVideo is null)) throw new InvalidOperationException("the viewer did not get the tracks");
            // Received audio has to be pulled for the receiver to decode it.
            var stream = new LiveKit.Rtc.AudioStream(remoteAudio, rate, chans, null, 200, null!, null!);
            var drain = Task.Run(async () => { try { await foreach (var _ in stream) if (stop.IsCancellationRequested) break; } catch (OperationCanceledException) { } });

            Thread.Sleep(6000);
            var a0 = Snapshot(audioTrack, remoteAudio, withVideo ? videoTrack : null);
            var t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(20000);
            var a1 = Snapshot(audioTrack, remoteAudio, withVideo ? videoTrack : null);
            var secs = (Stopwatch.GetTimestamp() - t0) / (double)Stopwatch.Frequency;
            double K(ulong b) => b * 8 / 1000.0 / secs;
            var sentPayload = K(a1.SentBytes - a0.SentBytes);
            var sentAll = K(a1.SentBytes - a0.SentBytes + a1.SentHeader - a0.SentHeader);
            var recvPayload = K(a1.RecvBytes - a0.RecvBytes);
            var recvAll = K(a1.RecvBytes - a0.RecvBytes + a1.RecvHeader - a0.RecvHeader);
            var videoAll = K(a1.VideoBytes - a0.VideoBytes + a1.VideoHeader - a0.VideoHeader);
            var packets = (a1.SentPackets - a0.SentPackets) / secs;
            Console.WriteLine($"RESULT RED {(red ? "on" : "off")} {kbps} kbps: sent {sentPayload:0} kbps payload / {sentAll:0} kbps with RTP headers ({packets:0} packets/s, encoder target {a1.Target / 1000:0} kbps); "
                + $"received {recvPayload:0} / {recvAll:0} kbps; lost {a1.Lost - a0.Lost} packets, concealed {a1.Concealed - a0.Concealed} of {a1.Samples - a0.Samples} samples; "
                + $"video sent {videoAll:0} kbps with headers; codec {a1.Fmtp}");
            stop.Cancel();
            Task.WaitAll([videoLoop, audioLoop], 3000);
            stream.Dispose();
            drain.Wait(2000);
        }
        finally
        {
            stop.Cancel();
            try { host.DisconnectAsync().Wait(5000); } catch (Exception) { }
            try { viewer.DisconnectAsync().Wait(5000); } catch (Exception) { }
        }
    }

    private readonly record struct Stats(ulong SentBytes, ulong SentHeader, ulong SentPackets, double Target, ulong RecvBytes, ulong RecvHeader,
        long Lost, ulong Concealed, ulong Samples, ulong VideoBytes, ulong VideoHeader, string Fmtp);

    private static Stats Snapshot(LiveKit.Rtc.LocalAudioTrack sent, LiveKit.Rtc.RemoteAudioTrack received, LiveKit.Rtc.LocalVideoTrack? video)
    {
        ulong sb = 0, sh = 0, sp = 0, rb = 0, rh = 0, conc = 0, samp = 0, vb = 0, vh = 0; long lost = 0; double target = 0; var fmtp = "";
        foreach (var s in sent.GetStatsAsync(CancellationToken.None).GetAwaiter().GetResult())
        {
            if (s.OutboundRtp is { } o) { sb += o.Sent.BytesSent; sp += o.Sent.PacketsSent; sh += o.Outbound.HeaderBytesSent; target = o.Outbound.TargetBitrate; }
            if (s.Codec is { } c && c.Codec_.MimeType.Contains("opus", StringComparison.OrdinalIgnoreCase)) fmtp = $"{c.Codec_.MimeType} \"{c.Codec_.SdpFmtpLine}\"";
        }
        foreach (var s in received.GetStatsAsync(CancellationToken.None).GetAwaiter().GetResult())
            if (s.InboundRtp is { } i) { rb += i.Inbound.BytesReceived; rh += i.Inbound.HeaderBytesReceived; lost += i.Received.PacketsLost; conc += i.Inbound.ConcealedSamples; samp += i.Inbound.TotalSamplesReceived; }
        if (video is not null) foreach (var s in video.GetStatsAsync(CancellationToken.None).GetAwaiter().GetResult())
            if (s.OutboundRtp is { } o) { vb += o.Sent.BytesSent; vh += o.Outbound.HeaderBytesSent; }
        return new Stats(sb, sh, sp, target, rb, rh, lost, conc, samp, vb, vh, fmtp);
    }
}
