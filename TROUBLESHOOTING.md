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
