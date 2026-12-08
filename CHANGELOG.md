# Changelog

## Unreleased (Phase 4, milestone 1 — in development, not yet checked in game)

- **Go live** (Broadcast tab): stream the running capture to a room on your own LiveKit test server,
  after a separate confirmation naming the room, server, picture, sound and microphone. LIVE shown
  in the capture indicator, window header and preview. Ends whenever the capture ends.
- Viewers get the saved region; while you edit the region they keep the previous one.
- **Watch** tab: join a room, see and hear the broadcast, volume/mute. World screens show the watched
  broadcast while you watch.
- **Settings → Streaming server**: server address, test-server keys (one button for a local
  `--dev` server), display name. No default server.
- Companion: GPU crop/scale for streaming, LiveKit (Livekit.Rtc.Dotnet 0.1.9) publishing and
  receiving; protocol v3. Software encoding for now (hardware H.264 is milestone 2).
- Phase 4 audit A37–A44 (docs/AUDIT.md). 190 unit tests; capture probe has a Live section (51 checks).

## Unreleased (Phase 3, verified in game 2026-12-07)

- **Screens** tab (experimental): place virtual screens in the world that show your capture
  preview. Add in front of you from presets (1.5 / 3 / 5 / 9 m), edit position, turn, tilt, roll and
  width with numbers or by dragging, snapping, undo/redo, face me / move to me, hide, delete, opacity.
- Screens are hidden behind walls and characters (game depth) and under game windows; both can be
  switched off, and a red debug view shows what is being hidden.
- Saved per zone, or per world/ward/plot/room in housing. Only you see them.
- Screens stay when the UI is hidden or in group pose; "Forward / Back 5 cm" to pull a screen off a wall.
- Wall-mounted screens no longer flicker hidden while the camera turns (depth allowance on the front face only).
- 149 unit tests. Phase 3 audit (docs/AUDIT.md A25–A36). `/cinema` help text fixed (showed "â€”").

## Unreleased (Phase 2)

- Audio capture in the companion (NAudio 3.3, WASAPI process loopback): the captured window's app,
  one chosen application, or everything except FFXIV and Cinema. Mixed to 48 kHz stereo in 10 ms frames.
- Optional microphone: off by default, its own consent at start and mid-capture, never saved as on,
  off after every stop, "MIC ON" in the capture indicator.
- Volume (0–200 %), mute and peak/RMS meters for source, mic and mix; Diagnostics show the
  capture-side A/V offset, underruns, resyncs and clipping.
- Protocol version 2 (audio messages). 121 unit tests; probe 38 checks.
- Phase 2 audit (docs/AUDIT.md A20–A24).

## 0.1.0.0 — unreleased (Phase 1)

- Phase 0 research, architecture, roadmap and documentation.
- Companion process `Cinema.Capture`: Windows Graphics Capture of monitors and windows, cursor
  toggle, FPS cap, live region crop, auto-stop when the source closes, system-wide emergency stop
  (Ctrl+Shift+F12), exits with the game.
- Plugin: authenticated named-pipe link to the companion, GPU shared-texture preview in the
  Broadcast tab, confirmation before every capture, persistent capture indicator, `/cinema stop`,
  diagnostics panel.
- Drag-to-select capture region on the preview (move/resize handles, exact values), remembered per
  monitor and per application.
- The companion now runs as `Cinema.Capture.exe` (visible by name in Task Manager) on XIVLauncher's runtime.
- MIT licence.
- Phase 1 audit (docs/AUDIT.md): fixed the companion failing to start in game (pipe options), crop
  region falling back to the full source, stale-session stop messages, a droppable StopCapture,
  and several robustness issues. Messages now carry a capture session id.
- Applying or lifting a region now shows at once, even when the captured window isn't changing
  (AUDIT A18); fixed a possible pipe deadlock between plugin and companion (A19).
- 59 unit tests; out-of-game capture probe (20 checks).
