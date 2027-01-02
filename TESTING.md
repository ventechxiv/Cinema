# Testing

## Automated

| Suite | Command | Covers |
|---|---|---|
| Unit (222 tests) | `dotnet test tests/Cinema.Tests` | IPC framing round-trips, hostile payloads (bad lengths, unknown types, path-like ids, foreign texture names, NaN stats), token checks, region clamping, quality presets, CaptureController (consent gate, source selection, lifecycle, generations, stop reasons, disconnect, live options), audio mixer (prime, underrun, resync, clipping, gain/mute, meters, stereo order, concurrency), audio resolution, mic-consent rules, hostile audio messages, world-screen geometry (corners, facing, projection, angle wrap, snapping, sanitising), layout undo/redo (one step per drag, depth cap, limits), per-location storage and keys, dev tokens (claims, signature), server/room/name checks, LiveController (consent, capture tie, stale ids, companion loss), protocol v3 live/watch messages incl. hostile values, hardware-encoder switch (old messages default to on), H.264 NAL scan and SPS/PPS prepend, view matrix with a zeroed 4th column (A51), frame pacer (A52), invite codes (A53–A54) |
| Capture probe | see below | Launched exactly like the plugin (shared pipe + launch code, apphost on the XIVLauncher runtime): process name, runtime, + real GPU: handshake, enumeration, monitor capture, FPS cap, non-blank frames, live region change, stats, stop, window capture, region apply/lift on a still window, audio (app list, one-app capture level, live volume and mute, desktop mode excludes the parent tree, mic on/off live, A/V timestamps, no levels after stop), auto-stop on window close, live (with a server URL: refused without its capture, go live, watch on the same companion, picture detail, sound track, viewer count, broadcast crop, capture stop ends the broadcast, leave, encoder named, screen-to-viewer latency with a switching window, a second broadcast with hardware encoding off, a second broadcast into the same room while the viewer stays (A61), watching through an invite with the 5th argument), shutdown |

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

An optional fourth argument watches for that many seconds instead of 4 (the companion logs encoder
and decoder stats every 5 s). For the latency check the probe shows a 240 px window in the main
monitor's top-left corner that switches between two greys about once a second (no fast flashing)
and times each change until the watched picture shows it.

**Hosting test (M3):** with `Start-CinemaServer.ps1` running, set `$env:CINEMA_PROBE_KEYS` to the
server's `livekit-keys.yaml` and add a fifth argument, the public address
(`… ws://127.0.0.1:7880 4 wss://<name>.duckdns.org`). The probe broadcasts on this PC's address and
watches through an invite code for the public one, the way a guest joins.

**Run the probe with the game closed** (it shows a test window and Paint, plays a tone and opens the
microphone, and it competes with the game for the GPU). Windows sends no new monitor frames while nothing
changes, so the probe shows its own small moving window in the main monitor's top-left corner (A123);
leave it uncovered. Latency figures from runs alongside the game are noisy (AUDIT A50).

**Outage test (by hand, M2):** run the probe with a long watch (`… ws://127.0.0.1:7880 45`); once it
prints "watching announced", stop the server, wait 10 s, start it again. Expect the log to show "the
server has our … track again after reconnecting", the viewer receiving again, and every check passing.

### Last results — 2026-12-21, after A128–A132 (A130–A132, released in 0.1.0.20)

- Unit: 513/513.
- **Hosting probe** (own server stopped): 31/31; ports closed and no server program left afterwards.
- **Main probe** (server from `Start-CinemaServer.ps1`), first run: 116 PASS, 2 FAIL: the known mono check
  (A113), and "every screen change reached the viewer" 5/10. Second: Windows Firewall was asking about the
  companion (first run from a new folder) and dimmed the whole screen, so the test's grey 200 was
  captured as 111 and never counted as "light". **Second run**, with a copy of the probe expecting the dimmed
  shades: 10/10, median 120 ms, max 136 ms; 117 PASS, 1 FAIL (mono). Not repeated on an undimmed screen.
- First runs of the `BrowserSound` (A128) and `MediaButtons` (A129) checks: all passed.
- Before running the probe from a new folder, answer the firewall question first, or this check fails.

### Last results — 2026-12-20, no outside address lookups (unreleased, AUDIT A126)

- Unit: 448/448.
- **Guest joins on the public address** (`CINEMA_PROBE_HOST=joins`, `CINEMA_PROBE_JOINS` joins, 10 by default;
  old and new companion in turn, times from the start of the join, median and range in ms):

  | Run | Connected | First sound | First picture |
  |---|---|---|---|
  | Before 1 | 50 (49–72) | 72 (60–88) | 85 (61–128) |
  | After 1 | 47 (45–78) | 75 (64–100) | 64 (59–114) |
  | Before 2 | 50 (48–82) | 75 (72–106) | 75 (59–116) |
  | After 2 | 48 (45–56) | 74 (57–85) | 69 (57–92) |

  All 40 joins were on UDP through the public address. The guest runs on the host's PC, so this shows no
  delay from the setting itself, not how a guest behind another router connects.
- **Hosting probe:** 31/31, with the join check: the answer names only 127.0.0.1 (before: Twilio and Google).
- **Main probe** (server from `Start-CinemaServer.ps1`): 107 PASS, 1 FAIL (known: mono, A113). The server's
  join answer names only 127.0.0.1, started from PowerShell 7 and 5.1.

### Last results — 2026-12-20, after restyle Part 1 (unreleased, AUDIT A119–A124)

- Unit: 448/448. Build succeeded. Windows drawn outside the game again: all views and three dialogs, style
  unchanged after PostDraw; 13/13 join-flow checks. Not drawn: the microphone dialogs, and the microphone part
  of the start dialogs.
- **Main probe** (server started under PowerShell 7): 106 PASS, 1 FAIL (known: listeners get mono, A113),
  1 SKIP (desktop exclusion: other audio was playing). 73 frames in 3 s in the first check; sound only at
  96 kbps: 194 kbps sent with RED, 96 without; latency median 188 ms, max 203 ms.
- **Capture part three more times:** 43/43 each, 74, 68 and 67 frames in 3 s.
- **Hosting probe** (own server stopped): all checks passed, with the new Sound only checks: live and heard by a
  guest on the public address, still live after 25 s, and hosting stops by itself when the audio stops.
- **`Start-CinemaServer.ps1`:** started and stopped in PowerShell 7.5.4 and Windows PowerShell 5.1; the three
  router forwards appear and are gone afterwards.

### Last results — 2026-12-20, restyle Part 1 (unreleased, AUDIT A115–A118)

- Unit: 439/439. Build: no warnings. Plugin-only change, so no probe run.
- Windows drawn outside the game with Dalamud's own ImGui and fonts: every view and the start-capture,
  go-live and start-audio dialogs; the ImGui style was unchanged after each window's PostDraw.
- Not covered there: the capture indicator, the corner screen, the remaining dialogs, any view during a
  running capture or broadcast, the gear button (Dalamud draws it), world screens, real chat.

### Last results — 2026-12-20, night (unreleased, AUDIT A114 final: 96 kbps, RED on)

- Unit: 429/429.
- **Audio cost** (`CINEMA_PROBE_AUDIOCOST`: 720p30 H.264 video at the 2500 kbps cap plus stereo music, 20 s
  measured after 6 s; rates include RTP headers, not IP/UDP's ~11 kbps at 50 packets/s):

  | Setting | Sent | Received | Lost | Concealed | Share of the video (2565 kbps measured) |
  |---|---|---|---|---|---|
  | RED on, 128 kbps (first A114 build) | 268 kbps | 264 kbps | 0 | 0 of 960,480 | 10.4% (33% of the 800 kbps 360p preset) |
  | RED off, 128 kbps | 137 kbps | 133 kbps | 0 | 654 of 960,000 | 5.3% (17%) |
  | **RED on, 96 kbps (chosen)** | 203 kbps | 200 kbps | 0 | 1,830 of 960,480 | 7.9% (25%) |

  RED sends every packet twice, so it doubles the sound's rate. No packet loss could be added (loopback
  to the local server), so what RED buys under loss is not measured; the few concealed samples are local
  timing, not loss. When hosting from this PC every viewer's copy leaves your connection, so these are
  per viewer.
- **Audio only, no picture** (`CINEMA_PROBE_AUDIOCOST_SET`, sent with RTP headers), for the Radio presets:
  RED off 64/96/128/160 kbps = 72/105/137/169 kbps; RED on = 139/203/267/331 kbps.
- **Main probe** on the final setting: 102 PASS, 2 FAIL. Video broadcast sound: encoder target 96 kbps, 194 kbps
  sent with RED's copies, DTX off. The failures: the known mono result, and "received 4 frames in 3 s" on
  plain screen capture, before any broadcast: the desktop was still, and capture only delivers changes
  (45 frames on a rerun of that part).

### Last results — 2026-12-20, evening (unreleased; probe changes after A114)

- Unit: 429/429.
- **Main probe, 5 runs** (server on this PC, game closed): each run failed only the known mono check
  (5 of 5); every other check passed in all 5. Second broadcast's picture (now with the probe's grey
  window in the crop): 5/5, 51–76 frames in 3 s. Noise (now judged on the median): 5/5, 8 of 8 seconds
  within 0.75 dB. "Desktop audio excludes the parent process tree" ran in run 1 (pass) and was skipped in
  runs 2–5 because other sound was playing on the PC (the probe prints SKIP).

### Last results — 2026-12-20, later (unreleased, AUDIT A113–A114)

- Unit: 429/429.
- **Radio-only probe in single-peer-connection mode** (`CINEMA_PROBE_RADIO`, `CINEMA_PROBE_RADIO_SPC=1`;
  the server log confirms the mode): tone −15.05 for −15.05 sent, spread 0.00 dB; noise −25.58 for
  −24.77, spread 0.04 dB; bursts after silences −15.0/−15.0/−100; **left-only tone still mono**
  (L −21.1, R −21.1); sender fmtp still without `stereo=1`. Not kept (A113).
- **Probe** (three runs; server on this PC, game closed). Third run: 103 PASS, 1 FAIL (the known mono
  result). New A114 check: video broadcast sound "encoder target 128 kbps", fmtp without `usedtx=1`;
  257–258 kbps on the wire, about twice the target, most likely RED's redundant copies (LiveKit's
  default for video broadcasts) plus packet overhead. Runs one and two also failed one check each that passed in the
  others: the second broadcast's last watched frame was black once (54 frames arrived), and one
  second of the noise test came in 1.7 dB low once, matching ~60 ms of concealed audio. Neither
  touches what A114 changed; both passed on the third run.
- Hosting probe not rerun: nothing in hosting changed since this morning's 22/22.

### Last results — 2026-12-20 (unreleased, AUDIT A93–A112; Radio Part 1)

- Unit: 428/428.
- **Probe** (real LiveKit 1.13.11 server on this PC; game closed): 102 PASS, 1 FAIL.
  - Earlier checks all pass, including A103's status endpoint (live with 1 viewer, 403 on a wrong
    password, not live after the broadcast ends).
  - Audio-only (A110/A111): session starts with no screen capture; meters at the tone's level
    (−20.0 dBFS); goes live in AudioOnly mode (no picture, no encoder, "audio only"); a probe listener
    gets sound and no picture and is told the broadcaster; 191 kbps sent and received at the High
    preset, 0.0% concealed; Ctrl+Shift+F12 (pressed by the probe) ends the session and its broadcast;
    a screen capture started during audio only ends it, and audio only ends a screen capture; a stop
    for an old session is ignored.
  - Radio sound (`RadioAnalysis`, Studio 256 kbps, DTX off, RED off):
    - 30 s 1 kHz tone: −15.05 dBFS received for −15.05 sent; spread 0.09 dB over 27 s. **No AGC.**
    - Steady noise: −25.58 dBFS received for −24.77 sent (0.8 dB below, as Opus codes noise);
      spread 0.04 dB over 8 s. **No noise suppression.**
    - Tone after each of four 2 s silences: first 100 ms −15.0, steady −15.0, silence −100 dBFS.
      **No gating or pumping.**
    - **FAIL, left-only tone:** L −21.1, R −21.1 dBFS: the stream is **mono** (each side 6 dB down,
      the two channels averaged).
    - Negotiated: sender `audio/opus 48000 Hz, 2 ch, fmtp "minptime=10;useinbandfec=1"` (no
      `stereo=1`); listener `fmtp "minptime=10;stereo=1;useinbandfec=1"`; 205 kbps average, target
      256 kbps; 384 of 3,265,920 samples concealed.
- **Hosting probe** (server stopped): 22/22 PASS, including A95 (Stop during Start ends in 39 ms),
  A96 and A106 (old install records count as set up; the next start updates the programs once,
  then records carry the program hash), invites and room codes over the public address.
- **In game (pending):** the Radio Part 1 checklist below; A93–A107 items as listed in AUDIT.md.

### Last results — 2026-12-15 (0.1.0.18, AUDIT A92)

- Plugin-only change (Settings buttons); the companion is unchanged since 0.1.0.16, so its probe
  results still apply. Unit: 317/317.
- **In game (pending):** Forget my own server clears the address and keys; Developer tools holds
  the dev-key button.
### Last results — 2026-12-09 (0.1.0.17, AUDIT A91)

- Plugin-only change (people lists); the companion is unchanged since 0.1.0.16, so its probe
  results below still apply. Unit: 317/317.
- **In game (pending):** host and viewers both see the host first as "★ name (host)".
### Last results — 2026-12-09 (0.1.0.16, AUDIT A87–A90)

- Unit: 317/317 (stable output size, screen codes, corner screen layout). Probe (game closed, video
  playing): 77/77, 1 skipped (desktop exclusion: other audio was playing). Hosting probe: 16/16.
- **In game (pending):** resizing the shared window slightly no longer restarts the encoder (A87);
  the plugin shows as KittyCast and `/kittycast` and `/cinema` both work (A88); a screen code
  copied on one PC is used on another (A89); the corner screen shows the broadcast while moving,
  moves, resizes, locks with click-through, and unlocks with `/kittycast corner` (A90).
### Last results — 2026-12-09 (0.1.0.15, AUDIT A86)

- Unit: 296/296. Probe (game closed, video playing): 77/77, with a room code going through the
  self-hosted server to the companion on port 7884. Hosting probe: 16/16.
- **In game (pending):** a friend joins from a room code as before.

### Last results — 2026-12-09 (0.1.0.14, AUDIT A85)

- Unit: 290/290 (release notes: parsing, unreleased sections skipped, wrapped lines, audit tags
  hidden, which versions show, the embedded changelog). The companion's code is unchanged since
  0.1.0.13 (its shared library only gained the changelog), so the probe results below still apply.
- **In game (pending):** after updating, "What's new in Cinema" opens once with the 0.1.0.14 notes;
  `/cinema changelog` shows every version; it does not open again on the next start.

### Last results — 2026-12-09 (0.1.0.13, AUDIT A84)

- Unit: 284/284. Probe (game closed, video playing): 77/77, all pass. The desktop-audio
  exclusion check skips itself while other sound plays.
- **Linux (verified in game):** a Wine viewer joined from a room code and saw the picture with sound.

### Last results — 2026-12-09 (0.1.0.12, AUDIT A83)

- Plugin-only change (join request certificate check, logging, footer text); the companion is
  unchanged since 0.1.0.10. Unit: 284/284.
- **Linux (pending):** a Wine player joins a Host-from-this-PC room from a room code. If it fails,
  their dalamud.log has a "Room code join" line with the reason.

### Last results — 2026-12-09 (0.1.0.11, AUDIT A82)

- Plugin-only change (Live tab notice); the companion is unchanged since 0.1.0.10, so its probe
  results below still apply. Unit: 281/281.
- In game (0.1.0.10): an FC member joined from a room code under their own name, over Host from
  this PC, once the host was live.

### Last results — 2026-12-09 (0.1.0.10, AUDIT A81)

- Unit: 281/281. Probe (game closed, video playing): 78/78, including "a room code gets a pass
  through the server's /cinema/join" (needs the route in the server's Caddyfile, SELF_HOSTING.md).
- Hosting probe: 16/16, including a wrong room password refused (403) over the internet path, a
  room code getting a pass, the host seeing who joined, and a real join under the chosen name.
- **In game (pending):** Live tab → Make a room code → Copy → post it in FC chat; a friend gets the
  Join prompt (or pastes it on the Watch tab) and appears under their Settings display name.

### Earlier results — 2026-12-09 (0.1.0.9, AUDIT A78–A80)

- Unit: 272/272. Probe (game closed, video playing): 75/75, including "the viewer sees who is in
  the room". A run with the video paused fails the picture checks (about 1 FPS): keep it playing.
- Hosting probe: all pass; the router read-back logs all three forwards on this PC.
- In game (0.1.0.8): a friend hosted on their own PC (another router brand) and the user watched at 1920×1044,
  29 FPS. The friend's first hosting run had its video ports unreachable; not explained yet.

### Earlier results — 2026-12-09 (0.1.0.8, AUDIT A75–A77)

- Unit: 271/271. Probe (game closed, video playing): 74/74.
- **Hosting probe** (`CINEMA_PROBE_HOST=1`, no other arguments needed; nothing else may use ports
  443, 7880–7882, so stop a self-hosted server first): downloads and checks the programs, makes keys,
  asks once for the firewall rules, opens the router ports, waits for the IP certificate, has a guest
  join `wss://<public IP>` through an invite, stops, and checks no server program is left. All pass
  on the home router.
- **In game (pending):** Settings → Host from this PC → 1. Set up, 2. Allow (Windows prompt),
  3. Broadcast through this PC; Go live shows the hosting steps and goes live; a friend joins by
  right-click invite; Stop broadcast closes hosting (Settings shows "Ready (not running)").

### Earlier results — 2026-12-09 (0.1.0.7, AUDIT A71–A74)

- Unit: 245/245. Probe (game closed, video playing, viewer through a **short** invite over `wss://`):
  **all checks pass** (74; desktop-exclusion skipped itself, the video was loud). New checks: the
  server accepts a token rebuilt from a 171-character code; the broadcast lists the viewer by name;
  the preview switches to shared memory (3440×1440, 47 pictures in 3 s) and the next capture starts
  in it by itself. Not coverable here: the right-click menu, the tell prompt and Wine/Linux.

### Results — 2026-12-08 (0.1.0.6, AUDIT A70)

- Unit: 237/237. Probe (game closed, video playing, viewer through an invite over `wss://`): **all
  checks pass** (69; desktop-exclusion skipped itself, the video was loud). New checks: the viewer
  switches to shared memory when asked, and pictures arrive through it (59 in 3 s, none black).

### Results — 2026-12-08 (0.1.0.5, AUDIT A68–A69)

- Unit: 229/229. Probe (game closed, video playing, viewer through an invite over `wss://`): **all
  checks pass** (67; the desktop-exclusion check skips itself when the video is loud at that moment,
  and passed in the run before). New check: the shared texture opens by a handle duplicated from the
  companion (A69 fallback, same code as the plugin). Two earlier runs failed only on things outside
  Cinema: the video went loud during the silence check, then the video stopped (1 FPS captured).

### Results — 2026-12-08 (0.1.0.4, AUDIT A66)

- Unit: 228/228. Probe (game closed, video playing, viewer through an invite over `wss://`, 12 s
  watch): **all 66 checks pass**, run twice. Lip sync line: sound ~138 ms, picture ~138 ms after the
  playback-buffer change; in the run before it, pictures were held 50–136 ms with nothing dropped.
  Picture latency median 161 ms (it includes any lip-sync hold).

### Results — 2026-12-08 (0.1.0.3, AUDIT A63–A65)

- Unit: 222/222. Probe (game closed, video playing, hosted server, viewer through an invite over `wss://`,
  12 s watch): **all 66 checks pass**; hardware latency median ~110 ms, software 67 ms. New audio
  figures: 0–10 ms queued at the broadcaster, ~70 ms WebRTC jitter buffer, 10–20 ms playback buffer.

### Results — 2026-12-08 (0.1.0.2, AUDIT A61–A62)

- Unit: 222/222. Probe with the game closed, a video playing, against this PC's hosted server (own keys)
  with the viewer joining through an invite over the public `wss://` address: **all 66 checks pass**.
  Watched picture 148 ms after going live; latency median 120 ms (max 128); the viewer picks up a
  second broadcast in the same room by itself (51 frames in 3 s).

### Results — 2026-12-07 after the frame-rate fix (AUDIT A51–A52)

- Unit: 199/199. Probe with the game closed and a video playing on the main monitor: **all 61 checks
  pass** (no skips). Hardware latency median 142 ms (max 175), software 63 ms. An earlier run with a
  still desktop failed only "software-encoded picture reaches the viewer" (12 frames in 3 s): the
  desktop sent 1–6 FPS, and the companion's counts showed nothing dropped, paced out or replaced.
  "Replaced" frames in the probe's watch stats are expected: the probe reads the watched picture
  only now and then, unlike the game.

### Earlier results — 2026-12-07 Phase 4 milestone 2 (AUDIT A47–A50)

- Unit: 194/194. Probe (60 checks with a server, one skip) against livekit-server 1.13.11 `--dev`: hardware
  broadcast by **NVIDIA H.264 Encoder MFT**, 26–30 FPS at 1280×536, 1–4 ms per frame in the encoder,
  `nvidia-smi` encoder 1–2 %; software fallback broadcast still reaches the viewer. Screen-to-viewer
  latency medians: hardware 81–166 ms in 8 of 17 runs, 203–500 ms in the rest; software 68–417 ms
  (faster than hardware in 11 of 15 paired runs).
  Outage test: server stopped 10–14 s, broadcast and viewer recover by themselves (after A47). These
  runs were made while the game was running (A50): some failed the monitor checks.
- Two more runs with the game closed: all checks passed; hardware latency medians 70 / 58 ms (max
  98 ms), software 43 / 61 ms; companion exit 85–139 ms.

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
   rendering normally and the screen is still in place. Repeat with Dalamud's multi-monitor windows on,
   in windowed mode away from the top-left corner and on a second monitor (A170): off, this can't fail.
   Also reload the plugin while in first person: the screen still shows (A172).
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

## In-game checklist (Phase 4 milestone 2: hardware encoding, reconnection, latency) — all items pass (user, 2026-12-07; item 3 after the A52 fix)

Needs the local dev server running (SELF_HOSTING.md). Reload the plugin first so the new companion
starts. Capture something that moves (a video) at the 720p preset.

1. Settings → Streaming server: **Encode on the graphics card (recommended)** is ticked.
2. Go live and Join (as in milestone 1). Settings → Diagnostics → Broadcast row ends with
   "encoder: NVIDIA H.264 Encoder MFT (graphics card)" (or your card's encoder).
3. Let it run ~3 minutes. The Watch picture should stay smooth (M1 dropped to 11–16 FPS once the
   software encoder became CPU-limited). In `/xllog`, "Live … encoder:" lines: frames in = out,
   skipped 0, a few ms in the encoder; "Watch … stats": FPS decoded and handed to the game close to
   the FPS sent.
4. Frame time (Diagnostics, uncapped as in M1 item 8): capturing vs live vs live + watching. Compare
   with M1 (18.36 / 20.01 / 19.31 ms).
5. Picture quality: text in the watched picture readable; after a sudden full-screen change it may be
   soft for a moment, then sharpens (expected with the low-latency rate control, AUDIT A48).
6. A/V sync by ear (the clap test for now): play a video with a clear beat or clap, watch it on the
   Watch tab with sound unmuted and the source video muted (or headphones), and say whether sound and
   picture look in step. Precise numbers come with two PCs (M3).
7. Reconnection: while live and watching, stop the dev server window (or close it), wait 10 s, start
   it again. Within a few seconds after it is back, the indicator goes from "reconnecting" to LIVE and
   the Watch picture returns, without pressing Go live or Join again.
8. Untick **Encode on the graphics card**, stop and Go live again: the Broadcast row says
   "encoder: software (OpenH264)" and the picture still arrives. Tick it again afterwards.
9. `/xllog`: no errors from the encoder; no "switching to software" lines unless you did item 8.

Results (user, 2026-12-07, one PC, local dev server):

1–2. Setting on by default; Broadcast row: "encoder: NVIDIA H.264 Encoder MFT (graphics card)". Pass.
3. Ran ~4 minutes without failing, but the frame rate is below the source: 17–25 FPS reach the
   encoder (of ~29 captured) and 14–18 FPS reach the game at the viewer. Encoder 2–7 ms per frame,
   frames in = out. AUDIT A52. After the A52 fix (rerun 21:03–21:05): 30 FPS to the encoder,
   24–30 FPS (median 29.7) handed to the game, jitter buffer 50–67 ms. Pass.
4. User: capturing, live and live + watching "all look good"; uncapped, the frame rate went up.
   No uncapped numbers were recorded, so there is no comparison with M1's 18.36 / 20.01 / 19.31 ms.
5. Text readable. Pass.
6. Sound and picture in step by ear. Pass.
7. Server stopped at 20:51:03 and restarted at 20:51:13; broadcast tracks back at 20:51:20, watching
   at 20:51:21, without pressing anything. Pass.
8. Software fallback: "encoder: software (OpenH264)", picture arrives (21–22 FPS to the encoder,
   22 ms per frame). Pass.
9. Log: no encoder errors; the only software line is item 8's. Pass.

## Release checklist — before every release

1. Unit tests, main probe and hosting probe pass; any known failure is named in its results section.
2. **A friend on another network joins a hosted room:** go live with **Host from this PC**, the friend joins with
   a room code from their own home (not your Wi-Fi, no VPN), and gets picture and sound within a few
   seconds. The probe's guest runs on the host's own PC, so it can't show this. **Required for the release
   with A126**, which changes how guests connect.
3. The in-game checklists for what changed are done by the user.

## All pending in-game checks (AUDIT A93–A114), in test order — pending

Router checks use `tools/hosting/Show-RouterForwards.ps1` (read-only: each hosting port's forward, owner,
description and lease). **2nd PC** = needs a second PC or a friend running KittyCast. "Radio n" refers to
the Radio Part 1 checklist below.

**A. Your PC: start-up and settings**
1. A99: the companion's log line says "Cinema.Capture 0.1.0.32 starting." and matches the plugin version.
   A133: on a PC without the firewall rules, press **2. Allow through the Windows firewall**. The button greys out while
   waiting; No shows a reason and brings the button back; Yes shows **Broadcast through this PC**.
   A134 (**2nd PC**): go live with a window, join a friend's stream (its picture moves), then Stop broadcast and Stop
   capture. The indicator says "stopping" until the yellow outline is gone, and your friend's stream keeps moving.
   A135: hosting still starts as before. On a connection that can't host (**a friend's**), the status shows the router's
   private address, the advice for one or two boxes, and the ports.
   A136 (**2nd PC or a friend**): go live with an area of a window, minimise it, press Refresh, restore it: viewers still
   see only the area, and the indicator still names the window.
   A137: Host from this PC → Go live, then stop the capture and start another one before hosting is ready: nothing goes
   live, and KittyCast says to press Go live again.
   A138: confirm a capture and press Ctrl+Shift+F12 at once, a few times: it always ends with nothing captured.
   A139 (**2nd PC or a friend**): share a paused video and go live: they see it. Crop it: they see the crop.
   A140: paste a room code from someone who hosts from their PC: it says "the host's own PC", no numbers.
   A141 (**2nd PC or a friend**): watch a stream with sound, unplug the headset (or pick another output in Windows), plug it
   back in: the sound follows within a few seconds each time.
   A144: Host from this PC: go live, Stop broadcast, Go live again at once: it goes live.
   A151: have two room codes posted in a row: the prompt's buttons are grey for a second each time it changes.
   A153: Decorate: add a screen, press Undo and Redo until each greys out: the window stays as it should.
   A158 (**2nd PC or a friend**): Settings, turn on **Join trusted rooms by themselves**. A friend posts a room code in FC or party
   chat: tick "Join this room by itself next time" and Join. Leave, wait 10 minutes, have the code posted again: you join
   without a prompt and chat says so. Then have the friend stop and go live again without posting anything: you join within
   about a minute (after a duty, if you're in one). With the setting off, or after the friend presses New room code, it asks.
   A159 (**two friends' rooms**): star room B under My rooms, with Auto-join on for both. Watch room A, then B goes live: within about
   a minute you move to B, sound and picture follow, and chat says so. Star A too: watching A, B going live no longer moves you.
   A160: no stars. Watch A, A stops; more than a minute later B goes live: you move to B. Turn your internet off for a minute while A
   is live and you're not in it: it isn't joined or announced again.
   A155: Sound only: switch the source while it captures: the indicator names the new one.
2. A98: Settings shows your own-server keys as set (if you had any); Cinema.json has
   `LiveApiKeyProtected` / `LiveApiSecretProtected` and no plain `LiveApiKey` / `LiveApiSecret`.
3. A106 (A96): Host from this PC → Go live without pressing Set up: the status says "Updating the server
   programs (one time)…" once, then hosting starts. The next Go live doesn't update again.

**B. Your PC: router forwards (A93–A95)**
4. A93: while hosting, run Show-RouterForwards: TCP 443, TCP 7881 and UDP 7882 → this PC, "Cinema host",
   a lease of at most 3600 s (or "permanent" with a log line if the router only allows those).
5. A93: keep hosting 25 minutes and run it again: the lease went back up (renewed every 20 minutes).
6. A93: Stop hosting and run it again: all three say "none".
7. A95: press Go live and Stop at once while it's still starting: it ends at "Not hosting." within about
   15 s (not Failed), and the forwards are "none".
8. A93 leftovers: while hosting, end ffxiv_dx11 in Task Manager (a forced crash). Run Show-RouterForwards:
   the three forwards are still there. Start the game and host again: the log says leftovers were removed
   and the forwards are fresh. Stop: "none".
9. A94: in the router's page, add a manual forward of TCP 443 to another device (or to this PC with a
   different description), then Go live: it fails with a message naming the port and the device, and
   Show-RouterForwards shows your manual forward unchanged. Remove the manual forward afterwards.

**C. Your PC: tabs and Radio**
10. A101: Home has no "Coming later: Radio" line and shows "My rooms" (Radio 1).
11. Radio 2–6 (audio source and consent, indicator, microphone consent, talk-over, go live audio).
12. Radio 8 (hotkey, `/kittycast stop` and Stop end audio and its broadcast), Radio 9 (switch prompts).

**D. 2nd PC (you host, they join)**
13. A102: they join with a room code; the room appears in their My rooms with your name; Join and
    Forget work.
14. A103/A104: you go live: their row shows "Live now · N watching" within about a minute; you stop:
    Offline.
15. A105: they turn on Notify and you go live: "<you> is live in <room>." with a Watch button; held during
    combat or a duty and shown after; no second notice within 30 minutes.
16. A102: you make a new room code; their Join is refused and offers "Remove this room".
17. A97: invite them by right-click: you see them as "Guest" in the room. Tick "Use the player's first
    name in right-click invites" and invite again: you see their first name.
18. A100: they send you the same room code twice in a tell within 30 s: one Join prompt. Sent during
    combat or a duty: the prompt appears once it ends, newest code only. Both Settings switches off: no
    prompts.
19. Radio 7 (Listening label), Radio 10 (music A/B, mono expected), Radio 12 (desktop audio not sent back).
20. A108: with the microphone and its noise reduction on, a fan or keyboard behind you is quieter for them
    than with it off; the music is unaffected.
21. Radio 13 (A114: video broadcast sound, "encoder target 96 kbps" in your log).

**E. Linux (a player on XIVLauncher.Core/Wine)**
22. A107: Settings → own-server keys: saving works, or Settings says "Keys not set on this PC"; nothing
    errors.
23. Radio 11 (A112: broadcasting refused under Wine, listening works).

## In-game checklist (restyle Part 1, AUDIT A115–A118) — pending

1. **No leaks:** open another plugin's window and a game window (inventory) next to KittyCast's. Both look
   exactly as before while KittyCast is open, after closing it, and while a KittyCast dialog is open.
2. Title bar: the paw after the name, and a gear with the tooltip "Settings". The gear opens Settings and a
   second press goes back. `/kittycast settings` and the plugin installer's settings button open it too.
3. Home, Share and Decorate each show their cat; text is readable, nothing is cut off, also with the window
   made narrow and at your usual Dalamud font size.
4. Home: "Watch with friends" takes you to the paste box; "Share my screen" opens Share.
5. Paste a room code and press **Save for later**: it appears once in My rooms as "Saved for later, not
   joined yet" and you are not joined. Do it again: still one row.
6. Join a room code: "Now watching" is at the top with the picture, volume, mute, who is watching and Leave.
7. Join an invite: it is in My rooms with "valid until"; after that time the row goes away by itself.
8. While you host, your room is pinned at the top of My rooms with Copy code and the viewer count.
9. Share: switch between Screen + sound and Sound only. Start and go live once with each; with Sound only
   also use **Host from this PC** (A118).
10. The start and go-live dialogs, the ON AIR indicator and the emergency stop read as before, and stopping
    works by button, `/kittycast stop` and Ctrl+Shift+F12.
11. Decorate: add, move, undo and delete a screen; copy and paste a screen code.
12. Settings: turn **Advanced** on: encoder, own server, developer tools and diagnostics appear, and frame
    rates show on Share. Off: they are gone.
13. The corner screen, a chat Join prompt and `/kittycast changelog` open in the new colours and still work.
    A127: Decorate has a Corner screen card with a description and a button that turns it on and off; Settings
    no longer has it.
14. A119: tick **Microphone** before a capture and turn it on during one: both dialogs say it is sent to everyone
    in the room while you're live and stays on this PC when you're not. Turned on while live, the dialog also
    warns that the room hears you at once. The join prompt says joining sends no picture or sound.
15. A120: Settings, Advanced, "Your own server" says the keys are stored encrypted.
16. A125: the Sound only start dialog and its microphone dialog say "capture", never "record"; the go-live dialogs
    still say KittyCast does not record.

## In-game checklist (Radio Part 1, AUDIT A108–A114, A121) — pending

1. Home has no "Coming later: Radio" line; **Share → Sound only** has the sound source, quality and
   Go live (the separate Radio tab is gone since A115).
2. Pick "One application" (a music player that is playing) and press **Start audio**: the dialog is
   about sound ("KittyCast will capture: <app>"), and nothing starts until you tick the box.
3. The indicator says "KittyCast · Capturing audio: <app> · 0:05" and stays with the game UI hidden
   (Scroll Lock); the header says "● AUDIO"; the meters move.
4. Tick **Microphone** before starting: the start dialog asks for it separately. After Stop, the
   Microphone box is clear again. Turning it on during a session opens its own confirmation.
5. With the microphone on and **Talk-over** on, speak: the music dips smoothly by the chosen depth and
   comes back about half a second after you stop. With Talk-over off it never dips.
6. **Go live (audio)…**: the dialog lists the sound, the quality, "Picture: none" and the microphone
   if on. Live: the indicator says "ON AIR (audio)", Share shows listeners and kbps sent.
7. A second PC (or a friend) joins the room: the Watch view and the corner screen say
   "♪ Listening: <room>" with "Audio N kbps · clean".
8. Ctrl+Shift+F12, `/kittycast stop` and the indicator's Stop each end the audio session **and** the
   broadcast (try each once).
9. While audio only runs, press **Start preview** under Share → Screen + sound: it asks "Stop audio only and
   start the screen capture?". The other way round asks "Stop the screen capture and start audio
   only?". Cancel leaves the running one alone.
10. **Music A/B:** play the same 30 s of a stereo track (one with clear left/right placement) on the
    host directly, then as a listener at Standard, High and Studio. Note any difference in
    clarity, pumping or dropouts. Left/right placement is expected to be lost: listeners get mono
    (AUDIT A113), and Share → Sound only says "mono".
11. Linux (Wine): Start audio fails with "Broadcasting does not work under Wine/Proton (Linux): you
    can watch and listen to broadcasts, but not broadcast."; listening works.
12. Desktop audio while listening to another room: the listener's sound is not sent back (the log
    says "Desktop audio excludes the game … which include this companion").
13. **Video broadcast sound (A114):** screen-share with music playing for a minute while a second PC
    watches; the sound is clean, including quiet passages and fade-outs (no thinning or dropouts in
    the quiet parts). The host's companion log shows "Live N audio: … encoder target 96 kbps".
14. **A121:** the quality list says 96, 128 and 160 kbps and starts at Standard (96). Settings, Advanced,
    **Save upload**: the tooltip gives the cost per listener both ways, and turning it on raises the listener
    estimate on Share → Sound only. From the next Go live, "kbps sent" is about half.
15. **A128:** with a browser open and nothing playing, Share → Sound only → One application lists it by name.
    Pick it, start the audio, then play a YouTube video: the meter moves and a listener hears it. Pause, wait a
    minute and play again: still heard.

### Music players in the application list (A132), in game (pending)

1. Open Spotify and don't play anything. Share → Sound only → One application lists it by name. Pick it, start the audio,
   then press play: the meter moves and a listener hears it. The same with Spotify closed to the icon by the clock.

### Sound only on a busy PC (A131), in game (pending)

1. Go live with **Sound only** while the game and your usual programs run. A listener hears no stutter for at least
   ten minutes, also while you change zones.
2. In `/xllog`, the "Live … audio" lines say "0 frames dropped" nearly every time.
3. Task Manager → Details: Cinema.Capture.exe is "Above normal" while live and "Normal" after you stop.
4. Screen + sound: the sound still matches the picture.

### Home IP address notices (A130), in game (pending)

1. **First time:** with Host from this PC on, press **Go live…**. "Your home IP address" opens first. Cancel: nothing
   starts, and it asks again next time. **I understand**: the normal Go live question follows, and the notice never
   comes back, also after a restart. Settings → Host from this PC → Test hosting now asks the same way if you
   haven't answered yet.
2. **Under the buttons:** one grey line under Copy room code and Copy invite (Share), and under Copy code (Home)
   while you're live. With "Broadcast through this PC" off, the lines are gone.
3. **Own code in chat:** paste your room code in a party or linkshell with someone you trust. A small notice appears
   once; posting the same code again shows nothing. **New room code** makes a new one, and the old one stops working.
   In a /tell there is no notice. During combat or a duty it waits until you're done.

### Media player (A129), in game — the user reported "it all works" on 2026-12-20

1. **Spotify app:** play a song, then Share → Sound only → One application → Spotify, and start. The player opens by
   itself with Spotify, the song and the artist. Previous, Pause, Play and Next work, and the song name changes with the track.
2. **YouTube in your browser:** capture the browser (window or sound only) while a video plays. The player shows the
   browser and the video's title, and Play/Pause works. Previous and Next are greyed out when YouTube doesn't offer them.
   With Spotify open too, the list icon lets you switch between them.
3. **Minimise and expand:** the arrow shrinks it to the three buttons and a small arrow, which brings it back.
4. **Dragging:** in both sizes it moves from anywhere that isn't a button. After `/xlplugins` off and on, or a game
   restart, it is where you left it, in the same size.
5. **Lock:** the padlock keeps it in place, the buttons still work, and it unlocks again.
6. **Macro:** make a macro with `/kittycast playpause`, `/kittycast next`, `/kittycast prev`, `/kittycast play` and
   `/kittycast pause` (one per macro) and press them from the hotbar. Chat stays quiet when they work. With every
   media app closed it says "No media controls for this app".
7. **Opens and closes:** it closes when the capture ends. Closed by hand (`/kittycast player`), it stays closed for
   that capture. With "Open it when I share…" off in Settings it never opens by itself.
8. **Game UI hidden:** it hides with the UI, and stays with "Keep it visible when the game UI is hidden" on.
9. **A listener on a second PC** joins and types `/kittycast player`: they see "The buttons are for whoever is
   sharing." and no buttons, in both sizes, and `/kittycast pause` on their PC does nothing to your music.

### Names, removing and banning (A166–A167), in game

1. **Name:** with nothing typed under Settings → Your name, join a friend's room: they see your character's first name, no
   surname. Type a name and join again: they see that name. Untick "When empty, use my character's first name": "KittyCast user".
2. **Remove:** while you're live, click a friend's name on Share or Home → Remove from the room. They leave and are told
   "The host removed you from the room." They can join again. With Auto-join on, they don't come back by themselves for 10 minutes.
3. **Ban:** the same with Ban. They leave, and joining again with the room code says "The host isn't letting you into this room."
   Under the names a warning suggests a new room code: **New room code** makes one (the old one stops working, people watching
   stay), **Keep this code** closes the warning.
4. **Unban:** Settings → Banned people → Unban. They can join again.
5. A friend watching sees names too, but clicking them does nothing.

## Online server (A175)

Needs a connection with CGNAT and a free LiveKit Cloud project.

1. Settings shows a short **Online server** card to everyone (A176). **Set up** opens the steps and **Close** folds them away.
2. With CGNAT, **Test hosting now** fails with the shared or private address message, and **Use an online server instead** is under it.
   Going live on Share shows the same button. Other hosting errors don't.
3. **Open my API keys** opens LiveKit's keys page (signed in). **Paste what I copied** fills in the address, key and secret, together
   or one at a time, and says what is missing (A177). A wrong secret is refused; the right address, key and secret say "It works".
4. Go live with picture and sound, then with Sound only. A friend joins with an invite and sees or hears it. Remove and Ban work.
5. Share offers invites and no room code. Right-click, **Invite to KittyCast** works, and the line fits in chat.
6. Restart the game: it still goes live through the online server. **Remove** clears it.

## Small capture indicator (A180)

1. Settings, Privacy, **Small capture indicator** on, then share: the full bar shows for about 5 seconds, then a dot and **Capturing**.
2. Going live opens it again for a moment, then it says **LIVE** (Sound only: **ON AIR**). With the microphone on it also says **MIC ON**.
3. Point at it: the full bar opens and **Stop** works with one click. Move the mouse away: it shrinks again.
4. Put it at the right edge of the screen: it opens to the left, and returns to the same place. Dragging works in both forms.
5. Setting off: the full bar all the time, as before.
