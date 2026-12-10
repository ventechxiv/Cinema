# Security

## Threat model (Phase 1)

| Asset / boundary | Control |
|---|---|
| Local pipe between plugin and companion | Pipe ACL = current Windows user, `CurrentUserOnly`, single instance; companion must present a per-launch 256-bit random token (constant-time compare); client process id must equal the launched companion. |
| Messages crossing the pipe | Length-prefixed (≤ 1 MiB), JSON depth ≤ 16, every message validated: source ids restricted to `monitor:`/`window:` + `[A-Za-z0-9:_-]`, texture names must be `CinemaCapture_<hex>`, sizes/FPS/regions bounded, stats finite. Invalid → connection dropped. |
| Companion launch | Only from the plugin's own folder; refuses to run without valid `--pipe/--token/--parent`. Startup-hook and profiler environment variables from the game are stripped. |
| Shared texture | Named NT handle with random 96-bit name; any process of the **same user session** that guesses the name could open it. It only ever contains what the user chose to capture. |
| Companion lifetime | Exits on pipe close, `Shutdown`, or parent (game) exit. |

## Future phases

- Network: TLS/WSS to the KittyCast server, DTLS-SRTP via LiveKit; short-lived (≤ 10 min) room-scoped
  LiveKit tokens minted server-side; permission checks on the server, never trusted from clients.
- Character names and FC membership reported by a client are shown as **unverified** unless proven
  by the server (installation identity + host approval).
- Rate limiting and abuse controls on the server; imported presets, media URLs and room metadata
  treated as untrusted and validated.
- No credentials, keys or server addresses are hardcoded; server endpoints are configurable.

## Not done, deliberately

No anti-cheat evasion, no hiding from Dalamud's plugin list, no game memory writes for capture.

## Reporting

Report security problems privately to the maintainer (ventechxiv) rather than in a public issue.
