# KittyCast

Screen sharing, watch parties and virtual screens inside Final Fantasy XIV — a Dalamud plugin plus a
small companion process. Independent of any Free Company, venue or community.

> **Status: testing build.** Capture with sound, in-world screens, broadcasting to friends who watch
> in their own game (invites, room codes, a corner screen), hosting from your own PC in three steps,
> and shared screen setups. See [ROADMAP.md](ROADMAP.md) for exactly what is done and tested in game.

## Install (testing)

In game: `/xlsettings` → **Experimental** → **Custom Plugin Repositories**, add
`https://raw.githubusercontent.com/ventechxiv/Cinema/main/repo.json` (or the combined
`https://raw.githubusercontent.com/ventechxiv/DalamudPlugins/main/repo.json`), save, then install
**KittyCast** from the plugin installer.

## Watching a friend's broadcast

1. Ask them for an invite (they make it on their **Share** tab, once their room is set up) or a room code. An invite is
   for one person and expires after the time they chose.
2. Copy the whole code, then on KittyCast's **Home** press **Paste**, then **Join**.

Watching only receives: no picture or sound is sent from your PC. The host's server sees your IP address,
and others see the name in the invite (or, with a room code, your display name: your
character's first name unless you change it in Settings). Invites
made by right-clicking a player say "Guest", unless the host turned on **Use the player's first name in
right-click invites** in Settings: then the invite carries your character's first name, which the host's
server and the room see. Your full character name and world are never sent. Their stream also shows on your world screens while you watch.

## Broadcasting

Broadcasting works two ways:

- **Host from this PC** (Settings): KittyCast downloads and runs a small streaming server on your PC
  and opens the router ports for you. Three steps, no server knowledge needed; your router needs UPnP.
- **Your own LiveKit server:** enter its address and keys in Settings. To set one up yourself, see
  [SELF_HOSTING.md](SELF_HOSTING.md).

## What works today

- `/kittycast` opens the window (`/cinema` still works). **Share** tab: pick a monitor or application, confirm, and see a
  live preview. Cursor on/off, FPS cap, crop to a region (applied live).
- A capture indicator stays on screen while capturing. Stop with the button, `/kittycast stop`, or
  **Ctrl+Shift+F12** from anywhere (even with the game unfocused).
- Capture stops by itself if the window/monitor goes away, and the companion exits with the game.
- Audio: the captured window's app, one app you choose, or everything except FFXIV; optional
  microphone (off by default, asked for separately each time). Volume, mute and meters per input.
- **Decorate** tab (experimental, checked in game): place screens in the world that show
  your capture preview, with a move/rotate/size editor, presets and undo; saved per zone or house.

## How it works

```
FFXIV + KittyCast plugin  ⇄ (authenticated named pipe) ⇄  Cinema.Capture.exe
        ▲                                                │ Windows Graphics Capture
        └──────── GPU shared texture (no CPU copy) ◄─────┘
```

Details: [ARCHITECTURE.md](ARCHITECTURE.md). Research and licence notes: [docs/RESEARCH.md](docs/RESEARCH.md).

## Build

Requires the .NET 10 SDK, Windows 10 2004+ and a Dalamud dev install (XIVLauncher).

```powershell
dotnet build Cinema.slnx
dotnet test tests/Cinema.Tests
```

The plugin output (with the companion in `capture\`) is in `src/Cinema.Plugin/bin/Debug/`.
More in [DEVELOPMENT.md](DEVELOPMENT.md) and [TESTING.md](TESTING.md).

## Documents

[ARCHITECTURE](ARCHITECTURE.md) · [ROADMAP](ROADMAP.md) · [DEVELOPMENT](DEVELOPMENT.md) ·
[TESTING](TESTING.md) · [PERFORMANCE](PERFORMANCE.md) · [SECURITY](SECURITY.md) ·
[PRIVACY](PRIVACY.md) · [LICENSES](LICENSES.md) · [SELF_HOSTING](SELF_HOSTING.md) ·
[TROUBLESHOOTING](TROUBLESHOOTING.md) · [CHANGELOG](CHANGELOG.md)

## Licence

MIT — see [LICENSE](LICENSE).

## Third-party plugin notice

Dalamud plugins are third-party tools and are against Square Enix's terms of service; using them is
at your own risk. KittyCast does not automate gameplay, does not change anything on game servers, does
not send media through game servers or chat, and does not hide itself.
