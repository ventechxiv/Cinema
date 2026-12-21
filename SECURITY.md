# Security

## Threat model (plugin and companion on one PC)

| Asset / boundary | Control |
|---|---|
| Local pipe between plugin and companion | Pipe ACL = current Windows user, `CurrentUserOnly`, single instance; companion must present a per-launch 256-bit random token (constant-time compare); client process id must equal the launched companion. |
| Messages crossing the pipe | Length-prefixed (≤ 1 MiB), JSON depth ≤ 16, every message validated: source ids restricted to `monitor:`/`window:` + `[A-Za-z0-9:_-]`, texture names must be `CinemaCapture_<hex>`, sizes/FPS/regions bounded, stats finite. Invalid → connection dropped. |
| Companion launch | Only from the plugin's own folder; refuses to run without valid `--pipe/--token/--parent`. Startup-hook and profiler environment variables from the game are stripped. |
| Shared texture | Named NT handle with random 96-bit name; any process of the **same user session** that guesses the name could open it. It only ever contains what the user chose to capture. |
| Companion lifetime | Exits on pipe close, `Shutdown`, or parent (game) exit. |

## Room-code endpoints (A81, A86, A103)

| Endpoint | Control |
|---|---|
| `POST /cinema/join` (Caddy → companion on 127.0.0.1:7884) | Body ≤ 2 KB (sized or chunked), 5 s per request, 8 KB headers; 128-bit room password compared in constant time; per-client limits (10 requests and 5 wrong passwords a minute, 300 a minute in all); mints a watch-only 12 h token under a fresh random identity. |
| `POST /cinema/status` (same port, A103) | Same body checks and timeout; same constant-time password check; its own per-client limit (30 a minute, 5 wrong passwords a minute, 1200 a minute in all) so status polling never uses up join attempts. Answers only `{live, viewers}`; a wrong password gets 403 with an empty `{}` body. |
| Saved-room polling (plugin, A104) | Same hardened client as joins: no redirects (the password goes only to the address in the code), 64 KB answer cap, the IP-certificate check; once a minute per room at most, 20 rooms, backoff to 15 minutes; off the draw thread. |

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
