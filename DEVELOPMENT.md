# Development

## Layout

```
Cinema.slnx
src/Cinema.Shared     net10.0 — IPC protocol, validation, capture models, CaptureController, quality presets
src/Cinema.Capture    net10.0-windows10.0.19041.0 exe — companion (WGC capture, shared surface, hotkey)
src/Cinema.Plugin     Dalamud.NET.Sdk 15 — plugin (UI, companion launcher, shared texture receiver)
tests/Cinema.Tests    xunit v3 — unit tests for Shared
tools/Cinema.CaptureProbe  out-of-game end-to-end check of the companion (needs a GPU + desktop)
docs/RESEARCH.md      Phase 0 findings
```

Building `Cinema.Plugin` also builds `Cinema.Capture` and copies it into `bin/<cfg>/capture/`
(MSBuild task in the plugin csproj; it is not a ProjectReference because the TFMs differ).

## Rules

- Do not invent Dalamud, FFXIVClientStructs or library APIs: check the installed assemblies
  (`%APPDATA%\XIVLauncher\addon\Hooks\dev\*.xml`, or reflect with MetadataLoadContext).
- Don't open Aetherphone/AlphaChannel source while writing the equivalent Cinema code (they are
  (A)GPL; see docs/RESEARCH.md).
- Plugin D3D work only in `UiBuilder.Draw`, never blocking. No I/O on game threads.
- Every IPC message type gets a validator case and a hostile-payload test.
- Keep ROADMAP.md statuses honest after every change.

## Running in game

1. `dotnet build Cinema.slnx`
2. Dalamud → Settings → Experimental → Dev Plugin Locations: add
   `…\plugins\Cinema\src\Cinema.Plugin\bin\Debug\Cinema.dll`, then enable Cinema in the dev plugins list.
3. `/cinema`.

Companion logs appear in the Dalamud log prefixed `[Capture]`.
