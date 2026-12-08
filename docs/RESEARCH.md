# Phase 0 — Research findings (2026-12-06)

Sources were read on 2026-12-06. Anything marked *unverified* was not confirmed from source code.

## Reference projects

| Project | Where it actually is | Licence | Status |
|---|---|---|---|
| Aetherphone (incl. MogCast) | `github.com/XeldarAlz/FFXIV-Aetherphone` returns **404**. Source is on GitLab: `gitlab.com/aetherphone/ffxiv-aetherphone` (branch `dev`; `main` returned 404) | **AGPL-3.0-or-later** (LICENSE.md, `Directory.Build.props`) | Active, v1.5.0.1, Dalamud.NET.Sdk 15.0.0, .NET 10 |
| AlphaChannel | `github.com/Voudi/AlphaChannel` returns **404** (deleted, renamed or private). Aetherphone states its video engine is ported from it | **GPL-3.0-or-later** (per Aetherphone's THIRD-PARTY-NOTICES) | Not reachable |

### What MogCast is — and is not

MogCast is a **synchronized watch party**, not screen sharing: every party member plays the same
YouTube/Twitch/etc. link or local file *locally* (yt-dlp + libmpv), and a control channel syncs
pause/seek/skip. No video is relayed between players. So MogCast is a reference for Cinema Theater
(Phase 7) and world-space screens (Phase 3), but **not** for live broadcasting, which Cinema has to
design itself.

### How MogCast draws video in the world (from `src/Aetherphone/Core/Video/ScreenPainter.cs`)

- libmpv renders in software on its own thread; frames are uploaded into one D3D11 texture on the
  game's render thread (via its `DxHandler`, *internals unverified*).
- The screen is a **real 3D draw**, not an ImGui overlay: a runtime-compiled HLSL (vs_4_0/ps_4_0)
  curved quad (24 segments, triangle strip) drawn into the game's back buffer on Present.
- View matrix from the game camera (`CameraManager.GetActiveCamera`, `SceneCamera`); projection
  hand-built as reversed-Z perspective from the render camera's FoV/aspect/near/far.
- **Occlusion:** samples the game's scene depth as an SRV and `discard`s pixels behind geometry;
  falls back to binding the game's depth-stencil view with `GreaterEqual`; hides the screen when
  dynamic resolution makes depth unusable. It also discards pixels under visible game UI windows
  (up to 64 rectangles read from `RaptureAtkUnitManager`).
- Pipeline state is saved/restored around the draw. Back faces are flat grey.
- Audio: mpv plays it; volume fades with distance (no panning found). Sync: speed nudges up to 5 %,
  seek beyond 3 s drift.

### Licensing conclusion

Both references are (A)GPL. Copying or porting their code would make Cinema (A)GPL. **Cinema
reuses no code from either.** The *techniques* above (camera-matrix projection, depth-buffer
discard, UI-rect masking, drift correction by playback-rate nudging) are ideas, not code, and are
implemented independently. Before any Phase 3 work, re-read this note: do not open their source
while writing the equivalent Cinema file.

## Dalamud / game APIs (verified against the installed dev Dalamud, API 15)

- `IUiBuilder.DeviceHandle` → the game's `ID3D11Device*`. `IUiBuilder.Draw` runs on the render thread.
- `ImTextureID(void*)` accepts a raw `ID3D11ShaderResourceView*` — a plugin-owned SRV can be drawn by ImGui.
- `ITextureProvider.CreateEmpty / CreateFromRaw / ConvertToKernelTexture` exist (CPU-upload path, not used).
- `TerraFX.Interop.Windows` 10.0.26100.5 ships with Dalamud; the plugin references that copy.
- XIVLauncher ships its own .NET runtime **including Microsoft.WindowsDesktop.App 10.0.14**
  (`%APPDATA%\XIVLauncher\runtime`), so the companion runs on it with no separate install.

## Capture, audio, streaming libraries

| Need | Choice | Licence | Notes |
|---|---|---|---|
| Video capture | Windows Graphics Capture via CsWinRT projection (`net10.0-windows10.0.19041.0`) + raw COM interop | Windows SDK | Monitor + window, cursor toggle (19041+). Yellow capture border stays on (privacy). |
| D3D11 / DXGI | TerraFX.Interop.Windows 10.0.26100.5 | MIT | Same version Dalamud ships. |
| Audio capture (Phase 2) | **NAudio.Wasapi 3.3.0** (`WasapiRecorderBuilder`) — verified by reflection and a hardware run 2026-12-06 | MIT | `WithProcessLoopback(pid, Include/ExcludeTargetProcessTree)` needs `BuildAsync()`; without `WithFormat` it delivered 44.1 kHz, with 48 kHz float it converts. `DataAvailable(span, flags, devicePos, qpcPos)` gives a QPC timestamp (100 ns). Excluding a pid silenced that process's own tone; mic at 48 kHz float worked on 4 devices. |
| A/V clock (Phase 2 finding) | WGC `Direct3D11CaptureFrame.SystemRelativeTime` | — | Measured 10–15 ms **ahead** of "now" when the frame arrives: it is the target present (vsync) time, not the draw time. Audio packets carry the time the first sample was captured. Both are QPC, so Phase 4 can align them; expect video to be stamped ~one refresh late relative to its content. |
| SFU | LiveKit server (Go, Pion) | Apache-2.0 | Docker image `livekit/livekit-server`; UDP 50000–60000, TCP 7881, TURN/TLS 5349/443. |
| WebRTC client | `Livekit.Rtc.Dotnet` 0.1.9 (community, wraps official `livekit-ffi` v0.17.0, ships Windows x64 binaries) | Apache-2.0 | **Pre-1.0, community-maintained** — risk R3. Supports `VideoSource(isScreencast)`, `EncodedVideoSource` (pre-encoded H.264 Annex B), `AudioSource` (int16 PCM, 10 ms frames), `VideoStream` receive, E2EE. |
| Server tokens | `Livekit.Server.Sdk.Dotnet` 1.2.8 (community) or hand-signed HS256 JWT | Apache-2.0 | |
| Prerecorded media (Phase 7) | libmpv, LGPL build, loaded dynamically | LGPL-2.1+ | Same family MogCast uses; dynamic loading keeps Cinema's own licence free. |

LiveKit's Rust SDK lists hardware encode for macOS/Linux only; on Windows it falls back to software
(OpenH264/libvpx). Plan: feed `EncodedVideoSource` from a Media Foundation H.264 encoder MFT
(NVENC/AMF/QuickSync expose MFTs), with software fallback. *Unverified until Phase 4.*

## Feasibility verdicts

| Question | Verdict | Evidence |
|---|---|---|
| Capture a monitor/window and show it in game without copying pixels through the CPU | **Proven (out of game)** | Phase 1 probe: WGC → named keyed-mutex shared texture → second D3D11 device; 3440×1440 at 29 FPS, ~0.7 ms CPU submit per frame. In-game check pending. |
| World-space video screens with occlusion | **Feasible** (demonstrated by MogCast) | Technique above; Cinema implementation in Phase 3. Main risk: depth buffer access across game patches and dynamic resolution. |
| Low-latency live video to many viewers | **Feasible with LiveKit** | One upload per broadcaster, SFU fan-out, simulcast. Risk: .NET client maturity (R3), Windows HW encode path (R4). |
| Spatial audio | **Feasible** as gain + stereo pan computed in plugin, applied in companion's WASAPI renderer | MogCast does distance fade only. Wall occlusion: experimental at best. |
| DRM'd services (Netflix etc.) | **Out of scope by design** | Never bypassed; protected windows capture as black, which is correct. |

## Phase 3: APIs verified against installed assemblies (2026-12-06)

| API | Used for |
|---|---|
| `FFXIVClientStructs…Graphics.Scene.CameraManager.Instance()->CurrentCamera->RenderCamera` (`ViewMatrix`, `ProjectionMatrix`, `ProjectionMatrix2`, `StandardZ`) | Camera; which projection is real is decided at run time against `IGameGui.WorldToScreen` |
| `Kernel.Device.Instance()` (`Width`, `Height`, `SwapChain->DXGISwapChain`) | Screen size, back buffer |
| `Render.RenderTargetManager.Instance()->DepthStencil` (`D3D11ShaderResourceView`, `ActualWidth/Height`, `GraphicsRezoScale`) | Scene depth for occlusion |
| `RaptureAtkUnitManager.Instance()->AtkUnitManager.AllLoadedUnitsList`, `AtkUnitBase.IsVisible/X/Y/GetSize` | Game-window rectangles |
| `Game.HousingManager` (`GetCurrentWard` sbyte, `GetCurrentPlot` sbyte, `GetCurrentRoom` short, `GetCurrentDivision` byte, `IsInside`) | Per-house location key |
| Dalamud `IClientState.TerritoryType/IsLoggedIn`, `IPlayerState.CurrentWorld`, `IObjectTable.LocalPlayer` | Location, placing screens |
| TerraFX `ID3D11Device1.CreateDeviceContextState`, `ID3D11DeviceContext1.SwapDeviceContextState`, `D3DCompile` | Drawing without disturbing the game's pipeline state |

## Phase 4: APIs verified against installed assemblies (2026-12-07)

Livekit.Rtc.Dotnet 0.1.9 (reflected from the NuGet package; behaviour confirmed by the probe
against livekit-server 1.13.11):

| API | Used for |
|---|---|
| `Room()`, `ConnectAsync(url, token, RoomOptions { AutoSubscribe }, ct)`, `DisconnectAsync()`, `IsConnected`, `RemoteParticipants`, `LocalParticipant` | Joining and leaving; viewer count |
| Events `TrackSubscribed`/`TrackUnsubscribed` (`Track`, `Publication`, `Participant`), `ParticipantConnected`/`Disconnected`, `Reconnecting`, `Reconnected`, `Disconnected(DisconnectReason)` | Viewer track handling; status |
| `LocalParticipant.PublishTrackAsync(track, TrackPublishOptions { Source, VideoEncoding { MaxBitrate (uint bps), MaxFramerate } }, ct)` → `LocalTrackPublication.Sid`; `UnpublishTrackAsync(sid, ct)` | Publishing (screen share + screen-share audio); re-publishing on size change |
| `VideoSource(w, h, isScreencast)`, `CreateTrack(name)`, `CaptureFrame(VideoFrame, timestampUs, VideoRotation)`; `VideoFrame.Create(w, h, VideoBufferType.Bgra)`, `DataMutable`, `Data`, `Convert` | Sending raw BGRA (LiveKit encodes; VP8 negotiated by default) |
| `AudioSource(sampleRate, channels, queueSizeMs)`, `CaptureFrameAsync(AudioFrame, ct)`; `AudioFrame.Create(rate, ch, samplesPerChannel)` (int16) | Sending the mix |
| `VideoStream(track, VideoBufferType?, capacity)` (async stream of `VideoFrameEvent { Frame, TimestampUs }`); `AudioStream(track, sampleRate, numChannels)` (default is **mono** — pass 2) | Receiving |
| `EncodedVideoSource(w, h)`, `CaptureFrame(EncodedVideoFrame)`, `TakeFeedback` | Not used yet: M2 hardware H.264 |

Name clashes between `LiveKit.Rtc` and `LiveKit.Proto` (`RoomOptions`, `TrackPublishOptions`,
`VideoEncodingOptions`) are resolved with `using` aliases.

NAudio 3.3: `WasapiPlayerBuilder().WithSharedMode().WithLatency(ms).Build()`, `Init`, `Play`;
`BufferedWaveProvider(WaveFormat, TimeSpan?)` (`BufferDuration` is read-only), `AddSamples`,
`ClearBuffer`, `BufferedDuration`, `DiscardOnBufferOverflow`. Dalamud.Bindings.ImGui:
`InputTextWithHint(label, hint, ref string, maxLength)`, `ImGuiInputTextFlags.Password` (compiled).

LiveKit token format (HS256 JWT: `iss` = API key, `sub` = identity, `name`, `nbf`, `exp`,
`video { room, roomJoin, canPublish, canSubscribe, canPublishData }`) — accepted by the server
(its log echoes the decoded grants).
