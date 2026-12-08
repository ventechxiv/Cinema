# Testing

## Automated

| Suite | Command | Covers |
|---|---|---|
| Unit (190 tests) | `dotnet test tests/Cinema.Tests` | IPC framing round-trips, hostile payloads (bad lengths, unknown types, path-like ids, foreign texture names, NaN stats), token checks, region clamping, quality presets, CaptureController (consent gate, source selection, lifecycle, generations, stop reasons, disconnect, live options), audio mixer (prime, underrun, resync, clipping, gain/mute, meters, stereo order, concurrency), audio resolution, mic-consent rules, hostile audio messages, world-screen geometry (corners, facing, projection, angle wrap, snapping, sanitising), layout undo/redo (one step per drag, depth cap, limits), per-location storage and keys, dev tokens (claims, signature), server/room/name checks, LiveController (consent, capture tie, stale ids, companion loss), protocol v3 live/watch messages incl. hostile values |
| Capture probe | see below | Launched exactly like the plugin (shared pipe + launch code, apphost on the XIVLauncher runtime): process name, runtime, + real GPU: handshake, enumeration, monitor capture, FPS cap, non-blank frames, live region change, stats, stop, window capture, region apply/lift on a still window, audio (app list, one-app capture level, live volume and mute, desktop mode excludes the parent tree, mic on/off live, A/V timestamps, no levels after stop), auto-stop on window close, live (with a server URL: refused without its capture, go live, watch on the same companion, picture detail, sound track, viewer count, broadcast crop, capture stop ends the broadcast, leave), shutdown |

```powershell
dotnet build Cinema.slnx
dotnet build tools/Cinema.CaptureProbe
dotnet tools/Cinema.CaptureProbe/bin/Debug/net10.0-windows/Cinema.CaptureProbe.dll src/Cinema.Plugin/bin/Debug/capture/Cinema.Capture.dll $env:TEMP ws://127.0.0.1:7880
```

The probe opens and closes Microsoft Paint for the window test and writes two sample frames
(`cinema-probe-monitor.bmp`, `cinema-probe-window.bmp`) to the folder given. For the audio checks it
plays a quiet 440 Hz tone (−20 dBFS) for a few seconds and briefly opens the **default microphone**
(levels only; nothing is recorded). The desktop-exclusion check is skipped if other audio is playing.

The third argument (a LiveKit server URL) enables the live checks; start a local dev server first
(SELF_HOSTING.md). Without it they are skipped. The live checks write `cinema-probe-watch.bmp` and
play the tone muted on the viewer side.

### Last results — 2026-12-07 Phase 4 milestone 1 (AUDIT A37–A44)

- Unit: 190/190. Probe: 51/51 (one skip: desktop exclusion, other audio playing), 3 runs, against
  livekit-server 1.13.11 `--dev` on loopback: live in 268–601 ms; 25–29 FPS sent at 1280×536 (from a
  3440×1440 monitor, 720p preset); viewer 15–22 FPS on the same PC (software VP8 both ways);
  1184–1458 distinct colours per 2000 samples in the watched frame; crop to 640×360 reaches the viewer;
  capture stop ends the broadcast and the viewer goes back to waiting.

### Last results — 2026-12-06 Phase 2 (audio, AUDIT A20–A24)

- Unit: 121/121. Probe: 38/38 — one-app tone captured at −20.0 dBFS; 50 % → −26.0; mute → silence;
  desktop mode did not hear the probe's own tone (−100 dBFS); mic (Shure MV7, default) on and off
  live; audio 11.8 ms old at capture, video −11.5 ms (WGC future-stamps frames); 0 underruns,
  0 resyncs; no levels after stop; companion exit 82 ms.
- In game (user, 2026-12-06): checklist items 1–9 pass, mic meter follows speech. Frame-time item open.

### Last results — 2026-12-06 after the apply-region fix (AUDIT A18–A19)

- Unit: 82/82. Probe: all checks passed on two runs, including the new still-window checks
  (applying a region re-crops at once; lifting it shows the full window at once), while the
  in-game companion held the emergency hotkey. Shutdown 70 ms.
- In game (user, 2026-12-06): Apply region works — the preview switches to the crop.

### Last results — 2026-12-06 after the region editor (AUDIT A13–A17)

- Unit: 82/82 (region geometry, robustness fuzz of 5,000 drags). Probe: 23/23 — companion shows
  as `Cinema.Capture`, runs on XIVLauncher's runtime, exits 84–370 ms after Shutdown.
- In game (user, 2026-12-06): plugin loads, companion connects, 4 capture sessions and the emergency
  hotkey worked (from the Dalamud log). Region editor not yet tried in game.

### Last results — 2026-12-06 after the Phase 1 audit (docs/AUDIT.md)

- Unit: 59/59. Probe: 20/20, now using the plugin's own pipe code and XIVLauncher's runtime;
  30.0 FPS at cap 30, region-outside-source reported instead of showing the full source.

### Earlier results — 2026-12-06 (RTX 4070 SUPER, Windows 11 26300, 3 monitors)

- Unit: 52/52 passed.
- Probe: 17/17 checks passed. Monitor 3440×1440 at 28.7 FPS (cap 30); region 640×360 re-announced
  live; companion copy ≈ 0.7 ms CPU; window capture 2738×1145; closing Paint → `SourceClosed`.
  First run found that `GraphicsCaptureItem.Closed` did not fire for Paint; a 1 s liveness check
  was added and the check now passes.
- Parent-exit: companion exited 59 ms after its parent process was killed. Started without the
  plugin's arguments it refuses to run (exit 2).

## In-game checklist (Phase 1) — all items passed, user 2026-12-06

1. Enable the dev plugin; `/cinema` opens; no errors in `/xllog`.
2. Broadcast tab shows "Ready" within a few seconds and lists monitors and windows.
3. Start is impossible until a source is chosen; the confirmation dialog appears every time.
4. Preview shows a window (e.g. a browser) live and smooth; indicator appears at the top.
5. Toggle cursor and change FPS: preview updates without restarting. To see the FPS change,
   capture a window that is always moving (a playing video) and watch **Preview FPS** under the
   preview while moving **Max FPS**: at 10 it reads about 10, at 30 about 30. (A still window reads
   near 0 because nothing new arrives.)
5a. Region: tick "Capture only a region" while previewing a window → the editor opens on the full
    window; draw a box, drag it, drag edges/corners, type exact values, Apply → preview shows only
    that part. Stop, restart the app, start again → the region is remembered. "Use whole source" clears it.
6. Close the captured window → capture stops, chat says why.
7. Ctrl+Shift+F12 with the game unfocused → capture stops.
8. `/cinema stop` works.
9. While running, Task Manager shows **Cinema.Capture** (Details tab: `Cinema.Capture.exe`).
   Disable the plugin while capturing → it disappears.
10. Performance: `/cinema` → **Settings**; the Diagnostics table's first row is **Game frame time**.
    Stand still somewhere quiet. Note it with no capture running, then start capturing a playing
    video at Max FPS 30, return to Settings and note it again. Report both numbers and the game's
    FPS limit. Recorded in PERFORMANCE.md.

## In-game checklist (Phase 2: audio) — all items passed (user, 2026-12-06)

Turn Cinema off and on in Dalamud first so the new build loads.

1. Broadcast tab shows an **Audio** section: Sound = "Automatic (match the source)", a Microphone
   checkbox (unticked) and a device list.
2. Pick a window that plays sound (e.g. a browser with a video). Start: the dialog says
   "Sound: audio from <app>". Capture → the meter under Sound moves while the video plays, and stays
   still when it is paused.
3. Volume slider and Mute change the meter live. FFXIV's own music/sounds never move the meter.
4. Sound = "Everything except FFXIV": other apps move the meter, the game does not.
5. Sound = "One application": the list shows apps with audio (♪ = playing). Pick one → only it moves the meter.
6. Microphone, before starting: tick it → the start dialog has a separate, unticked "Also capture my
   microphone" box. Start without ticking it → no mic. Start with it ticked → mic meter moves when
   you talk, indicator shows **MIC ON**.
7. Microphone during a capture: tick it → a separate confirmation appears; Cancel leaves it off.
8. Stop (any way) → MIC ON disappears, and the Microphone box is unticked for the next capture.
9. Settings → Diagnostics: "Audio age at capture" shows two small numbers and an offset; underruns stay near 0.
10. Note game frame time with audio + mic on vs. off (as in Phase 1 item 10).

## In-game checklist (Phase 3: world screens) — items 1–18 passed (user, 2026-12-07)

Turn Cinema off and on in Dalamud first. Use an ordinary zone first (e.g. a city), then your house.

1. **Screens** tab shows "Experimental" and "Here: <zone name>".
2. Pick "Wall screen (3 m)" → **Add screen in front of me**. A dark panel appears ~3 m in front of
   your character at head height, facing you. Turn the camera and walk around: it stays put in the
   world with correct perspective (no swimming or jitter).
3. Start a capture (Broadcast tab): the screen shows the picture. Text reads correctly (not
   mirrored). From behind, the screen is dark grey.
4. Select the screen: drag Position / Turn / Tilt / Width (Ctrl+click a field to type a number) —
   the screen follows live. **Undo** puts back a whole drag in one step; **Redo** reapplies it.
5. Tick **Snap**: values move in steps (0.25 and 15° by default).
6. Size buttons, **Face me**, **Move in front of me**, the visibility box, **Delete** then **Undo**.
7. Walk so a wall, pillar or another character is between the camera and the screen: that part is
   hidden. Tick "Show hidden parts in red": the hidden parts turn red instead. Note anything that
   is hidden wrongly, flickers, or the whole screen vanishing.
8. Open a game window (character, map) over the screen: the screen is not drawn over it. Cinema's
   own window stays on top of the screen.
9. With a screen visible, resize the game window or switch windowed ↔ borderless: the game keeps
   rendering normally and the screen is still in place.
10. Change the resolution or the upscaling setting (dynamic resolution / FSR / DLSS) and check
    the red view in item 7 still lines up with walls.
11. Teleport away: screens are gone and "Here" changes. Come back: they return. In housing: place a
    screen in your house or apartment, leave and come back; a different plot/room does not show it.
12. Turn Cinema off and on: screens are still there.
13. Expand **Screen diagnostics** and report the Camera line ("camera matrix N matched within X px")
    and the Depth line.
14. Note game frame time (Settings → Diagnostics) with 4 screens visible while capturing vs. none.
15. Zone in and out about ten times with screens placed: no slowdown, errors or crash.

Follow-up checks after the 2026-12-07 fixes:

16. Press the game's hide-UI key with a screen visible: the screen stays, Cinema's window hides,
    and the capture indicator stays while capturing. In group pose the screen also stays.
17. "Forward 5 cm" / "Back 5 cm" move a selected screen out of / into a wall.
18. With "Show hidden parts in red" on, turn the camera quickly around a wall-mounted screen: it stays
    normal (no red). A character or pillar in front of it still turns red/hidden, and the screen is
    hidden by walls and ceilings from other rooms or floors (including from behind its own wall).
    Screen diagnostics → "Camera position": the two positions should be about 0.0–0.5 apart.

## In-game checklist (Phase 4 milestone 1: go live and watch on one PC) — first run 2026-12-07

First run (user): items 1–4, 6, 7 passed. 5 not done yet (how to adjust the region was unclear). 10
failed — libwebrtc lines at INF: the A44 fix had been written but not built into that run. Watch
showed 8 FPS of 24 sent → A45. 8 and 9 not done.

Second run (user, 2026-12-07): item 5 passed — the applied region shows on the Watch tab and on a
world screen. A screen hidden entirely by the depth check in a housing ward led to A46 (fixed, verified
the same day). Third run: item 10 passed (no libwebrtc lines at normal level; OpenH264 warnings moved to
Debug afterwards). Stats: 20–24 FPS shown for the first ~70 s, then 11–16 FPS once the encoder was
CPU-limited (A45). Item 8 (uncapped, ~50 FPS): capturing 18.36 ms, live 20.01 ms, live + watching
19.31 ms (PERFORMANCE.md). Item 9 optional, not done. **Milestone 1 checklist complete.**

Needs the local dev server running (SELF_HOSTING.md). Reload the plugin first so the new companion starts.

1. Settings → Streaming server → **Use local dev-server keys**. Address shows `ws://127.0.0.1:7880`; the secret is hidden.
2. Broadcast → start a capture with sound → Room `test` → **Go live…**. The dialog names room, server, picture, region (if any), sound and mic. Go live → "● LIVE in room "test"", LIVE in the header and indicator, preview label "LIVE · this is being broadcast".
3. Watch → Room `test` → **Join** → your own capture appears with "Watching <name>"; the indicator says 1 in room; sound plays (unmute) and volume/mute work.
4. With a world screen placed: it shows the watched stream while watching, and your preview again after **Leave**.
5. While live and watching: Adjust the region on the preview. The Watch picture must **not** change while you drag; after Apply it switches to the new crop within a few seconds.
6. Stop the capture (button, `/cinema stop` or Ctrl+Shift+F12) → chat "Broadcast ended because the capture stopped."; the Watch tab goes back to "waiting for a broadcast".
7. Leave → screens and Watch tab return to idle; nothing LIVE anywhere.
8. Frame time (Settings → Diagnostics, 30 FPS cap): capturing only vs live vs live + watching.
9. Rough latency: put a millisecond clock on the captured screen, screenshot the preview and Watch picture together, compare.
10. `/xllog`: no stream of "[Capture] … libwebrtc" lines at the normal level; no errors.
