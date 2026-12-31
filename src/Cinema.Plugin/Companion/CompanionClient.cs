using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Channels;
using Cinema.Shared.Ipc;
using Dalamud.Plugin.Services;

namespace Cinema.Plugin.Companion;

/// <summary>
/// Launches and talks to Cinema.Capture. The plugin owns the pipe (server); the pipe is
/// restricted to the current Windows user, accepts one client, checks the client's process id,
/// and requires a per-launch random token in the first message.
/// </summary>
internal sealed class CompanionClient : IDisposable
{
    private readonly string captureDir;
    private readonly IPluginLog log;
    private readonly object gate = new();

    private CancellationTokenSource? cts;
    private Channel<IpcMessage>? outbox;
    private Process? process;
    private Task? runTask;

    public CompanionClient(string pluginDir, IPluginLog log)
    {
        captureDir = Path.Combine(pluginDir, "capture");
        this.log = log;
    }

    /// <summary>Raised on a background thread.</summary>
    public event Action<IpcMessage>? MessageReceived;
    public event Action? Connected;
    public event Action<string?>? Disconnected;

    public bool IsRunning { get { lock (gate) return runTask is { IsCompleted: false }; } }
    public int? ProcessId
    {
        get
        {
            lock (gate)
            {
                try { return process is { HasExited: false } p ? p.Id : null; }
                catch (InvalidOperationException) { return null; }
            }
        }
    }
    /// <summary>
    /// Handle to the running companion process (full access: the plugin started it), so a shared texture can be
    /// taken by duplicating its handle when opening it by name fails (A69). 0 when not running.
    /// </summary>
    public nint ProcessHandle
    {
        get
        {
            lock (gate)
            {
                try { return process is { HasExited: false } p ? p.Handle : 0; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
            }
        }
    }

    public string? LastError { get; private set; }

    public bool CompanionInstalled => File.Exists(Path.Combine(captureDir, CompanionLaunch.ExeName)) && File.Exists(Path.Combine(captureDir, "Cinema.Capture.dll"));

    public void Start(long adapterLuid)
    {
        lock (gate)
        {
            if (runTask is { IsCompleted: false }) return;
            cts = new CancellationTokenSource();
            // Unbounded on purpose: control messages are tiny, and dropping one (e.g. StopCapture) is never acceptable.
            outbox = Channel.CreateUnbounded<IpcMessage>(new UnboundedChannelOptions { SingleReader = true });
            var token = cts.Token;
            var box = outbox;
            runTask = Task.Run(() => RunAsync(adapterLuid, box, token));
        }
    }

    public void Send(IpcMessage message)
    {
        // A156: the companion ends itself on a message that breaks the rules, and with it whatever is running.
        if (IpcValidator.Validate(message) is { } problem)
        {
            log.Error("Not sending an invalid {Kind} to the capture companion ({Problem}).", message.GetType().Name, problem);
            return;
        }
        Channel<IpcMessage>? box;
        lock (gate) box = outbox;
        box?.Writer.TryWrite(message);
    }

    /// <summary>A134: ends a companion that no longer answers. The connection then closes by itself (<see cref="Disconnected"/>). False if Windows refused.</summary>
    public bool Kill()
    {
        lock (gate)
        {
            try
            {
                if (process is { HasExited: false } p) p.Kill(entireProcessTree: true);
                return true;
            }
            catch (Exception ex)
            {
                log.Error(ex, "The capture companion could not be ended.");
                return false;
            }
        }
    }

    private async Task RunAsync(long adapterLuid, Channel<IpcMessage> box, CancellationToken ct)
    {
        var pipeName = "Cinema_" + Guid.NewGuid().ToString("N");
        var token = IpcValidator.NewToken();
        string? reason = null;
        NamedPipeServerStream? pipe = null;
        Process? proc = null;
        try
        {
            if (!CompanionInstalled)
                throw new FileNotFoundException("The capture companion is missing from the plugin folder (capture\\Cinema.Capture.dll).");

            pipe = CompanionPipe.Create(pipeName);
            proc = Launch(pipeName, token);
            lock (gate) process = proc;

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);

                if (!CompanionPipe.ClientIs(pipe, proc.Id))
                    throw new UnauthorizedAccessException("An unexpected process connected to the capture pipe.");

                var hello = await IpcFraming.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);
                if (hello is not Hello h || h.ProtocolVersion != IpcConstants.ProtocolVersion || !IpcValidator.TokensMatch(token, h.Token))
                    throw new UnauthorizedAccessException("The capture companion failed the handshake (version or token mismatch).");
            }

            await IpcFraming.WriteAsync(pipe, new Welcome(IpcConstants.ProtocolVersion, adapterLuid), ct).ConfigureAwait(false);
            LastError = null;
            log.Information("Capture companion connected (pid {Pid}).", proc.Id);
            Connected?.Invoke();

            var writer = WriteLoopAsync(pipe, box, ct);
            while (!ct.IsCancellationRequested)
            {
                var message = await IpcFraming.ReadAsync(pipe, ct).ConfigureAwait(false);
                if (message is null) { reason = "The capture companion closed the connection."; break; }
                MessageReceived?.Invoke(message);
            }
            box.Writer.TryComplete();
            try { await writer.ConfigureAwait(false); } catch (Exception) { /* pipe already gone */ }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            reason = null;
        }
        catch (Exception ex)
        {
            reason = ex is OperationCanceledException ? "The capture companion did not respond in time." : ex.Message;
            LastError = reason;
            log.Warning("Capture companion: {Reason}", reason);
        }
        finally
        {
            box.Writer.TryComplete();
            if (pipe is not null)
            {
                if (pipe.IsConnected)
                {
                    try
                    {
                        using var quick = new CancellationTokenSource(500);
                        await IpcFraming.WriteAsync(pipe, new Shutdown(), quick.Token).ConfigureAwait(false);
                    }
                    catch (Exception) { /* best effort */ }
                }
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
            if (proc is not null)
            {
                try
                {
                    if (!proc.WaitForExit(2000)) proc.Kill(entireProcessTree: true);
                }
                catch (Exception) { /* already gone */ }
                lock (gate) process = null; // before Dispose: the UI reads ProcessId concurrently
                proc.Dispose();
            }
            Disconnected?.Invoke(reason);
        }
    }

    private static async Task WriteLoopAsync(Stream pipe, Channel<IpcMessage> box, CancellationToken ct)
    {
        await foreach (var message in box.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            await IpcFraming.WriteAsync(pipe, message, ct).ConfigureAwait(false);
    }

    private Process Launch(string pipeName, string token)
    {
        var psi = CompanionLaunch.Build(captureDir, CompanionLaunch.CurrentRuntimeRoot(), pipeName, token, Environment.ProcessId);
        var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the capture companion.");
        // libwebrtc and OpenH264 (inside LiveKit) are chatty on stderr while streaming; keep them out of the normal log.
        p.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            if (e.Data.Contains(" libwebrtc]", StringComparison.Ordinal) || e.Data.StartsWith("[OpenH264]", StringComparison.Ordinal))
                log.Debug("[Capture] {Line}", e.Data);
            else log.Information("[Capture] {Line}", e.Data);
        };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) log.Debug("[Capture] {Line}", e.Data); };
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        return p;
    }

    public void Stop()
    {
        Task? task;
        lock (gate)
        {
            cts?.Cancel();
            task = runTask;
        }
        try { task?.Wait(TimeSpan.FromSeconds(4)); } catch (AggregateException) { }
        lock (gate)
        {
            cts?.Dispose();
            cts = null;
            outbox = null;
            runTask = null;
        }
    }

    public void Dispose() => Stop();
}
