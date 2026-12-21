using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Cinema.Shared.Audio;
using Cinema.Shared.Ipc;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Cinema.Capture;

/// <summary>
/// Audio for one capture session: a source recorder (desktop-minus-game, the captured window's app,
/// or a chosen app — all via WASAPI process loopback) and an optional microphone, mixed to 48 kHz
/// stereo in 10 ms frames by <see cref="AudioMixer"/>. Lives and dies with its capture session.
/// </summary>
internal sealed class AudioSession : IAsyncDisposable
{
    private static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(AudioLimits.SampleRate, AudioLimits.Channels);

    private readonly int sessionId;
    private readonly int gameProcessId;
    private readonly string sourceId;
    private readonly AudioMixer mixer = new();
    private readonly SemaphoreSlim applyLock = new(1, 1);
    private readonly ConcurrentQueue<(string Code, string Message)> problems = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Thread mixThread;

    /// <summary>Set while broadcasting; receives every mixed 10 ms frame (on the mixer thread).</summary>
    public volatile LiveBroadcaster? Broadcaster;

    private volatile AudioOptions current = AudioOptions.Off;
    /// <summary>What is being captured now (A129 reads it to know which app is shared).</summary>
    public AudioOptions Current => current;
    private WasapiRecorder? sourceRecorder;
    private WasapiRecorder? micRecorder;
    private (AudioCaptureMode Mode, int Pid) sourceKey = (AudioCaptureMode.Off, 0);
    private (bool Enabled, string? Device) micKey;
    // A108: noise suppression on the microphone only (Radio). Touched on the mic's capture thread only, except Dispose.
    private volatile LiveKit.Rtc.AudioProcessingModule? micNoise;
    private readonly float[] micPending = new float[AudioLimits.FrameSamples];
    private int micPendingCount;
    private readonly object latencyGate = new();
    private double latencySumMs;
    private long latencyCount;
    private bool disposed;

    public AudioSession(int sessionId, int gameProcessId, string sourceId)
    {
        this.sessionId = sessionId;
        this.gameProcessId = gameProcessId;
        this.sourceId = sourceId;
        mixThread = new Thread(MixLoop) { IsBackground = true, Name = "KittyCast audio mixer", Priority = ThreadPriority.AboveNormal };
        mixThread.Start();
    }

    /// <summary>True when nothing is being recorded (no source audio and no microphone).</summary>
    public bool IsSilent => current.IsSilent;

    /// <summary>Applies new options: recorders are only rebuilt when their target changes; volume/mute apply at once.</summary>
    public async Task ApplyAsync(AudioOptions options)
    {
        await applyLock.WaitAsync();
        try
        {
            if (disposed) return;
            current = options;
            mixer.SetGain(MixerInput.Source, options.Volume, options.Muted);
            mixer.SetGain(MixerInput.Mic, options.MicVolume, options.MicMuted);
            mixer.SetTalkOver(options.TalkOver, options.TalkOverDepthDb); // A109
            SetMicNoiseSuppression(options.MicEnabled && options.MicNoiseSuppression);

            var wantedSource = (options.Mode, options.Mode == AudioCaptureMode.Application ? options.ProcessId : 0);
            if (wantedSource != sourceKey)
            {
                await StopRecorderAsync(MixerInput.Source);
                sourceKey = wantedSource;
                if (options.Mode != AudioCaptureMode.Off) await StartSourceAsync(options);
            }

            var wantedMic = (options.MicEnabled, options.MicEnabled ? options.MicDeviceId : null);
            if (wantedMic != micKey)
            {
                await StopRecorderAsync(MixerInput.Mic);
                micKey = wantedMic;
                if (options.MicEnabled) await StartMicAsync(options.MicDeviceId);
            }
        }
        finally
        {
            applyLock.Release();
        }
    }

    private async Task StartSourceAsync(AudioOptions options)
    {
        var (pid, mode, label) = options.Mode switch
        {
            // The companion is started by the game, so excluding the game's process tree also excludes Cinema itself.
            AudioCaptureMode.Desktop => (gameProcessId, ProcessLoopbackMode.ExcludeTargetProcessTree, "desktop audio"),
            AudioCaptureMode.CapturedWindow => (SourceEnumerator.ProcessIdOf(sourceId), ProcessLoopbackMode.IncludeTargetProcessTree, "the captured window's audio"),
            _ => (options.ProcessId, ProcessLoopbackMode.IncludeTargetProcessTree, "the application's audio"),
        };
        if (pid <= 0)
        {
            Report("audioUnavailable", "No audio: the captured window's application could not be found.");
            return;
        }
        try
        {
            var recorder = await new WasapiRecorderBuilder()
                .WithProcessLoopback((uint)pid, mode)
                .WithFormat(Format)
                .BuildAsync();
            Attach(recorder, MixerInput.Source, label);
            sourceRecorder = recorder;
            Log.Info($"Audio: capturing {label} (process {pid}, {mode}).");
        }
        catch (Exception ex)
        {
            Log.Error($"Could not capture {label}", ex);
            Report("audioUnavailable", $"Could not capture {label} ({ex.Message}).");
        }
    }

    private async Task StartMicAsync(string? deviceId)
    {
        MMDevice? device = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            device = deviceId is null
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
                : enumerator.GetDevice(deviceId);
            if (device.State != DeviceState.Active) throw new InvalidOperationException("the device is not active");
            var recorder = await new WasapiRecorderBuilder()
                .WithDevice(device)
                .WithFormat(Format)
                .BuildAsync();
            Attach(recorder, MixerInput.Mic, "microphone");
            micRecorder = recorder;
            Log.Info($"Audio: microphone on ({device.FriendlyName}).");
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the microphone", ex);
            Report("micUnavailable", $"Could not open the microphone ({ex.Message}).");
        }
        finally
        {
            device?.Dispose();
        }
    }

    private void Attach(WasapiRecorder recorder, MixerInput input, string label)
    {
        var checkedFormat = false;
        recorder.DataAvailable += (buffer, flags, _, qpcPosition) =>
        {
            if (!checkedFormat)
            {
                checkedFormat = true;
                var f = recorder.WaveFormat;
                if (f.Encoding != WaveFormatEncoding.IeeeFloat || f.SampleRate != AudioLimits.SampleRate || f.Channels != AudioLimits.Channels)
                {
                    Report("audioFormat", $"Unexpected audio format for {label}: {f}.");
                    mixer.SetEnabled(input, false);
                    return;
                }
            }
            if ((flags & AudioClientBufferFlags.Silent) != 0)
                mixer.WriteSilence(input, buffer.Length / sizeof(float));
            else if (input == MixerInput.Mic && micNoise is { } apm)
                WriteMicSuppressed(apm, MemoryMarshal.Cast<byte, float>(buffer));
            else
                mixer.Write(input, MemoryMarshal.Cast<byte, float>(buffer));

            if (input == MixerInput.Source && qpcPosition > 0)
            {
                // WASAPI's QPC position is in 100 ns units.
                var ageMs = (Now100ns() - qpcPosition) / 10_000.0;
                if (ageMs is >= 0 and < 5_000)
                {
                    lock (latencyGate)
                    {
                        latencySumMs += ageMs;
                        latencyCount++;
                    }
                }
            }
        };
        recorder.RecordingStopped += (_, e) =>
        {
            if (e.Exception is null || disposed) return;
            Log.Error($"Audio capture of {label} stopped", e.Exception);
            mixer.SetEnabled(input, false);
            Report(input == MixerInput.Mic ? "micStopped" : "audioStopped",
                input == MixerInput.Mic ? "The microphone stopped (unplugged or in use exclusively by another app)." : $"Capturing {label} stopped ({e.Exception.Message}).");
        };
        mixer.Reset(input);
        mixer.SetEnabled(input, true);
        recorder.StartRecording();
    }

    private void SetMicNoiseSuppression(bool on)
    {
        if (on == (micNoise is not null)) return;
        if (on)
        {
            try
            {
                micPendingCount = 0;
                micNoise = new LiveKit.Rtc.AudioProcessingModule(echoCancellation: false, noiseSuppression: true, highPassFilter: false, autoGainControl: false);
                Log.Info("Audio: microphone noise suppression on (the source is never processed).");
            }
            catch (Exception ex)
            {
                Log.Error("Microphone noise suppression is unavailable", ex);
                Report("micNoise", $"Microphone noise suppression is unavailable ({ex.Message}); the microphone is sent unprocessed.");
            }
        }
        else
        {
            var old = micNoise;
            micNoise = null;
            old?.Dispose();
        }
    }

    /// <summary>A108: the mic in 10 ms frames through WebRTC noise suppression (in place), then into the mixer.</summary>
    private void WriteMicSuppressed(LiveKit.Rtc.AudioProcessingModule apm, ReadOnlySpan<float> samples)
    {
        while (samples.Length > 0)
        {
            var take = Math.Min(samples.Length, micPending.Length - micPendingCount);
            samples[..take].CopyTo(micPending.AsSpan(micPendingCount));
            micPendingCount += take;
            samples = samples[take..];
            if (micPendingCount < micPending.Length) continue;
            micPendingCount = 0;
            try
            {
                var frame = LiveKit.Rtc.AudioFrame.Create(AudioLimits.SampleRate, AudioLimits.Channels, AudioLimits.FrameSamples / AudioLimits.Channels);
                var data = frame.DataMutable;
                for (var i = 0; i < micPending.Length; i++) data[i] = (short)Math.Clamp(micPending[i] * 32767f, -32768f, 32767f);
                apm.ProcessStream(frame);
                for (var i = 0; i < micPending.Length; i++) micPending[i] = data[i] / 32768f;
            }
            catch (ObjectDisposedException) { } // turned off meanwhile: send it as it is
            catch (Exception ex)
            {
                Log.Warn($"Microphone noise suppression failed on a frame: {ex.Message}");
            }
            mixer.Write(MixerInput.Mic, micPending);
        }
    }

    private async Task StopRecorderAsync(MixerInput input)
    {
        var recorder = input == MixerInput.Source ? sourceRecorder : micRecorder;
        if (input == MixerInput.Source) sourceRecorder = null; else micRecorder = null;
        mixer.SetEnabled(input, false);
        if (recorder is null) return;
        try
        {
            if (recorder.CaptureState != NAudio.Wave.CaptureState.Stopped) recorder.StopRecording();
            await recorder.DisposeAsync();
        }
        catch (Exception ex)
        {
            Log.Warn($"Stopping an audio recorder failed: {ex.Message}");
        }
    }

    /// <summary>Paces the mixer at 10 ms frames off the QPC clock; catches up after late wake-ups.</summary>
    private void MixLoop()
    {
        var frame = new float[AudioLimits.FrameSamples];
        var clock = Stopwatch.StartNew();
        long mixed = 0;
        while (!stop.IsCancellationRequested)
        {
            var due = (long)(clock.Elapsed.TotalMilliseconds / AudioLimits.FrameMs);
            if (due - mixed > 50) mixed = due - 1; // stalled for > 0.5 s: don't burst-mix stale time
            while (mixed < due)
            {
                mixer.MixNext(frame);
                Broadcaster?.OnAudio(frame);
                mixed++;
            }
            stop.Token.WaitHandle.WaitOne(3);
        }
    }

    public AudioLevels TakeLevels(double videoLatencyMs)
    {
        var (source, mic, mix, counters) = mixer.TakeLevels();
        long count;
        double sum;
        lock (latencyGate)
        {
            (count, sum) = (latencyCount, latencySumMs);
            latencyCount = 0;
            latencySumMs = 0;
        }
        return new AudioLevels(sessionId, source, mic, mix, count > 0 ? sum / count : 0, videoLatencyMs,
            counters.Underruns, counters.Resyncs, counters.ClippedSamples);
    }

    public bool TryTakeProblem(out (string Code, string Message) problem) => problems.TryDequeue(out problem);

    private void Report(string code, string message)
    {
        if (problems.Count < 16) problems.Enqueue((code, message.Length > IpcConstants.MaxStringLength ? message[..IpcConstants.MaxStringLength] : message));
    }

    private static long Now100ns() => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    public async ValueTask DisposeAsync()
    {
        await applyLock.WaitAsync();
        try
        {
            if (disposed) return;
            disposed = true;
            await StopRecorderAsync(MixerInput.Source);
            await StopRecorderAsync(MixerInput.Mic);
            SetMicNoiseSuppression(false);
            stop.Cancel();
        }
        finally
        {
            applyLock.Release();
        }
        mixThread.Join(500);
        stop.Dispose();
    }
}
