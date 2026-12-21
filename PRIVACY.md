# Privacy

Privacy is a requirement, not an option.

## Phase 1 behaviour

- **Nothing leaves your PC.** The capture is shown only to you as a preview.
- Capture never starts when the game or plugin starts. It starts only after you pick a source and
  tick the confirmation — every time.
- While capturing, an indicator is always visible (it has no close button) and Windows shows its
  own yellow capture border around the source.
- Stop any time: Stop button, `/cinema stop`, or **Ctrl+Shift+F12** system-wide.
- Capture stops automatically if the source closes, the game exits, or the plugin unloads.
- While you draw a capture region, the preview shows the whole source so you can see what you are
  selecting — on your screen only.
- Nothing is recorded or saved to disk. Window titles are listed only inside your own game client.
- KittyCast warns that whole-monitor capture can show private messages, notifications and passwords,
  and lists applications first because single-app capture is safer.

## Phase 2 behaviour (audio)

- Audio is captured only together with a capture you started, and the start dialog says what
  sound will be captured ("everything your PC plays except FFXIV", "audio from <app>", or none).
- **Nothing leaves your PC** in this phase either: audio is mixed and shown as level meters only.
  Nothing is recorded or saved.
- **Microphone:** off by default. It needs its own tick in the start dialog (separate from the
  capture consent), or its own confirmation if you turn it on during a capture. Its on state is
  never saved: it is off again after every stop. While it is on, the capture indicator shows
  **MIC ON**. Every stop path (Stop, `/cinema stop`, Ctrl+Shift+F12, source closed, unload) closes
  the microphone before the stop is reported.
- "Everything except FFXIV" excludes the game and KittyCast itself, so viewers will not hear your game
  or an echo of the stream.

## Phase 3 behaviour (world screens)

- Screens exist only in your own game client: nothing is written to housing data, the game
  server, or any other player. Other players see nothing.
- Screen positions are saved in KittyCast's plugin config, keyed by zone or by world/ward/plot/room.
- Screens show video only while you are capturing (with the usual consent and indicator); they
  never start a capture by themselves.

## Phase 4 behaviour (streaming, test builds)

- Nothing is streamed unless you press **Go live** while capturing and tick a separate confirmation
  that names the room, the server, the picture, the sound and — if on — the microphone. "LIVE" is
  shown in the capture indicator (which cannot be hidden), the window header and the preview.
- A broadcast ends when its capture ends, for any reason (stop button, `/cinema stop`,
  Ctrl+Shift+F12, the source closing, the game or plugin closing).
- While you edit the capture region, viewers keep the region you last applied; the uncropped source
  is never broadcast.
- There is no built-in server. You enter your own server's address; KittyCast connects to nothing else.
- Others in the room see the display name you set (default "KittyCast user") and a random id made for
  this install. Your character name, world and account are never sent.
- Right-click **Invite to KittyCast** (A97): by default the guest appears in the room as "Guest", and
  no character name is sent. If the host ticks **Use the player's first name in right-click invites**
  (Settings, off by default), the invited player's character first name is put in the invite's signed
  pass. It then reaches the host's server when the guest joins, and everyone in the room sees it in
  the viewer list. The world name is only used for the `/tell` line on the host's clipboard and is
  never sent.
- Watching only receives: nothing from your PC is sent to the room.
- Keys of your own server that you enter in Settings are stored **encrypted** in KittyCast's settings
  file with Windows' data protection (DPAPI) for your Windows account (A98): another Windows account or
  PC can't read them, and KittyCast then treats them as not set. They are in plain text only in memory
  while the game runs, so a program running as you could still get them. Keys from older versions are
  encrypted the first time this version loads. Host from this PC needs no keys here (it keeps its own
  in its folder). On Linux (Wine), Wine's own version of this encryption is used: its key is derived
  from the user name and a fixed value, so it hides the keys from a casual look but is weaker than on
  Windows. If encryption is not available at all, the keys are kept in memory only and never saved
  (A107).
- Invites (M3) contain a watch-only pass for one room and the server's address, never the server keys.
  Treat an invite like a ticket: whoever has it can watch until it expires. Joining with an invite
  connects you to the server named in it, whose operator (the host) sees your IP address; only join
  invites from people you trust. Hosting at home means guests connect to your home IP address.
- Media goes through the server (SFU), so other participants don't get your IP address from KittyCast;
  the server operator does. Cinema does not record; viewers could still record their own screen.

## Radio: audio-only broadcasts (A108–A112)

- An audio-only session records only what you pick under Share → Sound only: everything your PC plays except
  FFXIV and KittyCast itself, one application, and/or your microphone. It starts only after a
  confirmation that names that sound; starting it sends nothing anywhere (meters only).
- **Microphone:** off by default, its own confirmation every time (at the start or when turned on
  later), off again after every stop, and shown as **MIC ON** on the indicator. Optional noise
  reduction runs on your PC on the microphone only; the music is never processed.
- Nothing is broadcast until **Go live (audio)** and a separate confirmation naming the room, the
  server, the sound, the quality and — if on — the microphone. The indicator (which stays visible when
  the game UI is hidden) shows "Capturing audio: <source>" and "ON AIR (audio)".
- The broadcast is sound only: no picture is sent. It ends when the audio session ends for any reason
  (Stop, `/kittycast stop`, Ctrl+Shift+F12, unload). Only one capture runs at a time: starting a screen
  capture asks first and ends the audio session, and the other way round.
- The same server, room, display name and invite rules as screen broadcasts apply (see above).
- The upload speed you type is used for the listener estimate only and never sent anywhere.
- Under Wine/Proton (Linux) nothing can be broadcast, audio included; listening works.

## My rooms on Home: saved rooms (A102–A105, A116)

- **What is saved, on your PC only:** each room you joined, or kept with **Save for later** (the room code or invite itself, the room
  name, the host's display name as last seen, when you last joined, an invite's expiry and server address,
  and whether you asked to be notified). An invite is removed when it expires. At most 20 rooms, in KittyCast's settings file. Nothing about saved rooms is sent anywhere
  except the status question below.
- **Live status:** while you are logged in, KittyCast asks the host server of each room saved from a room code about once a
  minute whether the room is live (`POST https://<host>/cinema/status` with the room name and the
  room's password from the code; less often when a host doesn't answer, up to every 15 minutes). The
  answer is only "live or not" and how many are watching. This shows the host's server **your IP
  address** and that you are still interested in their room, each time it asks. No name, character or
  other data is sent with it.
  **Save for later** on a room code starts these questions too, even though you haven't joined. Rooms
  saved from an invite are never asked about.
- **Turning it off:** press **Forget** on a room to remove it and stop asking its host. There is no
  question while you're logged out, and none for a host whose KittyCast is too old to answer (until
  KittyCast reloads).
- **Notifications** ("Notify: on", off by default) are shown only on your PC and use the same answers;
  they send nothing extra. One switch in Settings turns them all off (the status question goes on until
  you forget the room).
- **Hosts:** your companion answers these questions only while KittyCast runs, only with the room's
  password, and never with who is watching.

## Later phases (commitments)

- Viewers never see your IP address: media goes through the SFU.
- Broadcasts are not recorded or retained by default.
- Only the data needed for rooms is stored (installation id, display name you choose, room settings).
