# Cinema — Architecture

Phase 0 research behind these decisions: [docs/RESEARCH.md](docs/RESEARCH.md).

## Principles

1. **Heavy work stays out of the game process.** Capture, encoding, decoding, networking and audio
   run in a companion process. The plugin does UI, game context, placement and drawing.
2. **One video path into the game.** Every video frame — local capture preview, a received live
   stream, a prerecorded file — reaches the plugin the same way: a named, keyed-mutex D3D11 shared
   texture on the game's GPU. Phase 1 builds and proves that path; later phases add producers.
3. **The SFU carries media, our server carries meaning.** LiveKit forwards audio/video; the Cinema
   server handles accounts, rooms, permissions and screen layouts, and mints short-lived LiveKit tokens.
4. **Nothing captures without the user.** Capture starts only from an explicit pick + confirmation.

## Components

```
 FFXIV process                                   Cinema.Capture process (per game client)
┌───────────────────────────────┐   named pipe   ┌────────────────────────────────────────┐
│ Cinema.Plugin                 │◄──────────────►│ CompanionHost (control, auth, hotkey)  │
│  UI (ImGui)                   │  JSON frames   │ Capture: WGC monitor/window  [Phase 1] │
│  CaptureController (Shared)   │                │ Audio: WASAPI loopback/mic   [Phase 2] │
│  SharedTextureReceiver ───────┼── GPU shared ──┤ SharedSurface (keyed mutex)  [Phase 1] │
│  World renderer      [Ph. 3]  │    texture     │ Encode H.264 / Opus          [Phase 4] │
│  Game context (territory,     │                │ LiveKit client (publish/sub) [Phase 4] │
│   housing ids, camera)        │                │ Decode + A/V sync, playback  [Phase 4] │
│  Spatial audio params [Ph. 6] │                │ libmpv for files/URLs        [Phase 7] │
└───────────────────────────────┘                └──────────────┬─────────────────────────┘
                                                               │ WebRTC (DTLS-SRTP)
                     HTTPS/WebSocket (rooms, auth)             ▼
          ┌──────────────────────────┐            ┌──────────────────────┐
          │ Cinema.Server [Phase 5]  │──tokens───►│ LiveKit SFU [Phase 4]│
          │ ASP.NET Core + SignalR   │  (JWT)     │ self-hostable        │
          └──────────────────────────┘            └──────────────────────┘
```

### Mapping to the spec's components

| Spec component | Where it lives now | Why |
|---|---|---|
| Cinema.Plugin | `src/Cinema.Plugin` | |
| Cinema.Capture | `src/Cinema.Capture` (exe) | |
| Cinema.Playback | Will be a folder inside `Cinema.Capture` (Phase 4) | Decoding belongs out of process and delivers through the same shared surface; a separate exe would duplicate the D3D device and IPC. The companion may be renamed `Cinema.Companion` then. |
| Cinema.Rendering | `src/Cinema.Plugin/Rendering` | Must run on the game's render thread inside the plugin. Split into its own assembly if it grows. |
| Cinema.Audio | Companion (playback, mixing, devices) + plugin (spatial parameters) | Keeps WASAPI out of the game; the plugin knows positions. |
| Cinema.Server | `src/Cinema.Server` (Phase 5) | |
| Cinema.Shared | `src/Cinema.Shared` | IPC protocol, capture models, controller logic, presets. |
| Cinema.Tests | `tests/Cinema.Tests` + `tools/Cinema.CaptureProbe` | Probe = out-of-game end-to-end check that needs a GPU and desktop. |

## Local IPC (plugin ↔ companion)

- **Transport:** named pipe `Cinema_<guid>`, created by the plugin (server), ACL = current Windows
  user only, `CurrentUserOnly`, one instance.
- **Authentication:** the plugin launches the companion with a fresh 256-bit token; the companion's
  first message must carry it (constant-time compare), and the connecting process id must equal the
  launched process (`GetNamedPipeClientProcessId`).
- **Framing:** uint32 length + UTF-8 JSON, max 1 MiB, polymorphic `type` discriminator, every
  message validated (`IpcValidator`) on receipt. The protocol version is
  `IpcConstants.ProtocolVersion`.
- **Lifetime:** companion exits when the pipe closes, on `Shutdown`, or when the game process exits
  (it watches the parent pid). Plugin unload sends `Shutdown`, then kills after 2 s.
- **Runtime:** the companion is framework-dependent and is started with the .NET runtime that
  XIVLauncher ships for Dalamud, so players install nothing extra. Startup-hook/profiler variables
  from the game's environment are removed before launch.

## Frame delivery (shared surface)

- Companion creates a BGRA8 texture with `SHARED_NTHANDLE | SHARED_KEYEDMUTEX`, exports it with a
  random name `CinemaCapture_<hex>` and announces `CaptureSurface(name, w, h, generation)`.
- The companion's D3D device is created on the **same adapter as the game** (LUID sent in `Welcome`).
- Keyed-mutex ping-pong, never blocking either side (timeout 0):
  companion `Acquire(0)` → copy → `Release(1)`; plugin `Acquire(1)` → `CopyResource` into its own
  texture → `Release(0)`. If the plugin has not taken the previous frame, the companion skips
  (counted as *dropped*). Nothing queues, so a hidden preview costs almost nothing.
- Any change in size/region bumps the generation; the plugin reopens.

## Audio (Phase 2)

- Lives in the companion (`AudioSession`), created and destroyed with the capture session; options
  travel in `CaptureOptions.Audio` (`StartCapture` / `UpdateCaptureOptions`).
- Source input: WASAPI **process loopback** (NAudio 3.3 `WasapiRecorderBuilder.WithProcessLoopback`):
  *Desktop* = exclude the game's process tree (the companion is the game's child, so Cinema is
  excluded too); *CapturedWindow* = include the window owner's tree; *Application* = include a pid
  picked from `AudioSourceList` (apps with audio sessions on any active output device).
- Mic input: shared-mode WASAPI capture on the default or chosen recording device.
- Both inputs are requested as 48 kHz stereo float (the engine converts; without an explicit format
  process loopback delivers 44.1 kHz). `AudioMixer` (Shared, unit-tested) buffers each input
  (30 ms prime, re-prime on underrun, resync above 120 ms backlog), applies volume/mute and mixes
  10 ms frames on a dedicated thread paced off QPC — the frame size LiveKit's `AudioSource` takes.
- Meters (peak/RMS per input and mix) and counters go to the plugin as `AudioLevels` at ~15 Hz.
- Timestamps: WASAPI packet QPC (100 ns) and WGC `SystemRelativeTime` are both QPC, so A/V can be
  aligned in Phase 4. WGC stamps a frame with its *target present time*, ~10–15 ms in the future.

## World-space rendering (Phase 3)

Independent implementation of the technique documented in RESEARCH.md.

- **Where:** `ScreenService.Draw` runs in `UiBuilder.Draw` before the plugin windows, so Cinema's own
  windows stay on top. Dalamud skips this callback while the game UI is hidden (cutscenes, gpose,
  UI toggled off); Cinema turns that off for hidden UI and group pose and skips its own main window
  by hand instead, so screens stay. Cutscenes still hide them.
- **Camera (`GameView`):** `CameraManager.CurrentCamera->RenderCamera` gives View, Projection and
  Projection2. Which product is the real one is never assumed: every 30 frames both are checked
  against `IGameGui.WorldToScreen` for a point at the player's chest; a match within 3 px is used,
  otherwise nothing is drawn (with a reason in Decorate's diagnostics, shown with Advanced on).
- **Drawing (`WorldScreenRenderer`):** all of the game's pipeline state is preserved by drawing inside
  our own `ID3DDeviceContextState` (`SwapDeviceContextState` in and out). No vertex buffer: the four
  corners go in the constant buffer and the vertex shader uses `SV_VertexID`. The back buffer and
  its render-target view are taken and released every frame, and our state's bindings are cleared
  before swapping back, so nothing keeps the back buffer (or the game's depth texture) alive —
  `ResizeBuffers` would otherwise fail.
- **Occlusion:** the pixel shader loads the game's scene depth (`RenderTargetManager.DepthStencil`
  SRV, scaled for dynamic resolution) and discards hidden pixels (reversed-Z aware via
  `RenderCamera.StandardZ`); pixels under visible game windows (up to 64 addon rectangles, skipping
  full-screen layers) are discarded too. Debug mode tints hidden pixels red instead.
- **Picture:** every screen samples the same preview SRV (one copy per frame, however many screens).
  Video is shown only while capturing; otherwise screens are dark panels. Back faces are dark grey.
- **Data:** `ScreenLayout` (immutable lists + undo/redo, one step per drag), stored per
  `GameLocation.Key` as plain `StoredScreen` entries, sanitised on load (NaN, ranges, names).
  Saved at most once a second while editing, on location change and on unload. Local only.

## Streaming (Phase 4)

Video is H.264, one layer, no simulcast (AUDIT A45). Since milestone 2 it is encoded on the graphics
card by Cinema itself (`HardwareH264Encoder`) and handed to LiveKit already encoded
(`EncodedVideoSource`); LiveKit's software encoder (OpenH264) is the fallback.

- **Broadcaster** (`LiveBroadcaster`, companion): attached to one capture session. Every accepted
  frame's full copy (`CaptureSession.latest`, now also a shader resource) is cropped to the
  *broadcast* region and scaled to fit the quality preset by `GpuScaler` (fullscreen triangle,
  4-tap filter when shrinking more than 2×) into a ring of 3 staging textures, paced to the preset
  FPS on the capture thread. Software path: a worker maps them without waiting (`DO_NOT_WAIT`, polled every 1 ms),
  copies to a LiveKit `VideoFrame` and calls `VideoSource.CaptureFrame`. A size change publishes a
  new track at the new size. Audio: the Phase 2 mix (10 ms, 48 kHz stereo float) → int16 →
  `AudioSource`. Status (state, viewers, FPS sent, size, encoder) every second.
- **Hardware encoder** (`HardwareH264Encoder`, companion, M2): the scaled BGRA picture never leaves
  the GPU. The D3D11 video processor converts it to NV12 (limited-range BT.601) into a pool of 6
  textures; Media Foundation's asynchronous hardware H.264 MFT for the game's adapter (found with
  `MFTEnum2` by LUID) encodes them — constant bitrate with a two-frame rate buffer, no B-frames, key
  frames on request — on its own event thread, which passes each Annex B access unit (SPS/PPS added
  to key frames that lack them) to `EncodedVideoSource` and forwards LiveKit's key-frame and bitrate
  requests. A texture is reused only after its access unit came back. Any failure (no video support,
  no encoder, an error while running) switches the broadcast to the software path on the next frame.
  The user can switch hardware encoding off (Settings → Advanced → Video encoder).
- **Reconnection**: LiveKit reconnects by itself (signal resume or full reconnect with republished
  tracks); the broadcaster follows `LocalTrackRepublished` to keep its track id (A47). The status
  shows Reconnecting meanwhile; only a final `Disconnected` ends the broadcast as Failed.
- **Viewer** (`LiveViewer`, companion): joins with auto-subscribe, takes the first broadcaster's
  video (`VideoStream`, BGRA) into its own `SharedSurface` (same keyed-mutex protocol as capture,
  announced as `WatchSurface`) and plays its audio (`AudioStream` 48 kHz stereo → NAudio WASAPI
  shared mode, 60 ms device latency, buffer cut back when it holds more than 250 ms).
- **Plugin**: `LiveController` (Shared, unit-tested) owns the rules; `Plugin.UpdateLive` runs every
  frame: it ends a broadcast whose capture session is gone and sends the *saved* region to viewers
  (the region editor's draft never leaves the PC). A second `SharedTextureReceiver` shows the watched
  stream on Home and on world screens.
- **Tokens**: in Phase 4 the plugin signs LiveKit tokens (HS256) with the user's own test-server
  key/secret: per join, 6 h, publish-only to broadcast, subscribe-only to watch, no data channel.
  The companion only receives the token. Phase 5 moves signing to Cinema.Server.

## Threading rules (plugin)

- `CaptureController` is lock-protected; companion messages arrive on a background thread.
- All D3D11 calls in the plugin happen inside `UiBuilder.Draw` (render thread), never block, and
  never wait on the companion.
- No network or disk I/O on the framework or render thread.
