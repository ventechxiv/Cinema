using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;
using Win32 = TerraFX.Interop.Windows.Windows;

// Usage: Cinema.CaptureProbe <path to Cinema.Capture.dll> [output dir for a sample frame]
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
    proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.WriteLine("  [companion] " + e.Data); };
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

    Write(new ListSources());
    var list = (SourceList)ReadUntil(m => m is SourceList)!;
    var monitors = list.Sources.Where(s => s.Kind == CaptureSourceKind.Monitor).ToList();
    var windows = list.Sources.Where(s => s.Kind == CaptureSourceKind.Window).ToList();
    Console.WriteLine($"Sources: {monitors.Count} monitors, {windows.Count} windows");
    foreach (var m in monitors) Console.WriteLine("  " + m.Id + " " + m.Name);
    Check(monitors.Count > 0, "at least one monitor enumerated");
    Check(list.Sources.All(s => IpcValidator.IsSourceId(s.Id)), "all source ids valid");

    // ---- Monitor capture ----
    var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    Write(new StartCapture(1, primary.Id, new CaptureOptions(false, null, 30)));
    var surface = ReadUntil(m => m is CaptureSurface or CaptureStopped) as CaptureSurface;
    Check(surface is not null, $"monitor capture announced a surface ({surface?.Width}×{surface?.Height})");
    if (surface is not null)
    {
        var (frames, fps, nonBlack) = Consume(surface, TimeSpan.FromSeconds(3), saveAs: Path.Combine(outDir, "cinema-probe-monitor.bmp"));
        Check(frames > 10, $"received {frames} frames in 3 s ({fps:0.0} FPS, cap 30)");
        Check(fps <= 33, "FPS cap respected");
        Check(nonBlack, "frame content is not blank");

        // Region change applies live → new generation at the crop size.
        Write(new UpdateCaptureOptions(new CaptureOptions(true, new CaptureRegion(100, 100, 640, 360), 30)));
        var cropped = ReadUntil(m => m is CaptureSurface cs && cs.Generation > surface.Generation, 5000) as CaptureSurface;
        Check(cropped is { Width: 640, Height: 360 }, "region change re-announced a 640×360 surface without restarting");
        if (cropped is not null)
        {
            var (f2, _, _) = Consume(cropped, TimeSpan.FromSeconds(1), null);
            Check(f2 > 0, $"cropped frames flow ({f2})");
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
        const string room = "probe-room";
        var now = DateTimeOffset.UtcNow;
        var pubToken = Cinema.Shared.Live.DevToken.Mint("devkey", "secret", room, "probe-broadcaster", "Probe broadcaster", true, false, now);
        var subToken = Cinema.Shared.Live.DevToken.Mint("devkey", "secret", room, "probe-viewer", "Probe viewer", false, true, now);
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

        Write(new StartWatch(1, liveUrl, subToken, 1f, true)); // muted: the probe doesn't need to hear itself
        var watchSurface = ReadUntil(m => m is WatchSurface { WatchId: 1 }, 15000) as WatchSurface;
        Check(watchSurface is not null, $"watching announced a surface ({watchSurface?.Width}×{watchSurface?.Height})");
        Check(watchSurface is { Width: <= 1280, Height: <= 720 }, "watched picture fits the 720p limit");
        if (watchSurface is not null)
        {
            var asCapture = new CaptureSurface(0, "watch", watchSurface.SharedTextureName, watchSurface.Width, watchSurface.Height, watchSurface.Generation);
            var (wf, wfps, wNonBlack) = Consume(asCapture, TimeSpan.FromSeconds(4), Path.Combine(outDir, "cinema-probe-watch.bmp"));
            Check(wf > 20, $"watched frames flow ({wf} in 4 s, {wfps:0.0} FPS)");
            Check(wNonBlack, "watched picture is not blank");
            Check(lastDistinct >= 32, $"watched picture has detail, not one colour ({lastDistinct} distinct colours in 2000 samples)");
        }
        var watchStatus = ReadUntil(m => m is WatchStatus { WatchId: 1, Broadcaster: not null, HasAudio: true }, 4000) as WatchStatus;
        Check(watchStatus is not null, $"watch status names the broadcaster and has sound ({watchStatus?.Broadcaster}, {watchStatus?.Fps:0.0} FPS)");
        var liveStatus = ReadUntil(m => m is LiveStatus { LiveId: 2, Viewers: >= 1, SentFps: > 0 }, 4000) as LiveStatus;
        Check(liveStatus is not null, $"broadcast reports the viewer and frames sent ({liveStatus?.Viewers} viewer(s), {liveStatus?.SentFps:0.0} FPS, {liveStatus?.Width}×{liveStatus?.Height})");

        // A broadcast crop republishes at the crop's size; the viewer gets a new surface.
        Write(new UpdateLive(2, new CaptureRegion(0, 0, 640, 360)));
        var resized = ReadUntil(m => m is WatchSurface { WatchId: 1, Width: 640, Height: 360 }, 10000) as WatchSurface;
        Check(resized is not null, "broadcast crop reaches the viewer as a 640×360 picture");

        // Stopping the capture ends the broadcast; the viewer is told it's waiting again.
        Write(new StopCapture());
        Check(ReadUntil(m => m is CaptureStopped { SessionId: 5 }, 8000) is not null, "capture stop acknowledged while live");
        var ended = ReadUntil(m => m is WatchStatus { WatchId: 1, Broadcaster: null }, 10000) as WatchStatus;
        Check(ended is not null, $"viewer sees the broadcast end ({ended?.Detail})");
        Write(new StopWatch(1));
        Check(ReadUntil(m => m is WatchStatus { WatchId: 1, State: Cinema.Shared.Live.LiveState.Off }, 6000) is not null, "watch stop acknowledged");
        player.Stop();
    }
    else Console.WriteLine("SKIP live checks: pass a LiveKit server URL as the third argument");

    // ---- Shutdown releases the process ----
    Write(new Shutdown());
    var exitWatch = Stopwatch.StartNew(); var exited = proc.WaitForExit(20000);
    Check(exited && exitWatch.ElapsedMilliseconds < 5000, $"companion exits on Shutdown ({(exited ? exitWatch.ElapsedMilliseconds + " ms" : "not within 20 s")})");
    Console.WriteLine(failures.Count == 0 ? "ALL CHECKS PASSED" : $"{failures.Count} CHECK(S) FAILED");
    ctx->Release(); device->Release();
    return failures.Count == 0 ? 0 : 1;

    // ---- helpers ----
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
