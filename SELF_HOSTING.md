# Self-hosting

KittyCast has no built-in server: every user enters the address of a server they (or their group) run.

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
3. In KittyCast → **Settings** (the gear), tick **Advanced**; under "Your own server", open **Developer tools** and press **Use local dev-server keys** (fills in
   `ws://127.0.0.1:7880`, `devkey`, `secret`).
4. Share → start a capture → enter a room → **Go live…**. To watch it yourself: Settings → Advanced →
   "Watch a room on your own server" → the same room → **Join**.

For a second PC on your network, bind to the LAN address instead (for example
`--bind 0.0.0.0 --node-ip 192.168.x.y`), allow TCP 7880–7881 and UDP 7882 (the dev server's media port, as its log shows) through the
firewall, and enter `ws://192.168.x.y:7880` on both PCs. **Never expose a `--dev` server to the
internet:** its keys are public.

## Hosting on your own PC for friends over the internet (Phase 4 M3, testing)

Scripts in `tools/hosting` set up LiveKit with **your own random keys** (not `--dev`), Caddy for
`wss://` with a free Let's Encrypt certificate, and a free DuckDNS name. Guests get **invite codes**
(watch-only tokens for one room, signed on your PC): they never see your keys.

Before you start:

- Your router must have a real public IP (no CGNAT) and UPnP on. `Update-DuckDns.ps1` reads the
  router's address over UPnP and refuses private/CGNAT addresses.
- A VPN that carries all your traffic breaks hosting (replies leave through the VPN). Disconnect it
  while hosting, or exclude `livekit-server.exe` and `caddy.exe` with its split tunnelling. With Host from this PC the two
  programs are in `%LOCALAPPDATA%\Cinema\Host\programs`; Settings shows the steps while a VPN is on. The VPN must also
  allow access to the local network, or the router can't be reached.
- Your home upload carries one copy of the stream per viewer (about 2.5 Mbit/s each at 720p).

Steps (PowerShell; add `-ExecutionPolicy Bypass` to `powershell -File` if scripts are blocked):

1. Make a DuckDNS name (sign in at duckdns.org). Put the name (without `.duckdns.org`) in
   `%LOCALAPPDATA%\CinemaServer\duckdns-domain.txt` and the account token in `duckdns-token.txt`.
2. Get `livekit-server.exe` as above (checksum checked).
3. From an **elevated** PowerShell (firewall rules need it), once:
   `tools\hosting\Install-CinemaServer.ps1 -LiveKitExe <path to livekit-server.exe>`
   This makes the keys, downloads Caddy (SHA-512 checked) and adds three inbound firewall rules
   (group "Cinema server": TCP 443 for Caddy, TCP 7881 and UDP 7882 for LiveKit).
4. Each time you host: `tools\hosting\Start-CinemaServer.ps1`. It updates DuckDNS, asks the router to
   forward TCP 443, TCP 7881 and UDP 7882 to this PC **only while it runs**, and starts LiveKit and
   Caddy. Ctrl+C stops both and removes the forwards.
5. In KittyCast → Settings → Advanced → Your own server: **Use this PC's KittyCast server** (shown once the server is installed; your game connects to
   `ws://127.0.0.1:7880`; invites carry `wss://<name>.duckdns.org`). Go live, then **Invite a viewer**.

## Whose IP address is visible (A130)

| Where the server runs | What people with your code can find | What you, the host, can find |
|---|---|---|
| **Your PC or home** (Host from this PC, or `tools/hosting`) | **Your home IP address**: the code contains it, or a name that leads to it | Your guests' IP addresses |
| **A rented server** | The rented server's IP address, not your home one | Your guests' IP addresses, in the server's logs or connections |

- **Guests** don't get each other's IP addresses from KittyCast: everything goes through the server.
- **Saved rooms** ask the server about once a minute whether the room is live, so it sees the IP address of everyone
  who saved your room code, even when they don't join. **Forget** on their side stops it.
- **The certificate** is listed in public logs and the entry stays there: your IP address with Host from this PC,
  your server's name with `tools/hosting` or a rented server. A name looked up later leads to its current address.

**Staying safer**

- Give codes only to people you trust; don't post them in public chats or Discord servers.
- If a room code gets out, press **New room code**. People who saw the old one may still have your IP address.
  Restarting your router sometimes gets you a new one, depending on your provider.
- Give invites a short time: they work until they expire.
- To keep your home IP address out of codes, run the server somewhere else, such as a rented server. KittyCast
  can use one, but you set it up yourself; a simpler way is planned (ROADMAP, Phase 5).

An IP address usually shows a rough area and an internet provider, not a name. The main risk is someone flooding
the connection.

## Stop guests asking Twilio and Google for their address (A126)

Unless told otherwise, LiveKit tells everyone who joins to ask Twilio's and Google's servers for their own
internet address, so those companies see your guests' IP addresses. A server with a public address doesn't need it.

- **Host from this PC** and `Start-CinemaServer.ps1` turn it off by themselves.
- **Already self-hosting with the scripts?** Get the current `tools/hosting` folder and start the server again.
  You don't need to run `Install-CinemaServer.ps1` again: the start script writes LiveKit's config every time,
  so an edit to `livekit.yaml` in `%LOCALAPPDATA%\CinemaServer` would be overwritten.
- **Your own LiveKit config?** Add this inside its `rtc:` section and restart LiveKit:

  ```yaml
  rtc:
    stun_servers:
      - 127.0.0.1:9
  ```

  `127.0.0.1:9` is each guest's own PC, where nothing answers. Leaving the list empty brings Twilio and
  Google back. **Don't put your server's own address there:** guests would drop the picture and sound that
  come from it. Only do this if guests can reach the server's media ports directly (they can when invites
  already work without a TURN server).
- **LiveKit `--dev`** has no config file, so it still names them. It is meant for testing only.

## Room codes (A81)

A room code is one reusable code for a whole group. Share it only with people you trust (see "Whose IP address
is visible" above). Everyone joins under their own name (their character's first name, or the one they typed in Settings). The host's KittyCast answers the joins:
Caddy passes `https://<server>/cinema/join` to KittyCast's companion on `127.0.0.1:7884`, which checks
the room's password and hands out a watch-only pass (a fresh identity for every joiner).

- **Host from this PC** (Settings) sets this up by itself.
- **A server set up with `tools/hosting` before 0.1.0.10** needs the route: run
  `Install-CinemaServer.ps1` again, or add this to the site block in its Caddyfile and restart it:

  ```
  handle /cinema/join {
  	reverse_proxy 127.0.0.1:7884
  }
  handle /cinema/status {
  	reverse_proxy 127.0.0.1:7884
  }
  handle {
  	reverse_proxy 127.0.0.1:7880
  }
  ```
  (replacing the single `reverse_proxy 127.0.0.1:7880` line).
- **From 0.1.0.15 the companion answers on port 7884** (it was 7890, which the Clash proxy also uses).
  If you added the route for 0.1.0.10–0.1.0.14, change `7890` to `7884` in it and restart the server.
- **Live status (A103, next version):** guests who saved your room ask `https://<server>/cinema/status`
  about once a minute to show "Live now". If you set up your server with an older
  `Install-CinemaServer.ps1`, add the `/cinema/status` block above (or run the script again) and
  restart the server; without it, guests see "host's KittyCast is too old for live status".
- Joins only work while the host has KittyCast open on the server PC. "New room code" changes the
  password; the old code stops working, people already watching stay.

## Later (Phase 5 onwards)

A production setup will be a Docker Compose file with:

- **LiveKit server** with your own generated API key/secret, ports 7880 (API/WS), 7881/TCP and
  50000–60000/UDP (media), TURN/TLS on 5349 or 443, and a real TLS certificate for `wss://`.
- **Cinema.Server** (ASP.NET Core): rooms, permissions, and short-lived token signing, so the API
  secret stays on the server and users no longer enter keys. PostgreSQL (SQLite for small installs).

API keys/secrets come from environment variables or a secrets file you create — none are shipped.
