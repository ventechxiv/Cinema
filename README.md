# Cinema

Screen sharing, watch parties and virtual screens inside Final Fantasy XIV — a Dalamud plugin plus a
small companion process. Independent of any Free Company, venue or community.

> **Status: Phase 2 (local capture preview with audio).** Cinema can capture a monitor or window you
> pick, show it live inside the game, and capture its sound (and optionally your microphone) with
> level meters. Nothing is sent to anyone yet. Broadcasting and in-world screens are planned — see
> [ROADMAP.md](ROADMAP.md) for exactly what is done and tested.

## What works today

- `/cinema` opens the window. **Broadcast** tab: pick a monitor or application, confirm, and see a
  live preview. Cursor on/off, FPS cap, crop to a region (applied live).
- A capture indicator stays on screen while capturing. Stop with the button, `/cinema stop`, or
  **Ctrl+Shift+F12** from anywhere (even with the game unfocused).
- Capture stops by itself if the window/monitor goes away, and the companion exits with the game.
- Audio: the captured window's app, one app you choose, or everything except FFXIV; optional
  microphone (off by default, asked for separately each time). Volume, mute and meters per input.
- **Screens** tab (experimental, checked in game): place screens in the world that show
  your capture preview, with a move/rotate/size editor, presets and undo; saved per zone or house.

## How it works

```
FFXIV + Cinema plugin  ⇄ (authenticated named pipe) ⇄  Cinema.Capture.exe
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
at your own risk. Cinema does not automate gameplay, does not change anything on game servers, does
not send media through game servers or chat, and does not hide itself.
