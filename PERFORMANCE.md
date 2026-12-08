# Performance

## Design budget

- Plugin per frame: one non-blocking `AcquireSync(…, 0)` and at most one GPU `CopyResource` when a
  new frame is ready. No CPU pixel copies, no allocations in the steady state.
- Capture, scaling, encoding, decoding, network and audio live in the companion.
- The companion keeps a GPU copy of the last full frame, so a region change shows without waiting
  for the source to change: one extra full-frame GPU→GPU copy per delivered frame and one
  source-sized texture. No CPU pixel work.
- Frames are never queued: if the consumer has not taken the previous frame, the companion skips
  the new one, so a hidden preview costs ~nothing on either side.

## Measurements

| Date | Setup | Result |
|---|---|---|
| 2026-12-06 | Out of game, probe on RTX 4070 SUPER, 3440×1440 monitor, cap 30 | 28.7 FPS delivered; companion CPU time per frame ≈ 0.65–0.71 ms (submit, not GPU time) |
| 2026-12-06 | In game, game frame-capped at 30 FPS, 1920×1032 window capture at Max FPS 30, Settings tab | Idle 33.50 ms, capturing 33.48 ms: no measurable change. The 30 FPS game cap leaves headroom that would hide a small cost; an uncapped measurement would show it more precisely. |
| 2026-12-06 | In game, 30 FPS cap, 1920×1032 window capture at 30 FPS **with audio + mic** (Phase 2), Settings tab | Capturing 34.37 ms (29 FPS) vs idle 33.43 ms (30 FPS): about +0.9 ms, one reading each. Small enough to be noise, but it is the first time the game dipped below its cap, so worth re-checking uncapped in Phase 9. Audio/video offset at capture +21 ms; 0 underruns/resyncs/clipping. |
| 2026-12-07 | In game, 30 FPS cap, 3440×1440, window capture at ~24 FPS, **4 world screens** (Phase 3) | 33.44 ms (30 FPS) with 4 screens drawing: no measurable cost at that cap. Same caveat: re-check uncapped in Phase 9. Camera match 0.2 px; depth 3440×1440 at rezo 1.00. |
| 2026-12-07 | In game, **uncapped** (~50 FPS), 1920×1032 browser-window capture (YouTube), 720p30 preset, H.264 software encode (OpenH264) to a local LiveKit server, one reading each (Phase 4 M1) | Capturing 18.36 ms (54 FPS); live 20.01 ms (50 FPS, ≈ +1.7 ms); live + watching own broadcast 19.31 ms (52 FPS, ≈ +1.0 ms). The software encoder costs a little game frame time and, more visibly, runs out of CPU: the viewer got ~11 FPS in the last reading (A45). Hardware encoding (M2) should remove both. |

## To measure in Phase 9

Capture/encode/decode/render FPS, drops, CPU/GPU %, memory, latency, bitrate, A/V offset, active
decoders — the Diagnostics panel will grow these as the phases add them. Benchmark against the
game with Cinema disabled.
