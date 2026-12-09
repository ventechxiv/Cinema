# Audit log

Each phase gets a code audit before it is called done, and again whenever something is found in
game. Findings stay listed after they are fixed.

## Phase 1 audit — 2026-12-06

Scope: Cinema.Shared (protocol, validator, controller), Cinema.Capture (all files),
Cinema.Plugin (companion client, texture receiver, UI). Severity: **High** = privacy/security or
broken feature, **Med** = wrong behaviour in a plausible case, **Low** = robustness/cosmetic.

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A1 | High | **Companion never started in game**: `NamedPipeServerStreamAcl.Create` throws when `PipeOptions.CurrentUserOnly` is combined with an explicit ACL. The probe used a different pipe constructor, so it missed this. Reported by the user from the first in-game run. | Dropped `CurrentUserOnly` (the ACL already restricts the pipe to the current user). Pipe code moved to `CompanionPipe.cs`, which the probe now compiles in, so the probe tests the plugin's pipe setup. | Probe 20/20 |
| A2 | High | **Privacy: crop region silently ignored.** When the region was outside the source, the whole source was shown instead of the crop. | No frames are delivered; the companion reports `regionOutsideSource` and the Broadcast tab shows it. | Probe check added; unit test |
| A3 | High | **Privacy: a late stop could leave capture running unseen.** A delayed `CaptureStopped`/surface from an earlier session could end or confuse a newer one, and the companion's stop callback disposed *whatever* session was current. | Session ids on `StartCapture`/`CaptureSurface`/`CaptureStopped`/`CaptureStats`; the controller ignores other sessions; the companion stop callback is bound to its own session. | 4 new unit tests |
| A4 | High | `StopCapture` could be dropped: the plugin outbox was bounded with DropOldest. | Unbounded outbox (control messages are tiny). | Code review |
| A5 | Med | Keyed mutex could be left held if unwrapping a frame texture threw. | Texture unwrap moved inside `try`; `EndWrite` always runs. | Code review |
| A6 | Med | Frame pool leaked if creating the capture session threw; the exception escaped `TryCreate`. | Pool disposed on failure; `TryCreate` returns an error. | Code review |
| A7 | Med | "Restart companion" blocked the render thread up to 4 s (game freeze). | Restart runs on a worker thread; button disabled while restarting. | Code review |
| A8 | Med | `ProcessId` could touch a disposed `Process` from the UI thread. | Field cleared before dispose; guarded. | Code review |
| A9 | Med | Indicator window called ImGui in the plugin constructor (outside a frame). | Default position set in `PreDraw`. | Code review — in game: "One application" verified; the refresh-later case not specifically tried |
| A10 | Low | Window titles containing `##` would cut ImGui labels / change IDs. | `SafeLabel` inserts a zero-width space. | Code review |
| A11 | Low | Companion `SendAsync` could throw an unobserved exception after dispose. | Whole send guarded. | Code review |
| A12 | Low | Probe launched the companion with the system `dotnet`, not XIVLauncher's runtime. | Probe uses `%APPDATA%\XIVLauncher\runtime\dotnet.exe` like the plugin. | Probe 20/20 |

Checked and fine: token generation/compare, pid check, framing limits, validator coverage for every
message type, D3D AddRef/Release balance in the receiver, adapter LUID matching, companion exit on
parent death, no capture without consent + explicit source, indicator always shown while active.

Known and accepted for Phase 1:
- The Ctrl+Shift+F12 hotkey is registered for as long as the companion runs, even when idle.
- Shared texture names are random but openable by other processes of the same user session.
- `GraphicsCaptureItem.Closed` is unreliable for some apps; covered by the 1 s liveness check.

## Region editor + launch audit — 2026-12-06

Scope: drag-to-select region editor (`RegionEditor`, `RegionMath`, per-source `RegionSetting`),
apphost launch (`CompanionLaunch`). Triggered by the user's question about region capture and the
report that `Cinema.Capture` was not visible in Task Manager.

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A13 | Med | **Companion hidden in Task Manager**: launched as `dotnet.exe Cinema.Capture.dll`, it showed as ".NET Host" — wrong for a capture tool users should be able to see and kill. | Launch the `Cinema.Capture.exe` apphost with `DOTNET_ROOT`/`DOTNET_ROOT_X64` pointing at XIVLauncher's runtime. All `DOTNET_*` variables from the game are stripped first. Launch code is shared with the probe (`CompanionLaunch.cs`). | Probe: process name `Cinema.Capture`, coreclr loaded from `XIVLauncher\runtime` |
| A14 | High | Region editor: `Math.Clamp` with min > max in `RegionMath.Drag` when the source shrinks mid-drag or is < 16 px → exception on the render thread. | Start region is fitted first; all clamps go through `SafeClamp`. | 3 new tests incl. 5,000 random drags |
| A15 | Med | Region editor label placement could throw (`Math.Clamp` min > max) on a narrow preview. | Range guarded. | Code review |
| A16 | Med | Editing could map the box onto a still-cropped frame (wrong pixels) right after opening the editor. | Editor waits for the uncropped surface generation and matching texture size ("Loading the full view…"). | Code review — in game: "One application" verified; the refresh-later case not specifically tried |
| A17 | Low | Probe's Shutdown check failed twice at 4.6–6.5 s, only on the first run after a rebuild; companion-side timing showed disposal takes ≤ 8 ms and later runs exit in 84–370 ms. Most likely antivirus scanning the freshly built exe (not proven). | None needed for correctness: the plugin kills the companion 2 s after `Shutdown`. Probe now prints the exit time. | 5 consecutive runs < 400 ms |

Design notes recorded:
- While the region editor is open, the **local** preview shows the whole source (needed to draw
  the box). Phase 4 must keep broadcasting the previous crop during editing — added to ROADMAP.
- Regions are remembered per monitor and per application (process name), so two windows of the
  same app share one region. Window handles change on every app restart, so they can't be the key.
- Old Phase 1 config fields (`UseRegion`, `RegionX`…) are dropped without migration (never released).

## Apply-region audit — 2026-12-06

Scope: the user's report "Apply region doesn't apply; the preview still shows the entire source".

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A18 | High | **Apply region did nothing for a still window**: Windows Graphics Capture only sends a frame when the window's content changes. The companion cropped only on the next frame, so with an unchanging window the preview kept the uncropped picture from the editor indefinitely. | The companion keeps a GPU copy of the last full frame and re-crops it the moment the region changes (applied or lifted). Costs one extra full-frame GPU copy per delivered frame (PERFORMANCE.md). | Probe: 2 new still-window checks (apply → cropped at once, lift → full at once); user confirmed in game 2026-12-06 |
| A19 | High | **Pipe deadlock**: the pipe had 0-byte buffers, so every write waited for the peer to read. When both sides wrote at once (seen in the probe when the companion's "hotkey in use" warning crossed a request) both hung. | 64 KiB in/out buffers in `CompanionPipe` (shared by plugin and probe). | Probe passes twice with the in-game companion holding the hotkey |

## Phase 2 audit (audio) — 2026-12-06

Scope: `AudioMixer`, `AudioResolver`, audio IPC + validation, controller mic-consent rules,
companion `AudioSession`/`AudioEnumerator`, host wiring, plugin Audio section, consent dialogs,
indicator. APIs verified against the installed NAudio 3.3.0 assemblies (reflection) and a
hardware feasibility run before any code was written.

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A20 | Med | Process loopback without an explicit format delivers 44.1 kHz, not the 48 kHz the mixer and LiveKit expect. | Both inputs request 48 kHz stereo float; the companion checks the first packet's format and disables the input with a reported error if it differs. | Feasibility run + probe |
| A21 | Med | Video "age" always read 0: WGC stamps frames with their *target present time* (~10–15 ms in the future), so every value was rejected as negative. | Signed values accepted (−1 s … 5 s); validator and docs updated. | Probe: video −11.5 ms, audio 11.8 ms |
| A22 | Low | Volume slider wrote the config file on every frame of a drag. | Applied live while dragging, saved once on release. | Code review |
| A23 | Low | "One application" chosen but not playing at start → no audio, and refreshing the list later did not pick it up. | When the app list changes during a capture the options are re-resolved and re-sent. | Code review — in game: "One application" verified; the refresh-later case not specifically tried |
| A24 | Low | Probe: volume/mute checks read meter messages queued before the change (a probe timing bug, not a product bug). | Probe drains 400 ms of levels after each change. | Probe 38/38 | 

Privacy review (mic):
- Mic needs consent separate from the capture consent, at start (`RequestStart(micConsented)`) and
  mid-capture (`SetOptions(micConsented)`); enforced in `CaptureController`, not only in the UI. Unit-tested.
- Mic on-state is never saved; every stop path (user, emergency, source closed, error, disconnect)
  runs `ResetCaptureLocked`, which turns it off in the controller's options. Unit-tested.
- In the companion, `StopSession` disposes audio synchronously (≤ 3 s) **before** returning the
  `CaptureStopped` it sends, so "stopped" is never reported while the mic is open.

Known and accepted for Phase 2:
- Device clock drift is absorbed by resyncs (a ≤ 90 ms jump, counted in Diagnostics) rather than
  resampling. Fine for meters; revisit when audio is encoded in Phase 4.
- The probe's desktop-exclusion check is skipped when other audio is playing (it can't tell the
  tone apart); it ran and passed on the final run.
- If a source recorder fails to start, it is retried only when the audio target changes.

## Phase 3 audit (world screens, milestone 1) — 2026-12-06

Scope: `ScreenMath`, `ScreenLayout`, `ScreenStore`, `GameView`, `WorldScreenRenderer`,
`ScreenService`, Screens tab, plugin wiring. Every game/D3D API was checked against the installed
FFXIVClientStructs, Dalamud and TerraFX assemblies (reflection) before use. Nothing here has run in
game yet, so the renderer items are *Experimental*.

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A25 | Low | `/cinema` help text showed mojibake ("â€”") in the Dalamud command list. | File text corrected to "—". | Code review |
| A26 | High | First draft cached the swap chain's back buffer and its RTV across frames. DXGI `ResizeBuffers` fails while any reference exists, so resizing the game window or changing resolution could break the game's own rendering. | Back buffer + RTV acquired and released every frame, in `finally`. | Code review — in game: checklist item 9 |
| A27 | High | Even after releasing our references, our saved `ID3DDeviceContextState` still had the RTV (→ back buffer) and the game's depth SRV bound, which keeps both alive while swapped out: the same `ResizeBuffers` failure and a stale depth texture after a resolution change. | `UnbindAll()` clears render targets and shader resources while our state is active, before swapping the game's state back. | Code review — in game: items 9–10 |
| A28 | Med | The viewport used the game's `Device` size, which may differ from the actual back buffer (mid-resize). | Viewport comes from the back buffer's own description each frame. | Code review |
| A29 | Med | Wrong camera matrix → screens drawn in the wrong place, looking like a bug in the user's house. | Both candidate matrices are checked against `WorldToScreen` every 30 frames; nothing is drawn unless one matches within 3 px, and the reason is shown. | In game: items 2, 13 |
| A30 | Med | Saving the config on every frame of a drag. | Changes mark the layout dirty; saved at most once a second, plus on location change and unload. Undo: one step per drag/typing session, not per frame. | Unit tests (layout) + code review |
| A31 | Low | A corrupt or hand-edited config (NaN, huge numbers, null entries, 100-char names) could produce NaN geometry. Running out of room for places could silently drop an old house's layout. | Everything is sanitised on load and on every edit; null entries skipped. At 64 saved places a new place is refused with a message — old layouts are never dropped. | Unit tests |

Known and accepted for milestone 1:
- Screens are hidden whenever Dalamud hides plugin UI (cutscenes, gpose, UI hidden), because they
  are drawn from `UiBuilder.Draw`.
- For up to 30 frames after the game switches camera mode, the previously matched matrix is used.
- Depth occlusion assumes the scene depth is still valid when `UiBuilder.Draw` runs; if it is not
  (screens vanish or flicker), "Hide behind walls and characters" can be switched off. To confirm in game.
- Screens show your own local preview only. Remote broadcasts on screens arrive in Phase 4.
- The 50-zone-change leak test with the D3D debug layer and the 4-screen frame-time test are still to do.

### First in-game report (user, 2026-12-06)

Screens appear in the world with correct perspective and the picture, and characters in front
correctly hide them (depth works). Two problems:

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A32 | Med | Black rectangles cut into screens: UI masking counted every visible addon, including HUD pieces (hotbars, lists, hidden HUD layouts) whose bounds are large but mostly transparent. | Only addons with a window frame (`WindowNode`) and non-zero alpha mask screens. Diagnostics list the window names currently masking. | In game (user screenshot 2026-12-07): no holes with hotbars and HUD showing |
| A33 | Med | Screen vanished now and then while walking: the strict 3 px camera check failed when the game's WorldToScreen and the render camera were a frame apart during movement, hiding screens until the next check (30 frames). | 3 px is still required to *confirm* a matrix the first time. After that, misses up to 60 px are tolerated (counted as "small misses"); screens hide only after 5 checks in a row are more than 60 px off. Diagnostics count frames hidden by the camera check. | In game (2026-12-07): no disappearing while walking; 6 small misses ignored, 0 frames hidden |

### In-game checklist results (user, 2026-12-07)

Items 2–15 passed: no disappearing while walking (camera matrix 1, 0.2 px; 0 frames hidden), editor,
depth and window hiding, window resize / borderless / resolution / upscaling, per-place saving
(zone and house, teleport, plugin reload), zoning repeatedly, 4 screens at 33.44 ms (30 FPS cap).
One screen in the house looked broken: it was placed behind a wall (whole screen red in the depth
view) — user placement, not a bug, but it led to A35.

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A34 | Med | Screens vanished when the player hid the game UI (Dalamud skips `UiBuilder.Draw` then), and in group pose. | `DisableUserUiHide` and `DisableGposeUiHide` set; Cinema's main window is skipped by hand while `IGameGui.GameUiHidden` or `IClientState.IsGPosing`. UI masks are off while the UI is hidden. The capture indicator is in its own window system and now stays visible even with the UI hidden (privacy: capture is never invisible). Cutscenes still hide everything. | In game (user, 2026-12-07): screens stay with UI hidden and in group pose |
| A35 | Low | With a 1 m snap step a wall-mounted screen easily lands just behind the wall and is fully hidden. | "Forward 5 cm" / "Back 5 cm" buttons move a screen along its facing direction; tooltip explains the all-red case. | Unit test (`MoveForward`); in game (user, 2026-12-07) |

### Follow-up report (user, 2026-12-07)

A34 and A35 verified. Re-zoned 5 more times: stable. **Open (A36):** the sides of a screen go
black while the camera turns and return to normal when it stops. Cause not known yet; next step is
to tell apart the depth check (edges turn red with the red view / go away with "Hide behind walls"
off) from something else.

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A36 | Med | Wall-mounted screens turned partly or fully "hidden" while the camera turned (user: red in the depth view; fine with depth off; free-standing screens fine). A screen a few cm off a wall was compared to the wall with no allowance, and while turning the depth buffer and the camera matrix are evidently a frame apart, so the wall briefly reads as in front. | Depth test now compares **distances from the camera** (depth converted back with the matched projection's M33/M43/M34/M44 — one formula for standard, reversed and infinite-far Z) and only hides a pixel when the scene is more than 10 cm + 3 % of the distance in front. Characters and walls clearly in front still hide screens. | Unit tests (distance round-trip, standard and reversed Z); shader compiled offline with d3dcompiler_47 (vs_4_0/ps_4_0 OK); in game: pending |

**A36 follow-up (user, 2026-12-07):** the distance version stopped the red while turning, but screens
then showed through walls and even ceilings — occlusion was effectively off. Converting depth back to
distance relied on the game's projection z terms, which the camera check never validates (it only
compares x/y), so that assumption was wrong in game. **Reworked:** no depth decoding at all. The
vertex shader also projects each corner moved towards the camera by the allowance (10 cm + 3 % of the
distance, at most half the distance); front faces compare the game's depth with that position, using
the same raw comparison that was verified in game before; back faces get no allowance, so a wall
screen seen from the next room is hidden by its wall. Camera position comes from the inverted view
matrix and is shown next to the game camera object's position in Screen diagnostics. The distance
helpers and their 2 tests were removed (149 tests). Shader compiled offline OK. In game: pending.

**A36 verified (user, 2026-12-07):** no red while turning quickly; walls, ceilings and characters
hide screens again. Camera position from the view matrix equals the game camera object's
(0.00 apart). "Frames hidden by the camera check" read 64 (about 2 s over the session; the counter
also counts frames before the first match after loading) with no visible disappearing reported.

## Phase 4 audit (streaming, milestone 1) — 2026-12-07

Scope: Cinema.Capture `GpuScaler`, `LiveBroadcaster`, `LiveViewer`, the live/watch paths in
`CompanionHost` and `CaptureSession`/`AudioSession`; Cinema.Shared `Live/*` and the protocol v3
messages; plugin wiring (`Plugin.UpdateLive`, second texture receiver, Go live / Watch UI, indicator);
the capture probe's new Live section. Run against a local `livekit-server --dev` (v1.13.11).

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A37 | High | Every viewer saw one flat colour: the scaler's vertex shader reads the crop rectangle from constant buffer b0, but the buffer was bound to the pixel shader only, so the rectangle read as zero and every output pixel sampled the source's top-left corner. The probe's "not blank" check passed it (the corner happened to be non-black); it failed only on a run where the corner was black. | `VSSetConstantBuffers` as well. The probe now also requires picture detail (≥ 32 distinct colours in 2000 samples). | Probe: 1184–1458 distinct colours; sample frame inspected (whole monitor, upright, readable) |
| A38 | Med | Probe only: its reads used a short timeout that cancelled `IpcFraming.ReadAsync`; a cancel between a frame's header and body left the stream out of step ("Invalid IPC frame length 2037654139"). Plugin and companion cancel reads only when tearing the connection down, so they are not affected. | The probe keeps one read in flight across timeouts instead of cancelling it. | Probe: 3 clean runs |
| A39 | High | Viewer: the shared surface was used outside the D3D lock (keyed-mutex acquire, then copy), so leaving a room during a frame write could free the surface underneath it. | The whole write (surface check, acquire with timeout 0, copy, release) happens under `d3d.Gate`, which `DisposeAsync` also takes before freeing the surface; disposal is re-checked inside the lock. | Code review; probe (stop/leave paths) |
| A40 | High | Viewer: the remote broadcaster decides the frame size. Up to 16384×16384 was accepted (≈ 1 GB of GPU memory per surface), and a frame buffer shorter than width×height×4 would have been read past its end by `UpdateSubresource`. | Frames over 4096 in either direction are skipped with a status message; frames whose buffer is too short are skipped. | Code review |
| A41 | Med | Status details carry exception text of any length, but the plugin rejects strings over 512 characters and treats an invalid message as a broken companion: one long error would have stopped every capture. | Live/watch details are cleaned and cut to 200 characters at the source; the companion also refuses to send any message that fails validation (logged instead). | Code review; probe |
| A42 | Low | Stopping a broadcast or leaving a room sent no final status, and late room events could report after disposal. | A final `Off` status is sent after cleanup; reports after disposal are suppressed. Unit tests for the plugin side (stale `Off` after stop; `Off` ends watching). | Probe ("watch stop acknowledged"); unit tests |
| A43 | Low | A capture frame arriving while a broadcast was being disposed could create a new GPU scaler after the old one was released (leak). | Disposal re-checked under the D3D lock before the scaler is created. | Code review |
| A44 | Low | The plugin logged every companion stderr line at Information level; while streaming, libwebrtc writes several lines a second (some with partly masked local addresses). | Lines from libwebrtc are logged at Debug. | Code review |
| A45 | High | In game the viewer showed **8 FPS** of 24 sent (user screenshot, 2026-12-07). WebRTC's own track stats (now logged) showed why, even outside the game: LiveKit published with **simulcast** (an extra 640×268 layer) and encoded VP8 in software at **44 ms per frame** — already at its limit at 27 FPS, so with the game using the CPU it falls behind. On the viewer, 18 FPS were decoded but only 13 reached Cinema (LiveKit's I420→BGRA conversion and copy). | Simulcast off (one layer; the server forwards it to every viewer). Codec **H.264**: LiveKit's OpenH264 encodes the same picture in **6–8 ms per frame** (26–27 FPS encoded, viewer decodes 22–26 FPS). Asking LiveKit for its NVENC backend still gave OpenH264 — `nvidia-smi dmon` showed the GPU encoder at 0 % — so this is still software encoding; backend left on Auto. Every 5 s both sides now log encoder/decoder stats and the hand-off to the game (frames received, handed over, skipped because the game had not taken the previous one). | Probe (4 runs). In game (user, 2026-12-07, 1280×688 YouTube window, ~3 min): first ~70 s 23–26 FPS encoded (13–17 ms/frame) and **20–24 FPS shown in game** (was 8); then encode time rose to 24 ms/frame, WebRTC reported "limited by CPU" and cut to 15–18 FPS (11–16 shown). Receive side fine: 0 dropped, ~1 FPS skipped at the hand-off. Remaining cause: software encoding competing with the game — M2 (hardware encode) |
| A46 | High | Phase 3 regression found during Phase 4 testing (user, 2026-12-07, housing ward outdoors): a screen with "Hide behind walls" on was entirely hidden (all red in the depth view), and showed with depth off. Diagnostics: camera position from the view matrix was (−∞, −∞, ∞). `Matrix4x4.Invert` succeeded on a nearly singular matrix — the view matrix's 4th column evidently isn't always (0,0,0,1) — so the depth allowance pushed every corner to infinity. The projection check passed because it doesn't use that column. | Invert only the rotation + translation part (4th column forced to 0,0,0,1); if the result is non-finite or more than 1 m from the game camera object's position, use the latter. Diagnostics show the raw 4th column, which source was used, and a fallback count. | In game (user, 2026-12-07): screen shows again with depth on, at the same spot |

Design checks (no change needed):

- **Region editor:** viewers get `Configuration.ToCaptureOptions(activeSource).Region` — the saved
  region — once per frame; the editor's draft only reaches it on Apply. The broadcast crop is done in
  the companion's scaler from the full frame, independently of the local preview's crop. Probe:
  `UpdateLive` re-publishes at the crop size and the viewer gets a new surface.
- **Broadcast tied to its capture:** the plugin ends the broadcast whenever the active capture
  session is not the one it was started with (stop button, hotkey, source closed, error, restart);
  the companion also refuses `StartLive` for another session and stops publishing before it reports
  a capture stopped. Probe: refused without the capture; capture stop ends the broadcast.
- **Secrets:** the API secret stays in the plugin, which signs a token per join (6 h,
  publish-only for broadcasting, subscribe-only for watching, no data channel); the companion only
  sees the token. Keys are stored unencrypted in the plugin config (documented; Phase 5 removes them).
- **Identity:** a random per-install id plus `-pub`/`-sub`, so one PC can watch itself; display
  name defaults to "Cinema user" and the character name is never used.
- **Remote text:** broadcaster names are cleaned (no control characters, 32 max) and shown through
  `SafeLabel`.

Open / measured, not fixed:

- Superseded by A45 — on one PC (software VP8 encode and decode in the same process, with the game open), the viewer
  shows 15–22 FPS of the 25–29 sent. Hardware encoding is M2; real numbers come from the in-game
  and two-PC tests.
- Status messages are sent fire-and-forget through a non-FIFO lock, so two statuses can swap order;
  the plugin ignores anything for a stopped id, and the 1 s status tick corrects the rest.
- Typing region numbers while live republishes the video track on each size change (Low; accepted).
- H.264 (OpenH264 inside livekit_ffi) carries patent-licensing questions for distribution that VP8 does not: to settle before Phase 10.
- libwebrtc prints harmless "UDP send … error 10049" lines on stderr (interfaces trying to reach a
  loopback-bound server).

## Phase 4 audit (streaming, milestone 2) — 2026-12-07

Scope: `HardwareH264Encoder` (new), the hardware path in `LiveBroadcaster`, `D3DContext` (video
support), `GpuScaler` (optional readback), `LiveViewer` timing stats, the companion's exit path,
Cinema.Shared `H264`, `LiveVideoSettings.HardwareEncoder`, `LiveStatus.Encoder`; plugin setting and
diagnostics; the probe's new encoder, software-fallback, latency and outage checks. Measured against a
local `livekit-server --dev` (v1.13.11) on one PC (RTX GPU, NVIDIA H.264 Encoder MFT).

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A47 | High | Found by the 10 s outage test (server stopped for 10–14 s while live and watching): LiveKit reconnected by itself and republished our tracks under **new ids**, but the broadcaster kept the old video track id. The next crop change failed to unpublish it ("track not found"), published a second video track, and the viewer stayed on the old, now silent one (crop check failed, 0 FPS). | Follow `Room.LocalTrackRepublished` and keep the current id. | Outage test repeated: tracks republished, viewer re-subscribed, the crop change reached the viewer at 640×360, all checks passed |
| A48 | Med | Latency: hardware-encoded broadcasts reached the viewer ~50 ms later than software ones, although the encoder itself takes 1–4 ms per frame. The receiver's jitter buffer was the difference (83–189 ms for the hardware stream, ~50 ms for OpenH264): low-delay VBR made frame sizes uneven. | Constant bitrate with a rate buffer of two frames (kept in step when WebRTC lowers the bitrate). Jitter buffer 24–47 ms in the runs since. Cost: a softer picture for a moment after a key frame or a full-screen change. Comparison runs were noisy (the game was running on the same PC, A50), so the in-game test decides. | Probe latency runs (CBR/2-frame vs CBR vs VBR, 2–3 runs each) |
| A49 | Low | Probe: now and then the companion needed 3–8 s to exit after `Shutdown` (limit 5 s). Timestamps on both sides: the run loop sees `Shutdown` within 20 ms and our cleanup takes 5–46 ms; the rest passes after our code has finished, while Windows tears the process down (threads still inside a driver or network call — LiveKit's native threads are the likely ones). Ending the process ourselves (`TerminateProcess`) was tried: it made the usual exit slower (≈ 450 ms instead of ≈ 85 ms) and did not stop the long ones, so it was reverted. | Timestamps kept in the log. Impact: the plugin waits at most 2 s for the companion and then ends it, so unloading can take 2 s; nothing is left running. Open. | Probe runs with timestamps (3 runs: 0.45 / 0.56 / 2.98 s with `TerminateProcess`) |
| A50 | Low | The probe's monitor checks sometimes failed ("received 1 frames in 3 s", a near-blank picture) and latency runs were noisy for both encoders. First read as an idle display; it turned out the **game was running** during these runs (started 19:54), so the GPU and the screen were shared with it, and the probe's test window, tone and Paint window appeared over the game. | TESTING.md: run the probe with the game closed and something moving on the main monitor. The latency comparison between rate-control settings (A48) is therefore not conclusive: the in-game checklist decides. | — |
| A51 | High | Phase 3 regression, second half of A46 (user, 2026-12-07, house interior): with "Hide behind walls and characters" on, the screen was hidden the whole time (all red in the depth view), with nothing being broadcast. Diagnostics: view column 4 was (0, 0, 0, 0). A46 corrected that column for the camera position only; the view-projection used by the depth test still had it, which drops the projection's depth term (M43), so every screen pixel landed on the far plane and, with reversed Z, everything in the room counted as in front of the screen. Pixel positions don't use that term, so the camera check still passed (0.2 px). | `ScreenMath.RigidView` forces the column to (0,0,0,1); GameView uses it for the view-projection candidates as well as the camera position. Unit test: a zero column gives the right pixel but the wrong depth, and RigidView restores both. | Unit test; in game (user, 2026-12-07): screen shows again in the house interior with depth on |
| A52 | Med | M2 in-game run (user, 2026-12-07, game at 27–29 FPS, 1920×1032 window captured at ~29 FPS): only **17–25 FPS reach the encoder**, with hardware and software alike (21–22 FPS with OpenH264), so frames are lost before encoding; the hardware encoder takes 2–7 ms and nothing waits for it. At the viewer, 16–23 FPS arrive but 14–18 are handed to the game: 2–5 per second (up to 11.6) are skipped because the game hasn't taken the previous one yet. The hardware stream's jitter buffer grew slowly (130→151 ms) and once fell to 5.6 FPS received with a 1.8 s gap; WebRTC's pacer reached 72 ms per packet then. Still smoother than M1 (11–16 FPS). Cause, two parts, neither the GPU: (1) the broadcaster paced frames by **arrival time** ("at least 90 % of an interval since the last accepted frame"), so with a source just under the cap every frame that arrived early after a late one was silently thrown away (not counted anywhere, which hid it from the log); (2) the viewer had one hand-over slot and **discarded the newer frame** whenever WebRTC delivered two within one game frame, leaving the game on the older one. | (1) `FramePacer` (Cinema.Shared): a token bucket that caps the *average* at the broadcast FPS and lets uneven frames through (burst of 2), with paced-out frames counted in the 5 s log. (2) The viewer uploads each frame into a private texture and hands the newest one over as soon as the game has taken the last (presenter thread checking every ~1 ms, 1 ms timer resolution for the companion only); only frames replaced by a newer one before hand-over are lost, logged as "replaced". 5 unit tests (target rate, uneven 25/44 ms arrivals all pass, 60 Hz source held to 30, burst cap, clock going backwards). | Unit tests; in game (user, 2026-12-07, 21:03–21:05, hardware encoder, game running): 29.9–30.0 FPS reach the encoder (was 17–25), paced out 0–3 per 5 s, encoder 1–4.5 ms; viewer receives ~30 and hands **24–30 FPS (median 29.7)** to the game (was 14–18), replaced 0–3 FPS; jitter buffer 50–67 ms and falling (was 130–151 ms and rising); no errors. Probe (game closed, video on the main monitor, 2026-12-07): all 61 checks pass; hardware latency median 142 ms (max 175), software 63 ms, within the 500 ms budget (higher than the earlier 58–70 ms runs, with a video now decoding on the same GPU). Also fixed: the 5 s sender stats wrapped to huge numbers after a republish (counters restart) |

Design checks (no change needed):

- **No invented APIs:** every Media Foundation, D3D11 video and LiveKit member used was looked up in
  the installed TerraFX 10.0.26100.5 and Livekit.Rtc.Dotnet 0.1.9 assemblies (docs/RESEARCH.md).
- **Texture reuse:** the encoder runs without B-frames, so one picture in gives one access unit out,
  in order; a pool texture is reused only after its access unit came back (FIFO). At most two
  pictures wait for the encoder (older ones are dropped, so delay cannot build up); if the encoder
  holds every texture for 3 s it is treated as failed.
- **Locks:** `d3d.Gate` is taken before the encoder's own lock and never after it; encoder disposal
  happens outside `d3d.Gate`. The encoder thread is ended with `IMFShutdown.Shutdown` (asynchronous
  MFTs must implement it) and joined before its LiveKit source is disposed, so nothing feeds a
  disposed source. If the thread does not stop in 2 s the objects are left to process exit rather
  than freed under it.
- **Fallback:** no video support on the device, no hardware encoder, a failure while starting, a
  conversion error or a failure while running: the broadcast switches to the software path on the
  next frame (logged; the status names the encoder in use). The user can also switch hardware off.
- **Bitstream:** Annex B; SPS/PPS from the media type's sequence header are prepended to IDR access
  units that come without them (unit-tested), so late joiners can start decoding. Key-frame and
  bitrate requests from WebRTC are forwarded (bitrate never above the chosen preset).
- **Colour:** BGRA (full-range sRGB) → NV12 limited-range BT.601 on the GPU's video processor, which
  is what the receiver's I420→RGB conversion expects. Probe pictures keep their detail (1650–1920
  distinct colours in 2000 samples).
- **Receive path:** measured before changing anything: handling a received frame (BGRA conversion
  already done by LiveKit, copy to the shared texture) costs 0.5–1.8 ms; gaps between frames come
  from upstream. A GPU I420→RGB path would save under a millisecond, so it was not built.
- **Privacy:** nothing new leaves the PC; the encoder name in the status is the driver's, not the user's.

Measurements (one PC, local server, probe):

- Hardware encode: NVIDIA H.264 Encoder MFT, 1280×536 from a 3440×1440 monitor, 26–30 FPS (the source's
  rate), 1–4 ms per frame on the GPU (up to 17 ms right after a size change), nothing skipped,
  `nvidia-smi` encoder 1–2 % (0 % before M2).
- Screen-to-viewer latency (a 240 px window switching between two greys, timed until the watched
  picture shows it), all runs made while the game was running (A50): hardware medians **81–166 ms**
  in 8 of 17 runs and 203–500 ms in the other 9; software medians 68–417 ms, lower than hardware in
  11 of 15 paired runs. Single switches up to ~650 ms while the jitter buffer recovers. Budget: < 500 ms.
  **With the game closed** (2 runs, 2026-12-07): hardware medians **70 and 58 ms** (max 98 ms), software
  43 and 61 ms; 0 ms waiting for the encoder, 1–2 ms in it, pacer 0–5 ms per packet, jitter buffer
  24–45 ms, no huge frames or resends. The slow, noisy runs above came from sharing the PC with the
  game (A50), not from the hardware path.
  The companion now also logs the wait before
  the encoder, WebRTC's pacer delay per packet, huge frames, key frames and key-frame/resend
  requests every 5 s, to read in the in-game test.
- Reconnection: a 10–14 s server outage while live and watching recovers by itself in a few seconds
  after the server is back (LiveKit's own reconnect + A47); no Go live or Join needed again. How
  long LiveKit keeps retrying before giving up (then the broadcast shows "Failed") is not measured.

Open, not done in M2:

- A/V offset and the clap test need sound and picture compared at the viewer: by ear in game
  (TESTING.md checklist) for now, two PCs in M3.
- Hardware encoding tested on NVIDIA only; AMD/Intel encoders use the same Media Foundation path but
  are untested.

## Phase 4 audit (streaming, milestone 3: invites and hosting at home) — 2026-12-07

Scope: `InviteCode` (Cinema.Shared, new), the Watch tab's invite path and the Broadcast tab's
**Invite a viewer**, settings **Use this PC's Cinema server** / **Address for invites**,
`tools/hosting` (UPnP, DuckDNS, install/start/stop scripts), the probe's invite option. Server: LiveKit
1.13.11 with its own keys behind Caddy 2.11.9 (TLS-ALPN certificate), on the broadcaster's PC.

| # | Sev | Finding | Fix | Verified by |
|---|---|---|---|---|
| A53 | High | Design: a guest must never receive the host's API secret, yet every viewer needs a LiveKit token. | Invites carry a **subscribe-only** token for one room (random `guest-` identity, the host's chosen name, 10 min – 7 days), signed on the host's PC; the server checks the signature. Pasted codes are checked before use: prefix, size cap (6000), complete fields, address, room match, `canPublish` must be false, not expired; whitespace from chat wrapping is dropped. | 19 unit tests (round trip, expiry, wrong room, publish rights, damaged/oversized/foreign codes, wrapped lines) |
| A54 | Med | A pasted invite chooses the server the guest connects to, so a crafted code could send a guest's game to any address in clear text. | Invites are refused unless the address is `wss://`, or `ws://` to this PC or a private LAN address. Joining stays a button press, never automatic, and the Watch tab shows the server and room first. The invite's server learns the guest's IP address, like any server they join (PRIVACY.md). | Unit tests (scheme rules) |
| A55 | Med | LiveKit refused its keys file ("key file others permissions must be set to 0"): it checks Unix permissions, which Windows files never satisfy. | `Start-CinemaServer.ps1` writes the keys inline into the run's config, which stays in the user-only `%LOCALAPPDATA%\CinemaServer` folder (ACL: the user only). | Server starts with its own keys; requests without a token are refused (401) |
| A56 | Low | A VPN carrying all traffic sends the server's replies out through the VPN, so guests can't connect, and some VPN apps' split-tunnelling pickers can't open the private folder. | The start script warns when the default route is a VPN; Caddy is installed next to `livekit-server.exe` (git-ignored) rather than in the private folder, so both programs can be excluded. | Split tunnelling set up on the dev PC; server reachable through its public address |
| A57 | Low | Router forwards left open after hosting would expose the PC's ports indefinitely. | Forwards (TCP 443, TCP 7881, UDP 7882) are added over UPnP when the server starts and removed in a `finally` block when it stops (Ctrl+C, `Stop-CinemaServer.ps1`, or either program exiting). Firewall rules allow only those ports, for those two programs. The public IP is read from the router and refused if private or CGNAT. | Start/stop runs on the dev PC |
| A58 | Low | Release check before publishing: the DLLs carried the build folder's path (PDB location), a local path in a public download. | `PathMap` in Directory.Build.props maps the source folder to `/_/`. Follow-up (0.1.0.2 check): the SDK's **Source Link** map in `Cinema.Shared.pdb` still held the local folder path and the private master repo's URL with a commit id, in the published 0.1.0.0 and 0.1.0.1 zips too (the earlier scans missed it); Source Link is now off. | Release zip rescanned file by file (0.1.0.2): no local paths, private names or repo URLs |
| A59 | High | First in-game hosting test (user, 2026-12-08): going live and joining with an invite were both refused, "401 Unauthorized - invalid API key". The settings file still held the old `--dev` key `devkey` although the invite address had been filled in by **Use this PC's Cinema server**, so the broadcast token and the invite were signed with a key the server doesn't have. Cause: the button failed ("No Cinema server is set up on this PC"; the invite address was left from earlier), so the keys were never filled in. The game could not see the server folder at all: on the dev PC it had been created from a sandboxed tool session whose AppData writes other programs don't see (the same reason a VPN file picker reported "path does not exist"). Not a Cinema bug, but the message was too vague to tell; it now names the folder and what it holds. The failure only showed as a chat line, so the step looked fine. The invite did reach the server over the public address. | Keys are no longer copied: **Use this PC's Cinema server** turns on a mode that reads them from the server's private folder right before each token or invite is signed (and every few seconds for the Settings display), and clears any stored copy. The folder keeps the profile's normal permissions (Install-CinemaServer.ps1 no longer strips them). On the dev PC the key and name files were copied into the real folder. Settings shows "Keys: this PC's Cinema server (key …)". A 401 now adds what to do, in chat and on the Broadcast tab (`LiveText.Explain`, 4 unit tests). | Unit tests; in game: pending |
| A60 | Med | First successful hosting test (user, 2026-12-08, own game watching its own broadcast through the invite and the public `wss://` address): it works, but the picture took ~90 s to appear. (1) Join to first track: 15 s (joined 18:24:20, tracks 18:24:35); likely the media connection to the public IP looping back through the router (hairpin) before falling back, to be compared with a real guest. (2) Then 76 s with the viewer receiving and decoding 30 FPS and the sound playing, but **0 frames taken by the game** and the Watch tab still on "waiting for a broadcast", although the companion reports the broadcaster every second; then it appeared by itself (18:25:51) and ran at 27–30 FPS. The companion side looks right, so the plugin either did not receive or did not act on the status and surface messages for that time. | Plugin now logs, every 5 s while live or watching, the messages received by kind and the slowest handling time, plus when it first sees the broadcaster and the picture surface. Retest (user, 2026-12-08 18:30, same setup, video playing, no clicking away): **picture at once**: joined → tracks 6 ms → broadcaster seen 20 ms → surface 300 ms → 27–30 FPS to the game; pipe ~19 messages/s (mostly audio levels), handling 0.0 ms. Neither delay reproduced. The slow run was the first watch after the companion had been restarted ("Pipe is broken" after a plugin reload during a build) and the user clicking out of the game ended the wait; a queued pipe is suspected but not shown. Open until a slow join is seen again with these logs. | Retest in game (fast); slow case not reproduced |
| A61 | High | First friend test over the internet (2026-12-08): a guest watched the broadcast fine (also through a crop republish), but when the host stopped broadcasting and went live again in the same room, the guest's picture **froze** and did not pick up the new broadcast. Server log: host left 18:43:56, back 18:44:47 with the same identity and the same picture size (1280×688); the guest stayed in the room. Suspects: the viewer only announces a new surface when the size changes, and the same identity rejoining may confuse its "one broadcaster" tracking. | Probe check added (viewer stays while the broadcaster stops and goes live again in the same room at the same size, 640×360): **passes** (2026-12-08, 51 frames in 3 s, same surface generation), so not reproduced on one PC. Open: the friend's Cinema log (Watch stats: received vs handed to the game) will show which side stopped. Workaround: Leave, then Join. | Probe (not reproduced) |
| A62 | High | Second friend: Cinema shows only **Start companion**, which fails when pressed (message not yet seen). | Cause (their dalamud.log): the companion died at every start with "Access is denied" from `Process.EnableRaisingEvents` on the game process (`WatchParent`): their setup lets no other process open the game, not even its own child; the plugin then reported "did not respond in time". Watching the game is only a backup (the pipe closes when the game goes away, which ends the run loop; confirmed when the game was ended by force on the dev PC: the companion exited by itself). Now a warning instead of a fatal error. | Probe 66/66; tester's PC: pending 0.1.0.2 |
| A63 | Med | Friend test over the internet (2026-12-08, 1080p broadcast): the sound came **about 1 s after** the picture (lips before voice). Audio waits in four queues on the way, each with only an upper limit: the broadcaster's hand-off queue (20 × 10 ms = 200 ms, drop-oldest), LiveKit's AudioSource queue (200 ms), the mixer backlog (120 ms) and the viewer's playback buffer (cleared only above 250 ms). A queue that a hiccup fills stays full, because audio then arrives exactly as fast as it plays, so the delay builds up and never shrinks; together about 0.8 s plus network and device, while video arrives in ~120–200 ms. Not measured yet: no audio queue figures were logged. | Queues kept short: hand-off 60 ms, LiveKit 100 ms; the viewer skips incoming 10 ms frames when its buffer passes 120 ms until it is back at 60 ms (a brief skip instead of a lasting lag). Logged every 5 s: broadcaster audio queued (avg/max, drops); viewer WebRTC audio jitter buffer and playback buffer (avg/max, frames skipped). | Unit tests; probe 66/66 (2026-12-08, one PC): audio queued 0–10 ms at the broadcaster, WebRTC audio jitter buffer ~70 ms, playback buffer 10–20 ms, nothing skipped, so no build-up without a real network; over the internet: pending (testers' logs). Testers: the U.S. viewer's lag stayed constant (fits full queues); the Brazil viewer's grew until it stuttered, see A64 |
| A64 | Med | Same test: the viewer in Brazil saw the delay grow until the stream stuttered. Server log 19:39: "remote bwe: channel congestion detected" for that guest only; the broadcaster side was steady (24–25 FPS at 1920×1080, 6.5 Mbit/s target, no resend or key-frame requests). Cinema publishes **one** video layer (no simulcast since A45; the hardware encoder makes a single stream), so the server cannot give a slower viewer a lower quality and can only queue or drop. The host's upload also carries one full copy per viewer. | For now: 720p · 30 FPS (~2.5 Mbit/s) is the setting to use for internet viewers (TROUBLESHOOTING/README). Open: a second, lower layer (simulcast from the hardware encoder, or a software low layer) so the server adapts per viewer. | — |
| A65 | Low | Same test: the host, watching their own broadcast, stayed on "waiting for a broadcast": the Watch tab still held an older saved invite for a different room ("Aza comere" while broadcasting in "Party time"), so the game sat in an empty room. Server log confirms. | The Watch tab now warns when the saved invite's room differs from the room you are broadcasting in. | Build; in game: pending |
| A66 | Med | 0.1.0.3 test, US viewer, 1080p broadcast: sound still behind the picture, less than before. Viewer log: Cinema's playback buffer stayed at 10 ms (A63 fix working), but WebRTC's **audio** jitter buffer grew to ~0.6 s in the first minute and settled near ~220 ms, while the **video** jitter buffer settled near ~85 ms. Add the 60 ms output device latency, and sound plays ~0.2 s behind the picture once settled (~0.5 s early on). The viewer shows each picture the moment it is decoded; nothing lines the two up. (The logged jitter figures are averages since joining; the settled values are worked out from how they change.) Brazil viewer was still on 0.1.0.2 and broadcast was still 1080p, so A64 not retested. | Lip sync on the viewer (`LipSync`, `JitterDelayMeter` in Cinema.Shared): once a second it reads both jitter buffers as **current** values (change in WebRTC's running totals), adds the playback buffer and 60 ms device latency to the sound and a 20 ms display estimate to the picture, and holds pictures back by the difference: halfway steps, 20 ms dead band, capped at 500 ms, at most 30 frames waiting (oldest dropped). With no hold, frames go straight through as before. Flushed when the broadcaster changes or leaves. Logged in the 5 s Watch line. Playback buffer marks lowered to 80/40 ms: a run left it sitting at 90 ms (it stays wherever the first burst leaves it below the mark). | 6 unit tests; probe 66/66 twice (2026-12-08): with the buffer at 90 ms, pictures held 50–136 ms, 0 dropped; after 80/40, playback 10–20 ms and sound ≈ picture (~138 ms each), hold 0–29 ms. In game: verified 2026-12-08 with the 1.5 s cap (A68) |
| A67 | Low | Tester report: a "black rectangle" stayed in the courtyard. It was a placed Cinema screen: screens are saved per location and were drawn whenever Cinema was on, as a dark panel when nothing was playing (by design since Phase 2). The tester toggled Cinema off for only 3 s and 10 s (log), so it reappeared each time. | Screens with nothing playing are no longer drawn, except while the Screens tab is open (so they can be placed); the tab text says so. | Build; in game: pending |
| A68 | Med | 0.1.0.4 in game, Brazil viewer, 720p broadcast (log 2026-12-08 20:49–20:52 host time): lip sync ran and held pictures 300–500 ms with 0 frames dropped, but WebRTC's **audio** jitter buffer on that link was 340–1120 ms against 40–340 ms for video, so for parts of the session the difference passed the 500 ms cap (up to ~830 ms) and sound was still up to ~0.3 s behind. Cause of the large audio buffer not known yet (long, uneven link; audio and video packets may be delayed differently). | Cap raised to 1.5 s (tester: "better", asked for a higher limit). Held pictures bounded by memory: at most 256 MB and 60 frames (1080p: ~1 s; 720p: the full 1.5 s); past that the oldest is dropped. Still open: why the audio buffer grows so much more than the video one on long links. | Unit tests; probe 67/67 (2026-12-08); **in game: verified 2026-12-08** (Brazil viewer on 0.1.0.5, 720p broadcast: "the lip sync is perfect") |
| A69 | Med | New tester (Panda), watching: "Could not open the capture texture (0x80070057)". E_INVALIDARG from `OpenSharedResourceByName` in the game: the game could not open the texture the companion shared. The companion already picks the game's GPU by its LUID, so likely causes are: the LUID lookup failed (log: "Game adapter LUID not found"), a GPU or driver that refuses this kind of shared texture, or the game running under a translation layer (Mac or Linux, Wine/DXVK), where shared D3D11 textures by name are not supported. Tester: Windows desktop, RTX 4090, no graphics add-ons, and **the local preview fails too**, so it is the game opening any texture shared by name, not watching. Their log: companion on the RTX 4090 (no "LUID not found" warning), video received at 30 FPS, the game took only the first frame. The game-side error was never logged. | The failure is now logged (Warning) with the game's GPU LUID and the graphics modules loaded in the game (name, version, whether from the Windows folder; no paths). Next: the tester's log from a build with this. Tester log from 19:58 on 0.1.0.4: same (surface 1280×688 accepted, then 0 FPS handed to the game for 5 min while ~23 FPS arrived). **Fallback:** surfaces now carry the companion's NT handle (protocol 4); if opening by name fails, the plugin duplicates that handle out of the companion process (it started it, so has full access) and opens it with `OpenSharedResource1` (`SharedHandleOpener`, linked into the probe). The first time this rescues a texture it is logged. | 229 unit tests; probe "texture opens by duplicated handle" passed in 3 runs (2026-12-08); in game (tester): pending |
| A70 | Med | A69 on 0.1.0.5: the tester's log shows **both** routes fail with 0x80070057 (by name and by duplicated handle) in the preview. Graphics modules are all Windows' own (d3d11 10.0.26100.9818, dxgi 10.0.26100.10068) plus NVIDIA nvapi 32.0.16.2101: no add-ons. The companion matched the game's GPU by LUID (it logged the RTX 4090 by name, which happens only on a match). So the game's device rejects this texture itself, on the same GPU. Works on RTX 4070 SUPER, RTX 5080 and RX 6950 XT (other testers). Likely a driver-level refusal of NT-handle + keyed-mutex textures on that PC; cause not proven. | **Shared-memory fallback for watching** (`FrameMemory` in Cinema.Shared: named section, 64-byte header, BGRA, seqlock): when both GPU routes fail for the watched picture, the plugin sends `UseFrameMemory`; the companion's viewer writes each picture into shared memory instead of the texture and announces it (`WatchSurface.MemoryName`); the plugin uploads it with `UpdateSubresource`, keeping a copy only if it was not overwritten meanwhile. Once per watch; logged on both sides. **Not covered: the local capture preview** (its pictures are on the GPU; that would need a readback), so on such PCs the preview stays black while watching works. | 237 unit tests (8 new); probe 69/69 (2026-12-08): viewer switched on request, 59 pictures in 3 s through shared memory, none black; **in game: verified 2026-12-08** (tester log: both GPU routes failed at 20:50:11.295, shared memory requested 27 ms later, new surface 24 ms after that; then 22–23 FPS handed to the game, lip sync holding 65–197 ms; tester: "it works") |
| A71 | Med | A70 left the **local capture preview** black on PCs whose game refuses shared textures (Panda's log, 0.1.0.6: preview fails by name and by handle in every capture session). | **Shared-memory fallback for the preview**: when both GPU routes fail for the current capture surface, the plugin sends `UseCaptureFrameMemory(session)` once per session; the companion copies each cropped picture into a CPU-readable staging texture, maps it and writes it into `FrameMemory` (row pitch packed), then announces `CaptureSurface.MemoryName`. The companion remembers the mode: later capture sessions start in it. The broadcaster still encodes from the GPU copy, so broadcasting is unaffected. Cost on such PCs: one GPU→CPU copy per preview picture. | 240 unit tests (padded-row packing, validator, IPC round trip); probe 74/74 (2026-12-09): preview switched on request at 3440×1440, 47 pictures in 3 s through shared memory, none black; the next capture started in shared memory by itself; in game: **picture verified 2026-12-09** (tester screenshot: 3840×2088 window preview shown where it was black; the window was still, so 0 FPS; then **moving pictures at 24 FPS** from a 31 FPS source, same tester) |
| A72 | Low | Feature (user): the broadcaster could see only how many were in the room, not who, without joining as a viewer. | `LiveStatus.ViewerNames`: the display names of the others in the room (names they chose in the invite or Settings, never character names; unusable names show as "Guest"), sorted, at most 50 (`LiveLimits.MaxListedViewers`; the count stays exact, the Live tab adds "and N more"). Validated like display names. Shown under the room line on the Live tab while live. Refreshed when someone joins or leaves and with each stats report. | Unit (validator, round trip); probe 74/74 (2026-12-09): the broadcast listed the viewer by its invite name ("Probe guest"); in game: pending |
| A73 | High | Tester on Linux (Wine/Proton): the companion quit at startup, `EntryPointNotFoundException: CreateDirect3D11DeviceFromDXGIDevice` in d3d11.dll (Wine's d3d11 has no Windows.Graphics.Capture interop), so nothing worked, not even watching. | The WinRT capture device is now optional: without it the companion runs **watch-only** and a capture request fails with a clear message ("Screen capture does not work under Wine/Proton…"). Wine is detected (`ntdll!wine_get_version`); there the viewer sends pictures through shared memory from the start (A70), since cross-process shared textures are unreliable under DXVK. Technique note: MogCast works on Linux because it decodes in the game process and uploads on the CPU, never sharing GPU textures between processes; the shared-memory route is Cinema's equivalent (no code taken). **Unknowns under Wine:** the LiveKit native library and WASAPI playback; only a Linux tester can check. | Build; in game (Linux tester, 0.1.0.7, 2026-12-09): **the companion now starts** (status "Ready" where 0.1.0.6 quit at startup); one 280 ms UI hitch logged, cause not known (likely the companion starting under Wine); watching not yet tried |
| A74 | Med | Feature (user): invite codes (400–600 characters) were too long for the game's chat box, and inviting meant typing a name on the Live tab. | **Short codes** (`cinema2:`, about 170 characters): the token is deterministic, so the code carries only its inputs (server, room, guest name, API key, 8-byte guest id, issue time, lifetime) and the 32-byte signature; the guest rebuilds the identical token (`DevToken.Unsigned`) and the server checks the signature as before. Old `cinema-invite-1:` codes still parse. **Right-click a player → "Invite to Cinema"** (Dalamud `IContextMenu`, shown only when a server, keys and room are set): makes a code for that player (shown in the room by first name; room = the one you are live in, else the saved room; lifetime = the Live tab's choice) and copies a ready `/tell Name@World code` line. **Cinema never sends chat** (user decision 2026-12-09): the player pastes and presses Enter. **Incoming tells** containing a short code (`ChatMessageUnhandled`, `TellIncoming` only) open a prompt naming the sender, room, server host and expiry, noting that joining shows the server your IP; nothing joins until Join is pressed; each code is offered once. | 245 unit tests (fits a 500-character tell; rebuilt token equals the signed one; old codes still work; found inside a tell; cut-off or altered codes refused); probe 74/74 (2026-12-09): a 171-character short code made and read back, and **the server accepted the rebuilt token** (the viewer joined with it over `wss://`); in game (2026-12-09): **"Invite to Cinema" appears** in the friend-list menu on the host; correctly absent for a viewer with no server set up; **a viewer joined with a short code sent by tell and sees and hears the broadcast**; **joining through the Join prompt verified** (tester left, forgot the old code, got a fresh invite by tell and pressed Join) |
| A75 | Low | Tester: capturing a browser, Source FPS fell to 0 whenever the game was in front (browsers stop drawing fully covered windows), with no hint why. | While a **window** is captured and the source has sent no picture for 5 s, the Broadcast tab shows a wrapped warning under the stats: no new pictures; browsers stop drawing a completely covered window; turning off the browser's hardware acceleration can fix it (it did for the tester: Source FPS stayed up with the game in front), or leave part visible / use another monitor (the Firefox `widget.windows.window_occlusion_tracking.enabled` setting did not help one tester, so the hint does not promise it). Worded as a possibility, since a still window also sends nothing. Monitors are not flagged. | Build; in game: pending |
| A76 | High | Feature (user): friends could not host; hosting needed DuckDNS, scripts, an administrator PowerShell and router setup. | **Hosting engine** (step 2 of easy hosting; no UI yet). `HostPlan` (Cinema.Shared): pinned programs (LiveKit 1.13.11, Caddy 2.11.9) with SHA-256 checksums from their official release checksum files, re-verified 2026-12-09; address classification (public / private = double NAT / shared = CGNAT / invalid) with plain-language problems; key generation (key name + 256-bit secret); `livekit.yaml` (signalling on 127.0.0.1 only, media TCP 7881 / UDP 7882, public IP advertised) and `Caddyfile` (`admin off`, no redirects, TLS-ALPN only, `profile shortlived` IP certificate, `default_sni`). `HostEngine` (companion): downloads to `%LOCALAPPDATA%CinemaHost`, refuses anything whose checksum differs or that is over twice the expected size, extracts only the exe; firewall rules for the two programs and three ports with **one Windows permission prompt** (elevated PowerShell, encoded command); start = UPnP (physical adapter only, replies and control URLs must be on the home network) → address check → three router forwards → both programs in a kill-on-close job object (they end with the companion) → waits for LiveKit and for a certificate valid for the IP (checked the way a guest connects, with no server name); stop = end programs, remove forwards; a program that dies is noticed within a second and cleaned up. Messages `HostPrepare/AllowFirewall/Start/Stop/Status`, `HostController` in the plugin. | 267 unit tests (classification, keys, both configs, pins, checksum, messages, controller); **end to end on a real router 2026-12-09** (probe `CINEMA_PROBE_HOST=1`, all checks pass): both programs downloaded and matched their checksums, keys made, firewall rules added after one Windows prompt, router (TP-Link) reported a public address, three ports opened, certificate valid for the IP, **a guest joined through a 155-character invite to `wss://<public IP>`**, stop closed the ports and left no server program running |
| A77 | High | Feature (user): hosting had to be usable by people who are not technical. | **Host from this PC** (step 3 of easy hosting). Settings shows the hosting section first, with numbered steps: 1. Set up (download with a progress bar), 2. Allow through the Windows firewall (one prompt), 3. "Broadcast through this PC", plus a status line and plain-language problems. While it is on, Go live starts hosting, waits for it (the Live tab shows each step, the button cannot be pressed twice, 3-minute limit), then broadcasts; when that broadcast ends, hosting stops and the router ports close. Hosting the player started by hand ("Test hosting now") is never stopped by this. Keys are read from the host folder, never copied into settings; invites use the public address, the last one remembered so invites work before going live (guests can join while the host is live). The manual server fields stay as "Your own server (advanced)", hidden while hosting is on. `HostAutoRun` (shared, tested) holds the start/wait/stop rules; `HostController.Start` reads Starting at once so an earlier failure is not taken for the new attempt; the companion reports `Prepared`, caches the firewall check (it starts PowerShell) and sends download progress in whole percents. | 271 unit tests (auto-run: waits then goes live, stops after the broadcast, leaves manual hosting alone, failure/timeout/companion-lost/send-failed clean up; strict keys-file parsing). Probe 74/74 and hosting probe all pass after these changes (2026-12-09). In game: pending |

- Checked: certificate obtained from Let's Encrypt; `https://<name>.duckdns.org` answers through the
  public IP (hairpin) and the loopback; LiveKit's `/rtc/validate` refuses a request without a token.
- **Not yet checked:** a guest joining through an invite over the public address (in game or with the
  probe's invite option), and the two-PC acceptance items. Released as a testing build before these.
