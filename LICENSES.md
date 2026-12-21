# Licences

## Cinema itself

**MIT** — see [LICENSE](LICENSE). Copyright (c) 2026 ventechxiv. No code from GPL/AGPL projects is
included (that is what keeps MIT possible; see docs/RESEARCH.md).

## Artwork

The cat pictures in `art/mascots/` are original artwork made for KittyCast, under the same MIT licence as
the code. The plugin ships PNG copies; the SVG originals stay in this repository.

## Dependencies in use (Phases 1–4)

| Component | Version | Licence | Used by | How |
|---|---|---|---|---|
| Dalamud, Dalamud.Bindings.ImGui | API 15 | AGPL-3.0 (Dalamud) | Plugin | Host runtime, referenced not redistributed |
| TerraFX.Interop.Windows | 10.0.26100.5 | MIT | Plugin (Dalamud's copy), companion (NuGet) | D3D11/DXGI/Win32 bindings |
| Microsoft.Windows.SDK.NET (CsWinRT projection) | via `net10.0-windows10.0.19041.0` | MIT | Companion | Windows Graphics Capture |
| .NET runtime | 10 | MIT | Both | XIVLauncher's bundled runtime runs the companion |
| NAudio.Wasapi + NAudio.Core | 3.3.0 | MIT | Companion | WASAPI process loopback, microphone capture, audio session list |
| Livekit.Rtc.Dotnet (with the native livekit_ffi.dll) | 0.1.9 | Apache-2.0 | Companion | Joining rooms, publishing and receiving video/audio (pre-1.0 community wrapper) | 
| OpenH264 / FFmpeg H.264 (built into livekit_ffi.dll) | — | BSD-2-Clause / LGPL; H.264 patents | Companion | Encoding/decoding H.264. Patent licensing for distributing H.264 software must be settled before Phase 10 (VP8 is the royalty-free fallback) |
| Windows Media Foundation + the graphics driver's H.264 encoder (NVENC / AMF / Quick Sync MFT) | — | Part of Windows / the installed GPU driver; nothing shipped | Companion | Hardware H.264 encoding since Phase 4 M2. Same H.264 patent question as above for what Cinema distributes |
| Google.Protobuf | (dependency of Livekit.Rtc.Dotnet) | BSD-3-Clause | Companion | LiveKit FFI messages |
| LiveKit server | 1.13.11 | Apache-2.0 | Not shipped | Development/test server, downloaded by the developer; users run their own |

## Planned (evaluated in Phase 0)

| Component | Licence | Notes |
|---|---|---|
| libmpv (LGPL build) | LGPL-2.1+ | Loaded dynamically, user-replaceable; ship notices + source offer |

## References not used as code

| Project | Licence | Relationship |
|---|---|---|
| Aetherphone / MogCast (gitlab.com/aetherphone/ffxiv-aetherphone) | AGPL-3.0-or-later | Techniques studied (see docs/RESEARCH.md); no code copied |
| AlphaChannel (github.com/Voudi/AlphaChannel, now 404) | GPL-3.0-or-later (per Aetherphone notices) | Not reachable; nothing used |
