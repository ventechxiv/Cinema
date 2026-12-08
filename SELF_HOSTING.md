# Self-hosting

Cinema has no built-in server: every user enters the address of a server they (or their group) run.

## Phase 4: a local test server

For trying streaming on one PC, or on a home network, run LiveKit's own server binary:

1. Download `livekit_<version>_windows_amd64.zip` from the LiveKit server releases on GitHub
   (tested with **v1.13.11**). Check its SHA-256 against the `checksums.txt` published with that release.
2. Unzip it into a folder of its own and start it:

   ```powershell
   .\livekit-server.exe --dev --bind 127.0.0.1 --node-ip 127.0.0.1
   ```

   `--dev` uses the well-known keys `devkey` / `secret`; `--bind 127.0.0.1` keeps it reachable from
   this PC only.
3. In Cinema → **Settings → Streaming server**, press **Use local dev-server keys** (fills in
   `ws://127.0.0.1:7880`, `devkey`, `secret`).
4. Broadcast → start a capture → enter a room → **Go live…**. Watch → the same room → **Join**.

For a second PC on your network, bind to the LAN address instead (for example
`--bind 0.0.0.0 --node-ip 192.168.x.y`), allow TCP 7880–7881 and UDP 7882 (the dev server's media port, as its log shows) through the
firewall, and enter `ws://192.168.x.y:7880` on both PCs. **Never expose a `--dev` server to the
internet:** its keys are public.

## Later (Phase 5 onwards)

A production setup will be a Docker Compose file with:

- **LiveKit server** with your own generated API key/secret, ports 7880 (API/WS), 7881/TCP and
  50000–60000/UDP (media), TURN/TLS on 5349 or 443, and a real TLS certificate for `wss://`.
- **Cinema.Server** (ASP.NET Core): rooms, permissions, and short-lived token signing, so the API
  secret stays on the server and users no longer enter keys. PostgreSQL (SQLite for small installs).

API keys/secrets come from environment variables or a secrets file you create — none are shipped.
