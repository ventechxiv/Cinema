using System.Text.Json.Serialization;
using Cinema.Shared.Audio;
using Cinema.Shared.Capture;
using Cinema.Shared.Live;
using Cinema.Shared.Player;

namespace Cinema.Shared.Ipc;

/// <summary>
/// Messages exchanged between Cinema.Plugin (pipe server, inside FFXIV) and
/// Cinema.Capture (companion process, pipe client). Every message is treated as
/// untrusted input by the receiver and passed through <see cref="IpcValidator"/>.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Hello), "hello")]
[JsonDerivedType(typeof(Welcome), "welcome")]
[JsonDerivedType(typeof(ListSources), "listSources")]
[JsonDerivedType(typeof(SourceList), "sourceList")]
[JsonDerivedType(typeof(StartCapture), "startCapture")]
[JsonDerivedType(typeof(UpdateCaptureOptions), "updateCaptureOptions")]
[JsonDerivedType(typeof(StopCapture), "stopCapture")]
[JsonDerivedType(typeof(CaptureSurface), "captureSurface")]
[JsonDerivedType(typeof(CaptureStopped), "captureStopped")]
[JsonDerivedType(typeof(CaptureStats), "captureStats")]
[JsonDerivedType(typeof(ListAudioSources), "listAudioSources")]
[JsonDerivedType(typeof(AudioSourceList), "audioSourceList")]
[JsonDerivedType(typeof(AudioLevels), "audioLevels")]
[JsonDerivedType(typeof(StartLive), "startLive")]
[JsonDerivedType(typeof(UpdateLive), "updateLive")]
[JsonDerivedType(typeof(StopLive), "stopLive")]
[JsonDerivedType(typeof(LiveStatus), "liveStatus")]
[JsonDerivedType(typeof(StartWatch), "startWatch")]
[JsonDerivedType(typeof(SetWatchVolume), "setWatchVolume")]
[JsonDerivedType(typeof(StopWatch), "stopWatch")]
[JsonDerivedType(typeof(WatchStatus), "watchStatus")]
[JsonDerivedType(typeof(WatchSurface), "watchSurface")]
[JsonDerivedType(typeof(UseFrameMemory), "useFrameMemory")]
[JsonDerivedType(typeof(UseCaptureFrameMemory), "useCaptureFrameMemory")]
[JsonDerivedType(typeof(IpcError), "error")]
[JsonDerivedType(typeof(Shutdown), "shutdown")]
[JsonDerivedType(typeof(HostPrepare), "hostPrepare")]
[JsonDerivedType(typeof(HostAllowFirewall), "hostAllowFirewall")]
[JsonDerivedType(typeof(HostStart), "hostStart")]
[JsonDerivedType(typeof(HostStop), "hostStop")]
[JsonDerivedType(typeof(HostStatus), "hostStatus")]
[JsonDerivedType(typeof(RoomCodeOpen), "roomCodeOpen")]
[JsonDerivedType(typeof(RoomCodeClose), "roomCodeClose")]
[JsonDerivedType(typeof(RoomCodeStatus), "roomCodeStatus")]
[JsonDerivedType(typeof(RoomBans), "roomBans")]
[JsonDerivedType(typeof(RemoveGuest), "removeGuest")]
[JsonDerivedType(typeof(GuestRemoved), "guestRemoved")]
[JsonDerivedType(typeof(StartAudioOnly), "startAudioOnly")]
[JsonDerivedType(typeof(UpdateAudioOnly), "updateAudioOnly")]
[JsonDerivedType(typeof(StopAudioOnly), "stopAudioOnly")]
[JsonDerivedType(typeof(AudioOnlyStarted), "audioOnlyStarted")]
[JsonDerivedType(typeof(AudioOnlyStopped), "audioOnlyStopped")]
[JsonDerivedType(typeof(WatchPlayer), "watchPlayer")]
[JsonDerivedType(typeof(PlayerStatus), "playerStatus")]
[JsonDerivedType(typeof(PlayerCommand), "playerCommand")]
[JsonDerivedType(typeof(PlayerCommandResult), "playerCommandResult")]
public abstract record IpcMessage;

/// <summary>Companion → plugin. First message; proves the companion was launched by this plugin instance.</summary>
public sealed record Hello(int ProtocolVersion, string Token, int ProcessId) : IpcMessage;

/// <summary>Plugin → companion. Sent after a valid <see cref="Hello"/>. AdapterLuid selects the GPU the game renders on (0 = default).</summary>
public sealed record Welcome(int ProtocolVersion, long AdapterLuid) : IpcMessage;

/// <summary>Plugin → companion. Ask for monitors and windows that can be captured.</summary>
public sealed record ListSources : IpcMessage;

/// <summary>Companion → plugin.</summary>
public sealed record SourceList(IReadOnlyList<CaptureSourceInfo> Sources) : IpcMessage;

/// <summary>Plugin → companion. Only ever sent after the user explicitly picked a source and consented. SessionId is chosen by the plugin and echoed on every capture message so stale messages from an earlier session are ignored.</summary>
public sealed record StartCapture(int SessionId, string SourceId, CaptureOptions Options) : IpcMessage;

/// <summary>Plugin → companion. Change cursor/region/fps without restarting the capture session.</summary>
public sealed record UpdateCaptureOptions(CaptureOptions Options) : IpcMessage;

/// <summary>Plugin → companion.</summary>
public sealed record StopCapture : IpcMessage;

/// <summary>
/// Companion → plugin. The capture is writing into a named, keyed-mutex shared D3D11 texture
/// (BGRA8). A new generation is announced whenever the texture is recreated (source resized,
/// region changed, device lost).
/// </summary>
/// <param name="SharedHandle">The texture's NT handle in the companion process, for the plugin to duplicate when opening by name fails (A69).</param>
/// <param name="MemoryName">Set when pictures come through shared memory instead (A70; see <see cref="FrameMemory"/>).</param>
public sealed record CaptureSurface(int SessionId, string SourceId, string SharedTextureName, int Width, int Height, int Generation, long SharedHandle = 0, string? MemoryName = null) : IpcMessage;

/// <summary>Companion → plugin. SessionId is null for an emergency stop that arrives while nothing was capturing.</summary>
public sealed record CaptureStopped(int? SessionId, StopReason Reason, string? Detail) : IpcMessage;

/// <summary>Companion → plugin, about once per second while capturing.</summary>
public sealed record CaptureStats(int SessionId, double SourceFps, double DeliveredFps, long FramesSkipped, long FramesDropped, double AvgCopyMs) : IpcMessage;

/// <summary>Plugin → companion. Ask for applications with audio sessions and for recording devices.</summary>
public sealed record ListAudioSources : IpcMessage;

/// <summary>Companion → plugin.</summary>
public sealed record AudioSourceList(IReadOnlyList<AudioAppInfo> Apps, IReadOnlyList<AudioDeviceInfo> Mics) : IpcMessage;

/// <summary>
/// Companion → plugin, about 15 times per second while audio is being captured. Levels are after
/// volume/mute. CaptureLatencyMs is how old audio is when it reaches the companion (from the WASAPI
/// packet timestamp); VideoLatencyMs the same for the picture, which is usually negative because
/// Windows Graphics Capture stamps a frame with the vsync it will be shown at. Both are on the QPC
/// clock; their difference is the capture-side A/V offset.
/// </summary>
public sealed record AudioLevels(
    int SessionId,
    AudioMeterReading Source,
    AudioMeterReading Mic,
    AudioMeterReading Mix,
    double CaptureLatencyMs,
    double VideoLatencyMs,
    long Underruns,
    long Resyncs,
    long ClippedSamples) : IpcMessage;

/// <summary>Companion → plugin.</summary>
public sealed record IpcError(string Code, string Message) : IpcMessage;

/// <summary>Plugin → companion. Stop everything and exit.</summary>
public sealed record Shutdown : IpcMessage;

public enum StopReason
{
    UserRequested,
    EmergencyStop,
    SourceClosed,
    DeviceLost,
    Error,
    Shutdown,
}

// ---------------- Phase 4: live broadcasting and watching ----------------

/// <summary>
/// Plugin → companion. Publish the running capture (<paramref name="CaptureSessionId"/>) to a LiveKit
/// room. Only sent after the user consented to going live. <paramref name="Region"/> is the crop viewers
/// get; it is changed only through <see cref="UpdateLive"/>, never by the local region editor, so
/// viewers keep the previous crop while the user edits it. The access token is never stored by the companion.
/// </summary>
/// <param name="MediaSessionId">A110: the media session it publishes: a screen capture (<see cref="LiveMode.Video"/>) or an
/// audio-only session (<see cref="LiveMode.AudioOnly"/>; then <paramref name="Video"/> and <paramref name="Region"/> are ignored).</param>
/// <param name="AudioBitrateKbps">A108: Opus maximum bitrate for audio-only broadcasts (Radio presets); 0 for video broadcasts,
/// which use <see cref="Cinema.Shared.Audio.BroadcastAudio"/>.</param>
/// <param name="AudioRed">A121: redundant audio (RED) for audio-only broadcasts. Video broadcasts ignore it (always on, A114).</param>
public sealed record StartLive(int LiveId, int MediaSessionId, string ServerUrl, string AccessToken,
    LiveVideoSettings Video, CaptureRegion? Region, bool Audio, LiveMode Mode = LiveMode.Video, int AudioBitrateKbps = 0, bool AudioRed = true) : IpcMessage;

/// <summary>A110: what a broadcast publishes.</summary>
public enum LiveMode
{
    /// <summary>A screen capture with its sound.</summary>
    Video,
    /// <summary>Radio: sound only, no picture, no encoder.</summary>
    AudioOnly,
}

/// <summary>Plugin → companion. New crop for viewers (null = whole source).</summary>
public sealed record UpdateLive(int LiveId, CaptureRegion? Region) : IpcMessage;

/// <summary>Plugin → companion. Stop publishing and leave the room.</summary>
public sealed record StopLive(int LiveId) : IpcMessage;

/// <summary>Companion → plugin, on every state change and about once per second while live.</summary>
/// <param name="ViewerNames">The display names of the others in the room, sorted, at most <see cref="LiveLimits.MaxListedViewers"/>.</param>
/// <param name="AudioKbps">A108: audio sent over the last stats interval, in kbps (0 when unknown).</param>
/// <param name="ViewerIds">A167: the server's id for each of <paramref name="ViewerNames"/>, in the same order ("" = can't be removed).</param>
public sealed record LiveStatus(int LiveId, LiveState State, string? Detail, int Viewers, double SentFps, int Width, int Height,
    string? Encoder = null, IReadOnlyList<string>? ViewerNames = null, int AudioKbps = 0,
    IReadOnlyList<string>? ViewerIds = null) : IpcMessage;

/// <summary>Plugin → companion. Join a room as a viewer.</summary>
public sealed record StartWatch(int WatchId, string ServerUrl, string AccessToken, float Volume, bool Muted) : IpcMessage;

/// <summary>Plugin → companion.</summary>
public sealed record SetWatchVolume(int WatchId, float Volume, bool Muted) : IpcMessage;

/// <summary>Plugin → companion. Leave the room.</summary>
public sealed record StopWatch(int WatchId) : IpcMessage;

/// <summary>Companion → plugin, on every state change and about once per second while watching.</summary>
/// <param name="ViewerNames">A80: everyone in the room who is not broadcasting, by the names they chose (the viewer itself included), sorted.</param>
/// <param name="HasVideo">A108: the broadcaster publishes a picture (false for Radio: "Listening").</param>
/// <param name="AudioKbps">A108: audio received over the last stats interval, in kbps.</param>
/// <param name="AudioConcealedPercent">A108: share of received audio the decoder had to make up (lost or late packets).</param>
public sealed record WatchStatus(int WatchId, LiveState State, string? Detail, string? Broadcaster, double Fps, bool HasAudio, IReadOnlyList<string>? ViewerNames = null,
    bool HasVideo = true, int AudioKbps = 0, double AudioConcealedPercent = 0) : IpcMessage;

/// <summary>Companion → plugin. The broadcast being watched is written into this shared texture (same protocol as <see cref="CaptureSurface"/>).</summary>
/// <param name="SharedHandle">As <see cref="CaptureSurface.SharedHandle"/>.</param>
/// <param name="MemoryName">As <see cref="CaptureSurface.MemoryName"/>.</param>
public sealed record WatchSurface(int WatchId, string SharedTextureName, int Width, int Height, int Generation, long SharedHandle = 0, string? MemoryName = null) : IpcMessage;

/// <summary>Plugin → companion: this PC's game can't open shared textures; send this watch's pictures through shared memory (A70).</summary>
public sealed record UseFrameMemory(int WatchId) : IpcMessage;

/// <summary>Plugin → companion: as <see cref="UseFrameMemory"/>, for the local capture preview; applies to later capture sessions too (A71).</summary>
public sealed record UseCaptureFrameMemory(int SessionId) : IpcMessage;

// ---------------- Easy hosting (A76) ----------------

/// <summary>Plugin → companion: download and check the server programs and make this PC's server keys (once).</summary>
public sealed record HostPrepare : IpcMessage;

/// <summary>Plugin → companion: add the firewall rules (Windows asks the player once for permission).</summary>
public sealed record HostAllowFirewall : IpcMessage;

/// <summary>Plugin → companion: open the router ports, start the server and get its certificate.</summary>
public sealed record HostStart : IpcMessage;

/// <summary>Plugin → companion: stop the server and close the router ports.</summary>
public sealed record HostStop : IpcMessage;

public enum HostState
{
    NotSetUp,
    Preparing,
    Ready,
    Starting,
    Running,
    Stopping,
    Failed,
}

/// <summary>Companion → plugin: where hosting stands.</summary>
/// <param name="PublicUrl">wss://&lt;public IP&gt; while running: what invites point at.</param>
/// <param name="Percent">Download progress while preparing, else -1.</param>
/// <param name="FirewallReady">The firewall rules for the current programs exist.</param>
/// <param name="Prepared">The programs are installed and checked, and the keys exist.</param>
public sealed record HostStatus(HostState State, string? Detail, string? PublicUrl, int Percent, bool FirewallReady, bool Prepared = false) : IpcMessage;

// ---------------- Room codes (A81) ----------------

/// <summary>
/// Plugin → companion: answer room-code joins for this room (on 127.0.0.1, reached through Caddy's
/// /cinema/join). The keys sign the joiners' watch-only tokens; they never leave this PC.
/// </summary>
public sealed record RoomCodeOpen(string Room, string Password, string ApiKey, string ApiSecret) : IpcMessage;

/// <summary>Plugin → companion: stop answering room-code joins.</summary>
public sealed record RoomCodeClose : IpcMessage;

/// <summary>Companion → plugin: whether joins are answered, and the last joiner's name.</summary>
public sealed record RoomCodeStatus(bool Open, string? Detail, int Joined, string? LastJoiner) : IpcMessage;

// ---------------- Removing and banning guests (A167) ----------------

/// <summary>Plugin → companion: the host's ban list: salted fingerprints only (<see cref="Cinema.Shared.Live.GuestBans"/>).</summary>
public sealed record RoomBans(string Salt, IReadOnlyList<string> Keys) : IpcMessage;

/// <summary>Plugin → companion: take this guest out of the room being broadcast to, and with <paramref name="Ban"/> keep them out.</summary>
public sealed record RemoveGuest(int LiveId, string Identity, string Name, bool Ban) : IpcMessage;

/// <summary>
/// Companion → plugin: what came of a <see cref="RemoveGuest"/>. A ban is confirmed at once (no problem: save it); if taking them
/// out then fails, a second one says why (A169).
/// </summary>
/// <param name="Problem">Null when they are out of the room, otherwise why not.</param>
/// <param name="BanKeys">For a ban: the fingerprints to save.</param>
/// <param name="PassOnly">For a ban: only their pass is known (an invite, or a room-code pass from before the companion restarted), so a room code could still let them in.</param>
public sealed record GuestRemoved(string Name, bool Ban, string? Problem, IReadOnlyList<string> BanKeys, bool PassOnly) : IpcMessage;

// ---------------- Audio-only sessions (A110, Radio) ----------------

/// <summary>
/// Plugin → companion. Capture sound without a screen: desktop audio (always without FFXIV and KittyCast),
/// one application, and/or the microphone. Only sent after the user picked a source and confirmed (and, for the
/// microphone, confirmed it separately). Starting one ends a running screen capture (one media session at a time).
/// </summary>
public sealed record StartAudioOnly(int SessionId, AudioOptions Audio) : IpcMessage;

/// <summary>Plugin → companion. New volumes, mic or talk-over settings for the running audio-only session.</summary>
public sealed record UpdateAudioOnly(int SessionId, AudioOptions Audio) : IpcMessage;

/// <summary>Plugin → companion. Ignored unless <paramref name="SessionId"/> is the running session.</summary>
public sealed record StopAudioOnly(int SessionId) : IpcMessage;

/// <summary>Companion → plugin. The audio-only session is recording.</summary>
public sealed record AudioOnlyStarted(int SessionId) : IpcMessage;

/// <summary>Companion → plugin. SessionId is null for an emergency stop while no audio-only session ran.</summary>
public sealed record AudioOnlyStopped(int? SessionId, StopReason Reason, string? Detail) : IpcMessage;

/// <summary>A129, plugin → companion. Report the media app to control and its changes (On), or stop looking at media apps (off).</summary>
/// <param name="ChosenId">The app the player picked from the list, or null for automatic.</param>
public sealed record WatchPlayer(bool On, string? ChosenId) : IpcMessage;

/// <summary>A129, companion → plugin. The media app the buttons act on. Stays on this PC.</summary>
/// <param name="Available">False: no app has media controls (or this is Wine/Proton), and everything else is empty.</param>
/// <param name="Captured">The app is the one being captured.</param>
/// <param name="Apps">Every app with media controls, to choose from.</param>
public sealed record PlayerStatus(bool Available, string? AppId, string? AppName, bool Captured, PlayerPlayState State,
    bool CanPlay, bool CanPause, bool CanNext, bool CanPrevious, string? Title, string? Artist, IReadOnlyList<PlayerApp> Apps) : IpcMessage
{
    public static PlayerStatus None { get; } = new(false, null, null, false, PlayerPlayState.Stopped, false, false, false, false, null, null, []);
}

/// <summary>A129, plugin → companion. Sent only for the local player's own click or command.</summary>
public sealed record PlayerCommand(int CommandId, PlayerButton Button, string? ChosenId) : IpcMessage;

/// <summary>A129, companion → plugin. Whether the app took the command.</summary>
public sealed record PlayerCommandResult(int CommandId, bool Ok, string? Detail) : IpcMessage;
