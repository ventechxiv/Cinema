using System.Diagnostics;
using Cinema.Shared.Audio;
using NAudio.CoreAudioApi;

namespace Cinema.Capture;

/// <summary>Lists applications with audio sessions (on every active output device), open web browsers and music players, and recording devices.</summary>
internal static class AudioEnumerator
{
    public static (List<AudioAppInfo> Apps, List<AudioDeviceInfo> Mics) Enumerate(int gameProcessId)
    {
        var apps = new Dictionary<int, AudioAppInfo>();
        var mics = new List<AudioDeviceInfo>();
        using var enumerator = new MMDeviceEnumerator();

        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        using var session = sessions[i];
                        if (session.IsSystemSoundsSession) continue;
                        var pid = (int)session.GetProcessID;
                        if (pid <= 0 || pid == Environment.ProcessId) continue;
                        pid = ParentProcessId.MainProcessOf(pid);
                        var playing = session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive;
                        if (apps.TryGetValue(pid, out var existing))
                        {
                            if (playing && !existing.IsPlaying) apps[pid] = existing with { IsPlaying = true };
                            continue;
                        }
                        if (ProcessName(pid) is not { } name) continue; // exited
                        apps[pid] = new AudioAppInfo(pid, name, playing, pid == gameProcessId);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"Could not read audio sessions of an output device: {ex.Message}");
                }
            }
        }

        // A128, A132: browsers and music players have no audio session until something plays, so open ones are listed anyway.
        foreach (var name in AppNames.BrowserProcesses.Concat(AppNames.MusicPlayerProcesses))
        {
            var browser = AppNames.IsBrowser(name);
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try
                    {
                        // Helpers, and browsers kept running in the background. A music player may sit by the clock without a window.
                        if (browser && p.MainWindowHandle == 0) continue;
                        var main = ParentProcessId.MainProcessOf(p.Id);
                        apps.TryAdd(main, new AudioAppInfo(main, Trim(p.ProcessName), false, false));
                    }
                    catch (Exception)
                    {
                        // Exited while listing.
                    }
                }
            }
        }

        string? defaultMic = null;
        if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out var def))
        {
            using (def) defaultMic = def.ID;
        }
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
            {
                try
                {
                    mics.Add(new AudioDeviceInfo(device.ID, Trim(device.FriendlyName), device.ID == defaultMic));
                }
                catch (Exception ex)
                {
                    Log.Warn($"Could not read a recording device: {ex.Message}");
                }
            }
        }

        var appList = AppNames.Order(apps.Values)
            .Take(AudioLimits.MaxApps)
            .ToList();
        return (appList, mics.Take(AudioLimits.MaxDevices).ToList());
    }

    private static string? ProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return Trim(p.ProcessName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Trim(string s) => string.IsNullOrWhiteSpace(s) ? "?" : s.Length > 200 ? s[..200] : s;
}
