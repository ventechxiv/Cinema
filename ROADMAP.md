# Cinema — Roadmap and implementation checklist

Status words, strictly:
**Not started** · **In development** · **Implemented** (code exists, builds) · **Tested** (automated
tests/probe pass) · **Verified working** (confirmed in game by a person) · **Blocked** · **Experimental**.
Nothing is marked complete because it compiles.

## Phase 0 — Research and feasibility · *Done*

| Item | Status |
|---|---|
| Reference projects inspected, licences checked | Done — see docs/RESEARCH.md (both references are (A)GPL; no code reused) |
| Dalamud API 15 surface verified (DeviceHandle, ImTextureID, TerraFX) | Done |
| Capture / audio / SFU library evaluation | Done |
| Architecture + roadmap + docs | Done |

## Phase 1 — Local video capture · *Verified working in game (2026-12-06)*

Acceptance criteria (in-game results from the user, 2026-12-06):
1. Plugin loads in Dalamud with no errors. — **Verified working**
2. User picks a monitor or window from a list; nothing starts without the confirmation dialog. — **Verified working** (Start disabled with no source; dialog every time)
3. Selected source appears in a live in-game preview. — **Verified working**
4. Start/stop works; emergency hotkey and `/cinema stop` stop it. — **Verified working**
5. Closing the captured window stops capture automatically. — **Verified working**
6. Unloading the plugin or closing the game ends the companion. — **Tested** (parent-exit test: companion gone in 59 ms; companion visible in Task Manager while running, verified); **Verified working**: disabling the plugin while capturing removes it from Task Manager
7. Performance measured: in-game frame time with/without capture. — **Measured** (33.50 ms idle vs 33.48 ms capturing at a 30 FPS game cap; PERFORMANCE.md)

| Feature | Status |
|---|---|
| Plugin skeleton, `/cinema`, tabs | Verified working |
| Companion process launch, authenticated pipe | Verified working |
| Monitor enumeration / capture | Verified working |
| Window (application) enumeration / capture | Verified working |
| Game window flagged as recursive source | Implemented |
| Optional cursor | Verified working (shown and turned off in game) |
| Region capture, applied live | Verified working |
| Drag-to-select region on the preview (move, resize handles, exact values), remembered per monitor/app | Verified working (Apply, Use whole source, remembered after restart); geometry Tested (82 unit tests incl. fuzz) |
| Companion visible as "Cinema.Capture" in Task Manager | Verified working |
| FPS cap | Verified working (Preview FPS follows Max FPS 10 ↔ 30 live) |
| Source change without restart | Implemented for options; source change = stop/start (sub-second) |
| Auto-stop on closed source | Verified working (chat says why) |
| GPU shared-texture delivery to plugin | Verified working |
| ImGui preview | Verified working |
| Consent dialog, persistent indicator, emergency hotkey | Verified working |
| Diagnostics panel (game frame time, capture/preview FPS, drops, copy time) | Implemented (game frame time row added 2026-12-06 for the perf check) |
| Separate "game capture" mode | Not started — window capture covers games; a game-specific hook mode is not planned (anti-cheat risk) |

## Phase 2 — Local audio capture · *Verified working in game (2026-12-06); end-to-end clap test moved to Phase 4*

Acceptance: desktop audio and one chosen application's audio captured via WASAPI (NAudio); mic
optional and off by default with its own consent; per-source volume/mute/meters; mixed to 48 kHz
stereo; FFXIV and Cinema's own output excluded by default (process-loopback *exclude* mode); A/V
timestamps within 40 ms on a clap test.

| Item | Status |
|---|---|
| Desktop audio except FFXIV + Cinema (process loopback, exclude game process tree) | Verified working (game never moves the meter); Tested (probe: probe's own tone not heard in desktop mode; the companion is the game's child, so it is excluded too) |
| One application's audio (process loopback, include tree), chosen from a list of apps with audio sessions | Verified working; Tested (probe: −20 dBFS tone captured at −20.0) |
| "Automatic": window source → that window's app; monitor → desktop audio | Verified working (window → its app); unit-tested |
| Chosen app not running → no source audio + explanation (never widened to desktop) | Tested (unit) |
| Microphone: off by default, separate consent at start and when turned on mid-capture, never saved as on, off again after every stop, "MIC ON" in the indicator | Verified working (separate tick at start, confirmation mid-capture, MIC ON, off after stop); consent rules Tested (controller unit tests); mic capture Tested (probe, default device) |
| Mic device choice (default or a specific device) | Implemented |
| Volume 0–200 % and mute per input, live | Verified working; Tested (probe: 50 % → −26 dBFS, mute → silence) |
| Meters (peak + RMS, post-volume) for source, mic and mix at ~15 Hz | Verified working (source + mic); Tested (probe + unit) |
| Mixer: 48 kHz stereo float, 10 ms frames, 30 ms prime, latency bounded at 120 ms, clipping counted | Tested (13 unit tests) |
| A/V timestamps: audio (WASAPI QPC) and video (WGC QPC) on one clock; capture-side offset shown in Diagnostics | Verified shown in game (Diagnostics); Tested (probe: audio 11.8 ms old, video −11.5 ms ⇒ ≈ 23 ms offset at capture) |
| Clap test within 40 ms end to end | **Moved to Phase 4** (needs a receiver). Capture-side offset in game: +21 ms, within budget |
| Performance with audio + mic | Measured: +0.9 ms frame time at a 30 FPS cap (34.37 vs 33.43 ms) |
| Audio sent anywhere | No — Phase 2 meters locally only; encoding/sending is Phase 4 |

## Phase 3 — World-space rendering · *Verified working in game (2026-12-07)*; debug-layer leak check moved to Phase 9

Acceptance: a placed screen shows the local preview in the world with correct perspective; hidden
behind walls/characters (depth test) and under game UI; move/rotate/scale editor with numeric input,
snapping, undo/redo; presets; saved per territory/ward/plot/room; no D3D leaks after 50 zone changes
(checked with the debug layer); no visible frame-time cost with 4 mirrored screens (one texture).

| Item | Status |
|---|---|
| D3D11 world-screen renderer (own device-context state, per-frame back buffer, runtime-compiled shaders) | Verified working in game (2026-12-07): windowed/borderless switch, resolution and upscaling changes OK |
| Camera matrix self-check against the game's WorldToScreen (screens hidden, not misplaced, if no match) | Verified working in game (0.2 px match; no disappearing while walking after A33) |
| Depth occlusion (game depth buffer, reversed-Z aware, red debug view) | Verified working in game (walls, pillars, characters; red view). Wall-mounted screens no longer hidden while turning, walls and ceilings still hide them (A36, verified in game 2026-12-07) |
| Hiding under game UI windows (framed addon rectangles; off while the UI is hidden) | Verified working in game (after A32) |
| Screens tab: add in front of me, presets, numeric position/rotation/width, snapping, undo/redo, face me, move to me, forward/back 5 cm, delete, visibility, opacity | Verified working in game (forward/back 5 cm also verified) |
| Per-location saving (zone, or world + ward + plot + room for housing); max 8 screens per place, 64 places | Verified working in game (zone, house; survives teleport and plugin reload) |
| Geometry, layout undo/redo, storage and location keys | Tested (unit, 28 tests) |
| No D3D leaks after 50 zone changes | Tested in game: repeated zoning (≈15×) with screens, no problems. Debug-layer 50-zone check not done (moved to Phase 9) |
| Screens stay when the game UI is hidden or in group pose | Verified working in game (2026-12-07) |
| Frame-time cost with 4 mirrored screens | Tested in game: 33.44 ms at the 30 FPS cap while capturing with 4 screens (no measurable cost at that cap) |

## Phase 4 — Multiplayer streaming · *In development* (milestone 1 of 3 verified in game on one PC, 2026-12-07; milestone 2 verified in game on one PC 2026-12-07 after the A52 frame-rate fix; milestone 3 (invites, hosting at home) built and released for testing 2026-12-07, internet test pending)

Acceptance: while the region editor is open, viewers keep receiving the previous crop (the uncropped
source is only ever shown locally).
Acceptance: LiveKit running locally (Docker is not available on the dev PC, so the official Windows
`livekit-server` binary is used; same server, same protocol); client A broadcasts 720p30, client B on
another PC sees it in game with < 500 ms glass-to-glass latency; A/V offset < 80 ms; survives a 10 s
network drop with automatic reconnection; 5 viewers without extra upload on A. Clap test (moved from
Phase 2): on client B, the sound of a clap and the picture of it arrive within 40 ms of each other.

Milestones: **M1** one-PC loop (software encode by LiveKit — H.264 via OpenH264 after A45 —, GPU crop/scale, Go live with its own
consent, Watch tab, watched stream on world screens, dev tokens signed in the plugin); **M2** hardware
H.264 (Media Foundation), reconnection behaviour, clap test, latency measurement; **M3** two-PC test of
every acceptance item — over the internet (user, 2026-12-07): needs a server reachable from outside (TLS `wss://`,
open media ports or TURN, its own keys, not `--dev`) and a way to let the friend join without
sharing the API secret (e.g. a subscribe-only invite token minted by the host). Hosting decision
(user, 2026-12-07): the server runs on the broadcaster's own PC (dynamic DNS name, router port
forwarding, TLS certificate). Consequences: the home upload carries one copy per viewer (the
"5 viewers without extra upload on A" item then holds for the Cinema client, not the home line);
a VPN, if you use one, must not carry the server's traffic; check the ISP does not use CGNAT.

| Item | Status |
|---|---|
| Local LiveKit server (v1.13.11 Windows binary, `--dev`, loopback only) | Tested (probe runs against it) |
| Companion broadcaster: crop + scale on the GPU, readback, LiveKit video (screen share, one layer, H.264: hardware since M2, software via OpenH264 as fallback — A45) + mix audio (48 kHz stereo); encoder/decoder stats logged every 5 s | Tested (probe: live in 270–600 ms, 25–29 FPS sent at 1280×536 from a 3440×1440 monitor; picture checked) |
| Companion viewer: first broadcaster's video into a shared texture, audio to the default output (≤ 250 ms buffer) | Tested (probe: picture with detail, 15–22 FPS on one PC, sound track received; playback itself not checked by the probe) |
| Broadcast crop independent of the preview; the region editor's draft never broadcast (viewers keep the saved region until Apply) | Verified working in game on one PC (user, 2026-12-07: region applied, shown on Watch and a world screen); Tested (probe) |
| Broadcast always ends with its capture (any stop reason) and with the companion | Verified working in game (user, 2026-12-07); Tested (probe + unit tests) |
| Go live: room, separate consent naming room, server, picture, sound and mic; LIVE in header, preview and indicator | Verified working in game (user, 2026-12-07) |
| Watch tab: join/leave a room, picture, volume/mute, status | Verified working in game on one PC (user, 2026-12-07); with hardware encoding ~30 FPS reach the game after A52 (user, 2026-12-07) |
| World screens show the watched broadcast while watching (otherwise the local preview) | Verified working in game (user, 2026-12-07) |
| Streaming-server settings: address, dev API key/secret (local dev-server button), display name; no default server | Verified working in game (user, 2026-12-07) |
| Dev tokens signed in the plugin (6 h, publish-only / subscribe-only); companion never sees the secret | Tested (unit) |
| Protocol v3 messages (StartLive/UpdateLive/StopLive/LiveStatus, StartWatch/SetWatchVolume/StopWatch/WatchStatus/WatchSurface) with validation | Tested (unit: round-trips, hostile values) |
| Hardware H.264 encode (Media Foundation hardware MFT on the game's adapter, GPU BGRA→NV12, pre-encoded to LiveKit; CBR with a 2-frame buffer; falls back to software on any failure; setting "Encode on the graphics card", on by default) | Tested (probe: NVIDIA H.264 Encoder MFT, 26–30 FPS at 1280×536, 1–4 ms/frame, GPU encoder 1–2 %; software fallback still passes). Verified working in game (user, 2026-12-07: encoder named, picture and text fine, no encoder errors, software fallback works). Frame rate: 30 FPS end to end after the A52 fix (in game, 2026-12-07) |
| Reconnection after a 10 s network drop | Tested (probe with the local server stopped 10–14 s while live and watching: recovers by itself; A47 fixed). Verified working in game on one PC (user, 2026-12-07: server stopped 10 s, back by itself 7 s after restart). Over a real network: M3 |
| Latency < 500 ms | Tested on one PC (probe, game closed: hardware medians 70 / 58 ms, max 98 ms; software 43 / 61 ms. Runs made alongside the running game: 81–500 ms, AUDIT A50). In game and two PCs: pending |
| A/V offset < 80 ms, clap test ≤ 40 ms | In development (in game by ear: in step, user 2026-12-07; over the internet, viewer lip sync (A66/A68) verified by ear by a viewer in Brazil 2026-12-08, 0.1.0.5 at 720p: "perfect"; not measured in ms yet) |
| Two PCs, 5 viewers without extra upload | Not started (M3: needs the friend test over the internet) |
| Invite codes: watch-only token for one room, made on the host's PC (name, 6 h / 1 day / 7 days), pasted on the Watch tab; checked before use (room, no publish rights, expiry, wss:// or local address only) | Tested (19 unit tests). Verified working in game on one PC (user, 2026-12-08): own broadcast watched through an invite over the public wss:// address, 27–30 FPS with sound (after A59). Two PCs: pending |
| Hosting on the broadcaster's PC (`tools/hosting`): own keys, Caddy TLS, DuckDNS, UPnP forwards only while running, firewall rules for two programs | Tested on the dev PC (certificate obtained, public address answers, token-less requests refused; AUDIT A53–A57) |
| Review fixes A93–A100: router leases and leftovers, never overwriting the player's forwards, Stop interrupting Start, re-checked server programs, "Guest" in right-click invites, encrypted own-server keys, one version, quieter chat prompts | Tested (unit). Probe and hosting probe: pending (game was open). In game: pending |
| Testing release through a custom Dalamud repo | 0.1.0.0 released 2026-12-07; 0.1.0.1 (hosting fixes A59) released 2026-12-08 |

## Phase 5 — Rooms and permissions · *In development (Community Part 1 built 2026-12-20)*

Acceptance: Cinema.Server issues installation identities and 10-minute LiveKit tokens only to
authorised members; private/password/invite/allowlist rooms; host/moderator controls; a client
without a valid invite cannot subscribe (tested against the real SFU); screen layouts synced.

| Item | Status |
|---|---|
| Live status endpoint `/cinema/status` on the host's companion (password-checked, own rate limit, `{live, viewers}` only; Caddy route in all three places) (A103) | Tested (unit, probe and hosting probe 2026-12-20). In game: pending |
| Open music players in the application sound list before they play (A132) | Built, unit tests. In game: pending |
| Sound only on a busy PC: more sound kept ready, own sending thread, batches, higher priority while live (A131) | Built, unit tests, probe 2026-12-21. In game: pending |
| Notices about the home IP address: before first hosting, under the copy buttons, and when your own code appears in group chat (A130) | Built. In game: pending |
| Remove and ban guests (A167) | Verified in game 2026-12-31 (build before the audit fixes A168–A169) |
| Online server: the player's own LiveKit Cloud project, in everyone's Settings and under the CGNAT hosting error (A175, A176) | Built, unit tests, key check against a local LiveKit server. Real LiveKit Cloud project and in game: pending |
| Room access modes and knock (Community Part 2) | Not started |
| Host without exposing your home IP (relay or rented server, simple setup). The real fix for A130 | Not started |

## Phase 6 — Spatial audio · *Not started*
## Phase 7 — Theater, Radio, Mini Player, Lounge · *In development (Radio Part 1 built 2026-12-20)*

| Item | Status |
|---|---|
| Audio-only broadcasting in the UI: first a Radio tab (A110), since A115 "Sound only" on Share; listening is on Home | Built. In game: pending |
| Audio-only sessions with screen capture's rules: source + consent, mic consent every time, shared session ids, indicator "Capturing audio" / "ON AIR (audio)", hotkey, `/kittycast stop` and stop buttons; one media-session rule for broadcasts (A110) | Tested (unit, probe). In game: pending |
| One media session at a time, with a "Stop … and start …?" question (A111) | Tested (unit, probe). In game: pending |
| Audio-only broadcasts: 48 kHz stereo Opus, Standard 96 / High 128 / Studio 160 kbps, DTX off, RED on unless "Save upload" is on (A121); music never processed; mic noise suppression optional (A108) | Tested (unit, probe with a real LiveKit server: unprocessed, but arrives mono; see AUDIT A108). In game: pending (music A/B) |
| Talk-over ducking, 6–18 dB, smooth (A109) | Tested (unit). In game: pending |
| "Listening: <room>" in the Watch view and corner screen; audio kbps and concealed % in stats; capacity hint from upload speed (A108) | Tested (unit, probe). In game: pending |
| No broadcasting under Wine/Proton, audio only included (A112) | Built. On Linux: pending |
| Stereo for audio-only broadcasts: needs LiveKit's SDK to send `TF_STEREO` when publishing; SinglePeerConnection alone does not do it (A113) | Blocked on the SDK; mono for now |
| Better sound for video broadcasts: 96 kbps cap, DTX off, RED on (A114) | Tested (unit, probe 2026-12-20); in-game check pending |
| Consent and privacy texts brought up to date with broadcasting and hosting; Sound only says "capture", not "record" (A119, A120, A125) | Built. In game: pending |
| Corner screen button and description on Decorate instead of Settings (A127) | In game: works (user, 2026-12-20) |
| Open browsers in the application sound list, captured with all their helper processes (A128) | In game: works (user, 2026-12-20). Probe check: pending |
| Media player window for the host: Previous, Play/Pause, Next, song name, small and large, commands for macros (A129). Radio Part 2 adds the listener's side (room, now playing, volume, mute, Leave) to this same window | Tested (unit; companion class and window outside the game). In game: works (user, 2026-12-20). Probe check: pending |
| Joining a hosted room asks no outside company for your address (A126) | Built, probe-tested on this PC. Friend on another network: pending |
| Radio Parts 2–6 | Not started (wait for Part 1's in-game check) |
## Phase 8 — Community and quality of life · *In development (Community tab Part 1 built 2026-12-20)*

| Item | Status |
|---|---|
| My rooms (first a Community tab, on Home since A116): up to 20 saved rooms, host's name, Join / Notify / Forget, "Remove this room" when a code stopped working (A101, A102) | Tested (unit). In game: pending |
| Live-now dots: background polling once a minute while logged in, backoff to 15 min, "too old" hosts skipped (A104) | Tested (unit). In game: pending |
| "Went live" notifications with a Watch button, once per room per 30 min, held during combat and duties (A105) | Tested (unit). In game: pending |
| Restyle Part 1: kitty theme in one place, pushed and popped per window; Home, Share, Decorate; Settings behind the gear, with an Advanced switch; `/kittycast settings` (A115) | Built; contrast unit-tested, windows drawn outside the game. In game: pending |
| Home: one paste box for codes and invites, Save for later, saved invites that expire, own room pinned (A116) | Tested (unit). In game: pending |
| Header-card pictures: one "ready" picture per cat (A117) | Built. In game: pending |
| Restyle Part 2: moods, empty states, first-run welcome, live paw, corner cat ears, idle world screens | Not started (waits for Part 1's in-game check) |
## Phase 9 — Optimisation and reliability · *Not started*

Carried over: D3D debug-layer run with 50 zone changes and screens placed (Phase 3); uncapped frame-time measurements (Phases 1–3).
## Phase 10 — Distribution · *Not started*

Acceptance criteria for 6–10 are taken from the project brief and will be made measurable before
each phase starts.

## Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | Game patches move camera/depth structures (Phase 3) | Use FFXIVClientStructs only; hide screens (don't crash) when lookups fail. |
| R2 | Dynamic resolution / DLSS makes the depth buffer a different size | Detect and fall back (scale or hide), as documented for MogCast. |
| R3 | `Livekit.Rtc.Dotnet` is a pre-1.0 community wrapper | Pin version; keep it behind an interface in the companion; fallback is P/Invoke to `livekit-ffi` directly. |
| R4 | No Windows hardware encode inside LiveKit's Rust SDK | Encode ourselves via Media Foundation MFTs and publish pre-encoded H.264. |
| R5 | Third-party plugin policy (Square Enix ToS) | Document in README/SECURITY; no automation, no server-side state changes, no concealment. |
| R6 | Licence contamination from (A)GPL references | Clean-room rule in RESEARCH.md. |
| R7 | Hosting cost of a public SFU (bandwidth) | Self-hosting first; any community server is a separate decision. |
