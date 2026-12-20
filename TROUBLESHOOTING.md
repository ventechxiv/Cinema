# Troubleshooting

| Symptom | Likely cause / fix |
|---|---|
| Broadcast tab says "Offline" / "files are missing" | The `capture` folder next to `Cinema.dll` is missing — rebuild or reinstall. |
| "did not respond in time" | Companion could not start. Check `/xllog` for `[Capture]` lines; antivirus may block `Cinema.Capture`. |
| "Could not open the capture texture … different GPU?" | Game and companion on different adapters (laptops with two GPUs). Report it with Diagnostics. |
| Preview black for a window | Some apps (DRM video players, protected content) render black to capture — by design. Minimised windows don't produce frames. |
| Chat: "Ctrl+Shift+F12 is already used" | Another app owns the hotkey; use the Stop button or `/cinema stop`. |
| Can't find the companion in Task Manager | Look for **Cinema.Capture** (Details tab: `Cinema.Capture.exe`). Builds before 2026-12-06 evening showed it as ".NET Host". |
| "Select on preview…" is greyed out | Start the preview of that source first; the region is drawn on the live picture. |
| Region shows the wrong part after the app window was resized | Regions are in pixels from the top-left; open "Adjust on preview…" and redraw. |
| Preview shows the game inside the game | You picked the game window or the monitor it is on; pick another source. |
| Capture stopped on its own | The source closed, the graphics device was reset, or the emergency hotkey was pressed; chat says which. |
| Watching: the picture stutters or the delay keeps growing (far-away viewers) | Their connection can't carry the stream: KittyCast sends one quality to everyone. Broadcast at **720p · 30 FPS** for internet viewers. Each viewer also uses one copy of your home upload. |
| Watching: sound behind the picture | Update to 0.1.0.4 or later (shorter audio queues A63, lip sync A66). If it remains, send the `Watch … stats` lines from `/xllog`: they show the audio buffers. |
| Watching yourself: "waiting for a broadcast" forever | Your saved invite is for another room. **Forget this invite**, make a new one for the room you are live in, and paste it. |
| Black picture, "Could not open the capture texture (0x80070057)" | Update to 0.1.0.6 or later: watching then switches to shared memory by itself (A69–A70). The Broadcast tab preview stays black on such PCs for now. If watching stays black, send `dalamud.log`. |
| "did not respond in time" on 0.1.0.1 or older, with "Access is denied" in `/xllog` | Fixed in 0.1.0.2 (A62): update KittyCast. |

| Problem | What to do |
|---|---|
| "Invite to KittyCast" is missing from the right-click menu | It appears only on players, and only once your streaming server, keys and room are set (Live and Settings tabs). |
| A friend says your invite is "not a KittyCast invite" | They are on 0.1.0.6 or older: short invites (`cinema2:`) need 0.1.0.7 or later. |
| Settings: "Keys not set on this PC" | The own-server API key and secret are stored encrypted for one Windows account on one PC (A98). They can't be read after moving the settings to another PC or account, or where the system can't decrypt them (some Linux/Wine setups, A107): enter them again. If it says they "work until the game closes", this system can't store them encrypted, so KittyCast keeps them only in memory and never writes them in plain text; use **Host from this PC** or enter them each session. |
| Linux (Wine/Proton): "Screen capture does not work under Wine/Proton" | Expected: on Linux KittyCast can watch but not broadcast. If watching fails too, send `dalamud.log`. |
| Capturing a browser: the picture stops (Source FPS 0) while the game is in front | The browser stops drawing windows that are completely covered. **Turning off the browser's hardware acceleration fixed it for a tester** (Firefox: Settings → General → Performance → untick "Use recommended performance settings" and "Use hardware acceleration when available", then restart Firefox; Chrome/Edge: Settings → System → "Use graphics acceleration when available"). Otherwise keep part of the browser window visible or put it on another monitor. Firefox's `about:config` setting `widget.windows.window_occlusion_tracking.enabled` = `false` (then restart Firefox) did not help one tester. |
| The video area is black (Crunchyroll, Netflix, Disney+ and other paid streaming), the rest of the page shows | Those services protect their video so screen capture sees black. KittyCast does not get around that, by design. Your viewers would see black too. |
