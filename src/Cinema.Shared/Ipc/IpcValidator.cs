using System.Security.Cryptography;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Cinema.Shared.Player;

namespace Cinema.Shared.Ipc;

/// <summary>Structural validation of IPC messages. Returns an error string, or null if valid.</summary>
public static class IpcValidator
{
    public static string? Validate(IpcMessage message) => message switch
    {
        Hello h => h.ProtocolVersion <= 0 ? "protocolVersion"
            : !IsToken(h.Token) ? "token"
            : h.ProcessId <= 0 ? "processId" : null,
        Welcome w => w.ProtocolVersion <= 0 ? "protocolVersion" : null,
        SourceList s => ValidateSources(s.Sources),
        StartCapture s => s.SessionId <= 0 ? "sessionId" : !IsSourceId(s.SourceId) ? "sourceId" : ValidateOptions(s.Options),
        UpdateCaptureOptions u => ValidateOptions(u.Options),
        CaptureSurface c => c.SessionId <= 0 ? "sessionId" : !IsSourceId(c.SourceId) ? "sourceId"
            : !IsTextureName(c.SharedTextureName) ? "sharedTextureName"
            : !IsDimension(c.Width) || !IsDimension(c.Height) ? "size"
            : c.Generation < 0 ? "generation" : !IsNameOrNull(c.MemoryName) ? "memoryName" : null,
        CaptureStopped c => c.SessionId is <= 0 ? "sessionId" : !Enum.IsDefined(c.Reason) ? "reason" : !IsShortOrNull(c.Detail) ? "detail" : null,
        CaptureStats s => s.SessionId <= 0 ? "sessionId" : !IsFinite(s.SourceFps, s.DeliveredFps, s.AvgCopyMs) || s.FramesSkipped < 0 || s.FramesDropped < 0 ? "stats" : null,
        IpcError e => !IsShort(e.Code) || !IsShortOrNull(e.Message) ? "error" : null,
        ListSources or StopCapture or Shutdown => null,
        HostPrepare or HostAllowFirewall or HostStart or HostStop or RoomCodeClose => null,
        RoomCodeOpen r => !LiveText.IsRoomName(r.Room) ? "room" : !Cinema.Shared.Live.RoomCode.IsPassword(r.Password) ? "password"
            : r.ApiKey is not { Length: > 0 and <= 128 } ? "apiKey" : r.ApiSecret is not { Length: > 0 and <= 256 } ? "apiSecret" : null,
        RoomCodeStatus r => !IsShortOrNull(r.Detail) ? "detail" : r.Joined < 0 ? "joined" : r.LastJoiner is not null && !LiveText.IsDisplayName(r.LastJoiner) ? "lastJoiner" : null,
        HostStatus h => !Enum.IsDefined(h.State) ? "state" : !IsShortOrNull(h.Detail) ? "detail" : h.Percent is < -1 or > 100 ? "percent"
            : h.PublicUrl is not null && !Cinema.Shared.Live.LiveText.IsServerUrl(h.PublicUrl, out _) ? "publicUrl" : null,
        ListAudioSources => null,
        AudioSourceList a => ValidateAudioSources(a),
        AudioLevels l => l.SessionId <= 0 ? "sessionId"
            : !IsMeter(l.Source) || !IsMeter(l.Mic) || !IsMeter(l.Mix) ? "meter"
            : !IsFinite(l.CaptureLatencyMs) || !double.IsFinite(l.VideoLatencyMs) || l.VideoLatencyMs is < -1_000 or > 10_000 || l.Underruns < 0 || l.Resyncs < 0 || l.ClippedSamples < 0 ? "levels" : null,
        StartLive s => s.LiveId <= 0 ? "liveId" : s.MediaSessionId <= 0 ? "sessionId"
            : !IsServerUrl(s.ServerUrl) ? "serverUrl" : !DevToken.LooksLikeToken(s.AccessToken) ? "accessToken"
            : !Enum.IsDefined(s.Mode) ? "mode"
            : s.Mode == LiveMode.AudioOnly
                ? (!s.Audio ? "audio" : s.AudioBitrateKbps is < Cinema.Shared.Audio.RadioAudio.MinBitrateKbps or > Cinema.Shared.Audio.RadioAudio.MaxBitrateKbps ? "audioBitrate" : null)
                : s.AudioBitrateKbps != 0 ? "audioBitrate" : ValidateVideo(s.Video) ?? ValidateRegion(s.Region),
        UpdateLive u => u.LiveId <= 0 ? "liveId" : ValidateRegion(u.Region),
        StopLive s => s.LiveId <= 0 ? "liveId" : null,
        LiveStatus s => s.LiveId <= 0 ? "liveId" : !Enum.IsDefined(s.State) ? "state" : !IsShortOrNull(s.Detail) ? "detail" : !IsShortOrNull(s.Encoder) ? "encoder"
            : s.Viewers is < 0 or > LiveLimits.MaxViewers || !IsFinite(s.SentFps) || s.SentFps > 1000 ? "stats"
            : s.Width is < 0 or > CaptureLimits.MaxDimension || s.Height is < 0 or > CaptureLimits.MaxDimension ? "size"
            : s.ViewerNames is { } names && (names.Count > LiveLimits.MaxListedViewers || names.Any(n => !LiveText.IsDisplayName(n))) ? "viewerNames"
            : s.ViewerIds is { } ids && (ids.Count != (s.ViewerNames?.Count ?? 0) || ids.Any(i => i != "" && !GuestBans.IsIdentity(i))) ? "viewerIds"
            : s.AudioKbps is < 0 or > 10_000 ? "audioKbps" : null,
        RoomBans b => !GuestBans.IsHex(b.Salt) ? "salt" : b.Keys is null || b.Keys.Count > GuestBans.MaxKeys || b.Keys.Any(k => !GuestBans.IsHex(k)) ? "keys" : null,
        RemoveGuest r => r.LiveId <= 0 ? "liveId" : !GuestBans.IsIdentity(r.Identity) ? "identity" : !LiveText.IsDisplayName(r.Name) ? "name" : null,
        GuestRemoved g => !LiveText.IsDisplayName(g.Name) ? "name" : !IsShortOrNull(g.Problem) ? "problem"
            : g.BanKeys is null || g.BanKeys.Count > GuestBans.KeysPerGuest || g.BanKeys.Any(k => !GuestBans.IsHex(k)) || g.Ban != (g.BanKeys.Count > 0) ? "banKeys" : null,
        StartWatch s => s.WatchId <= 0 ? "watchId" : !IsServerUrl(s.ServerUrl) ? "serverUrl"
            : !DevToken.LooksLikeToken(s.AccessToken) ? "accessToken" : !IsVolume(s.Volume) ? "volume" : null,
        SetWatchVolume v => v.WatchId <= 0 ? "watchId" : !IsVolume(v.Volume) ? "volume" : null,
        StopWatch s => s.WatchId <= 0 ? "watchId" : null,
        WatchStatus s => s.WatchId <= 0 ? "watchId" : !Enum.IsDefined(s.State) ? "state" : !IsShortOrNull(s.Detail) ? "detail"
            : s.Broadcaster is { Length: > LiveLimits.MaxNameLength * 4 } ? "broadcaster" : !IsFinite(s.Fps) || s.Fps > 1000 ? "fps"
            : s.ViewerNames is { } watchNames && (watchNames.Count > LiveLimits.MaxListedViewers || watchNames.Any(n => !LiveText.IsDisplayName(n))) ? "viewerNames"
            : s.AudioKbps is < 0 or > 10_000 || !double.IsFinite(s.AudioConcealedPercent) || s.AudioConcealedPercent is < 0 or > 100 ? "audioStats" : null,
        WatchSurface w => w.WatchId <= 0 ? "watchId" : !IsTextureName(w.SharedTextureName) ? "sharedTextureName"
            : !IsDimension(w.Width) || !IsDimension(w.Height) ? "size" : w.Generation < 0 ? "generation" : !IsNameOrNull(w.MemoryName) ? "memoryName" : null,
        UseFrameMemory u => u.WatchId <= 0 ? "watchId" : null,
        UseCaptureFrameMemory u => u.SessionId <= 0 ? "sessionId" : null,
        StartAudioOnly s => s.SessionId <= 0 ? "sessionId" : ValidateAudioOnly(s.Audio),
        UpdateAudioOnly u => u.SessionId <= 0 ? "sessionId" : ValidateAudioOnly(u.Audio),
        StopAudioOnly s => s.SessionId <= 0 ? "sessionId" : null,
        AudioOnlyStarted s => s.SessionId <= 0 ? "sessionId" : null,
        AudioOnlyStopped s => s.SessionId is <= 0 ? "sessionId" : !Enum.IsDefined(s.Reason) ? "reason" : !IsShortOrNull(s.Detail) ? "detail" : null,
        WatchPlayer w => IsAppIdOrNull(w.ChosenId) ? null : "chosenId",
        PlayerCommand c => c.CommandId <= 0 ? "commandId" : !Enum.IsDefined(c.Button) ? "button" : IsAppIdOrNull(c.ChosenId) ? null : "chosenId",
        PlayerCommandResult r => r.CommandId <= 0 ? "commandId" : IsShortOrNull(r.Detail) ? null : "detail",
        PlayerStatus p => ValidatePlayer(p),
        _ => "unknown message",
    };

    private static bool IsAppIdOrNull(string? id) => id is null || PlayerLimits.IsAppId(id);

    private static bool IsAppName(string? name) => name is { Length: > 0 } && PlayerText.IsClean(name, PlayerLimits.MaxNameLength);

    private static string? ValidatePlayer(PlayerStatus p)
    {
        if (!Enum.IsDefined(p.State)) return "state";
        if (p.Apps is null || p.Apps.Count > PlayerLimits.MaxApps || p.Apps.Any(a => a is null || !PlayerLimits.IsAppId(a.Id) || !IsAppName(a.Name))) return "apps";
        if (!PlayerText.IsClean(p.Title, PlayerLimits.MaxTextLength) || !PlayerText.IsClean(p.Artist, PlayerLimits.MaxTextLength)) return "track";
        if (p.Available) return PlayerLimits.IsAppId(p.AppId) && IsAppName(p.AppName) ? null : "app";
        return p.AppId is not null || p.AppName is not null || p.Title is not null || p.Artist is not null || p.Apps.Count > 0
            || p.Captured || p.CanPlay || p.CanPause || p.CanNext || p.CanPrevious ? "unavailable" : null;
    }

    private static bool IsServerUrl(string? url) => LiveText.IsServerUrl(url, out _);

    private static string? ValidateVideo(LiveVideoSettings? v) =>
        v is null ? "video"
        : !IsDimension(v.MaxWidth) || !IsDimension(v.MaxHeight) ? "videoSize"
        : v.Fps is < CaptureLimits.MinFps or > CaptureLimits.MaxFps ? "videoFps"
        : v.BitrateKbps is < LiveLimits.MinBitrateKbps or > LiveLimits.MaxBitrateKbps ? "videoBitrate" : null;

    private static string? ValidateRegion(CaptureRegion? r) =>
        r is { } x && (x.X < 0 || x.Y < 0 || x.Width < CaptureLimits.MinDimension || x.Height < CaptureLimits.MinDimension
                       || x.Width > CaptureLimits.MaxDimension || x.Height > CaptureLimits.MaxDimension) ? "region" : null;

    public static string? ValidateOptions(CaptureOptions? o)
    {
        if (o is null) return "options";
        if (o.MaxFps is < CaptureLimits.MinFps or > CaptureLimits.MaxFps) return "maxFps";
        if (o.Region is { } r && (r.X < 0 || r.Y < 0 || r.Width < CaptureLimits.MinDimension || r.Height < CaptureLimits.MinDimension
                                  || r.Width > CaptureLimits.MaxDimension || r.Height > CaptureLimits.MaxDimension))
            return "region";
        return ValidateAudio(o.Audio);
    }

    public static string? ValidateAudio(AudioOptions? a)
    {
        if (a is null) return null;
        if (!Enum.IsDefined(a.Mode)) return "audioMode";
        if (a.Mode == AudioCaptureMode.Application ? a.ProcessId <= 0 : a.ProcessId != 0) return "audioProcess";
        if (!IsVolume(a.Volume) || !IsVolume(a.MicVolume)) return "audioVolume";
        if (a.MicDeviceId is not null && !IsDeviceId(a.MicDeviceId)) return "micDevice";
        if (!float.IsFinite(a.TalkOverDepthDb) || a.TalkOverDepthDb is < Ducker.MinDepthDb or > Ducker.MaxDepthDb) return "talkOver";
        return null;
    }

    /// <summary>A110: an audio-only session records something, and never "the captured window's app" (there is no window).</summary>
    public static string? ValidateAudioOnly(AudioOptions? a) =>
        a is null ? "audio" : a.IsSilent ? "audioSilent" : a.Mode == AudioCaptureMode.CapturedWindow ? "audioMode" : ValidateAudio(a);

    private static string? ValidateAudioSources(AudioSourceList list)
    {
        if (list.Apps is null || list.Apps.Count > AudioLimits.MaxApps || list.Mics is null || list.Mics.Count > AudioLimits.MaxDevices) return "audioSources";
        foreach (var app in list.Apps)
            if (app is null || app.ProcessId <= 0 || !IsShort(app.ProcessName)) return "audioApp";
        foreach (var mic in list.Mics)
            if (mic is null || !IsDeviceId(mic.Id) || !IsShort(mic.Name)) return "audioDevice";
        return null;
    }

    /// <summary>Windows endpoint ids look like "{0.0.1.00000000}.{guid}".</summary>
    public static bool IsDeviceId(string? id) =>
        id is { Length: > 0 and <= 256 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '{' or '}' or '.' or '-' or '_');

    private static bool IsVolume(float v) => float.IsFinite(v) && v is >= 0f and <= AudioLimits.MaxVolume;

    private static bool IsMeter(AudioMeterReading? m) =>
        m is not null && float.IsFinite(m.PeakDb) && float.IsFinite(m.RmsDb)
        && m.PeakDb is >= AudioLimits.FloorDb and <= 0f && m.RmsDb is >= AudioLimits.FloorDb and <= 0f;

    private static string? ValidateSources(IReadOnlyList<CaptureSourceInfo>? sources)
    {
        if (sources is null || sources.Count > IpcConstants.MaxSources) return "sources";
        foreach (var s in sources)
        {
            if (s is null || !IsSourceId(s.Id) || !Enum.IsDefined(s.Kind) || !IsShort(s.Name) || !IsShortOrNull(s.ProcessName)
                || s.Width < 0 || s.Height < 0 || s.Width > CaptureLimits.MaxDimension * 4 || s.Height > CaptureLimits.MaxDimension * 4)
                return "source";
        }
        return null;
    }

    public static bool IsSourceId(string? id) =>
        id is { Length: > 0 and <= 64 } && (id.StartsWith("monitor:", StringComparison.Ordinal) || id.StartsWith("window:", StringComparison.Ordinal))
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_');

    /// <summary>Shared texture names are generated by the companion: "CinemaCapture_" + hex.</summary>
    private static bool IsNameOrNull(string? name) => name is null || IsTextureName(name);

    public static bool IsTextureName(string? name) =>
        name is { Length: > 14 and <= 96 } && name.StartsWith("CinemaCapture_", StringComparison.Ordinal)
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static bool IsToken(string? token) =>
        token is { Length: IpcConstants.TokenBytes * 2 } && token.All(char.IsAsciiHexDigit);

    public static bool TokensMatch(string expected, string actual) =>
        IsToken(actual) && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(expected), System.Text.Encoding.ASCII.GetBytes(actual));

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(IpcConstants.TokenBytes));

    private static bool IsDimension(int v) => v is >= CaptureLimits.MinDimension and <= CaptureLimits.MaxDimension;
    private static bool IsShort(string? s) => s is { Length: > 0 and <= IpcConstants.MaxStringLength };
    private static bool IsShortOrNull(string? s) => s is null || s.Length <= IpcConstants.MaxStringLength;
    private static bool IsFinite(params double[] values) => values.All(v => double.IsFinite(v) && v >= 0);
}
