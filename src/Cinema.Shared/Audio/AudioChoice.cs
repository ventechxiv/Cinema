using Cinema.Shared.Capture;

namespace Cinema.Shared.Audio;

/// <summary>The user's saved audio choice (plugin side); resolved into <see cref="AudioOptions"/> per capture.</summary>
public enum AudioChoice
{
    /// <summary>No source audio.</summary>
    Off,
    /// <summary>A window source → that window's application; a monitor → desktop audio (except FFXIV).</summary>
    Automatic,
    /// <summary>Everything except FFXIV and Cinema.</summary>
    Desktop,
    /// <summary>One application, remembered by process name.</summary>
    Application,
}

/// <summary>The user's audio settings, independent of what is running right now.</summary>
public sealed record AudioPreferences(
    AudioChoice Choice,
    string? ApplicationName,
    float Volume,
    bool Muted,
    bool MicOn,
    string? MicDeviceId,
    float MicVolume,
    bool MicMuted);

public static class AudioResolver
{
    /// <summary>
    /// Turns preferences into concrete options for a source. <paramref name="problem"/> explains when
    /// the choice cannot be honoured (e.g. the chosen application isn't running), in which case source
    /// audio is off rather than silently falling back to something broader.
    /// </summary>
    public static AudioOptions Resolve(AudioPreferences p, CaptureSourceInfo? source, IReadOnlyList<AudioAppInfo> apps, out string? problem)
    {
        problem = null;
        var mode = AudioCaptureMode.Off;
        var pid = 0;
        switch (p.Choice)
        {
            case AudioChoice.Automatic:
                mode = source?.Kind == CaptureSourceKind.Window ? AudioCaptureMode.CapturedWindow : AudioCaptureMode.Desktop;
                break;
            case AudioChoice.Desktop:
                mode = AudioCaptureMode.Desktop;
                break;
            case AudioChoice.Application:
                var match = string.IsNullOrWhiteSpace(p.ApplicationName)
                    ? null
                    : apps.Where(a => string.Equals(a.ProcessName, p.ApplicationName, StringComparison.OrdinalIgnoreCase))
                          .OrderByDescending(a => a.IsPlaying)
                          .FirstOrDefault();
                if (match is null)
                {
                    problem = string.IsNullOrWhiteSpace(p.ApplicationName)
                        ? "Choose an application for audio."
                        : $"{AppNames.Label(p.ApplicationName)} isn't open or has no sound right now, so nothing would be captured from it. Open it, start its sound, then press Refresh.";
                }
                else
                {
                    mode = AudioCaptureMode.Application;
                    pid = match.ProcessId;
                }
                break;
        }
        return new AudioOptions(mode, pid, ClampVolume(p.Volume), p.Muted, p.MicOn,
            string.IsNullOrWhiteSpace(p.MicDeviceId) ? null : p.MicDeviceId, ClampVolume(p.MicVolume), p.MicMuted);
    }

    public static float ClampVolume(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, AudioLimits.MaxVolume) : 1f;

    /// <summary>Plain-language description for the consent dialog and the indicator.</summary>
    public static string Describe(AudioOptions? o, CaptureSourceInfo? source, IReadOnlyList<AudioAppInfo> apps) => (o?.Mode ?? AudioCaptureMode.Off) switch
    {
        AudioCaptureMode.Desktop => "everything your PC plays except FFXIV",
        AudioCaptureMode.CapturedWindow => $"audio from {source?.ProcessName ?? "the captured window"}",
        AudioCaptureMode.Application => $"audio from {(apps.FirstOrDefault(a => a.ProcessId == o!.ProcessId) is { } app ? AppNames.Label(app.ProcessName) : "the chosen application")}",
        _ => "no audio",
    };
}
