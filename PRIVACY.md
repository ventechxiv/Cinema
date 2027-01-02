# Privacy

Privacy is a requirement, not an option.

## Capturing your screen

- **Starting a capture sends nothing.** Only you see it, as a preview, until you go live (a separate step
  with its own confirmation, see "Streaming" below).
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

## Sound and microphone

- Audio is captured only together with a capture you started, and the start dialog says what
  sound will be captured ("everything your PC plays except FFXIV", "audio from <app>", or none).
- **While you are live, the sound you chose is sent to everyone in the room.** While you are not live it stays
  on your PC and is only shown as level meters. KittyCast never records or saves it.
- **Microphone:** off by default. It needs its own tick in the start dialog (separate from the
  capture consent), or its own confirmation if you turn it on during a capture. **While you are live, it is sent to everyone in the
  room; when you are not live, it stays on your PC.** Its on state is
  never saved: it is off again after every stop. While it is on, the capture indicator shows
  **MIC ON**. Every stop path (Stop, `/cinema stop`, Ctrl+Shift+F12, source closed, unload) closes
  the microphone before the stop is reported.
- "Everything except FFXIV" excludes the game and KittyCast itself, so viewers will not hear your game
  or an echo of the stream.

## World screens

- Screens exist only in your own game client: nothing is written to housing data, the game
  server, or any other player. Other players see nothing.
- Screen positions are saved in KittyCast's plugin config, keyed by zone or by world/ward/plot/room.
- Where your screens are leaves your PC only if you copy a screen code and give it to someone.
- Screens show what you are capturing or watching; they never start a capture or join a room by themselves.

## Streaming (test builds)

- Nothing is streamed unless you press **Go live** while capturing and tick a separate confirmation
  that names the room, the server, the picture, the sound and — if on — the microphone. "LIVE" is
  shown in the capture indicator (which cannot be hidden), the window header and the preview.
- A broadcast ends when its capture ends, for any reason (stop button, `/cinema stop`,
  Ctrl+Shift+F12, the source closing, the game or plugin closing).
- While you edit the capture region, viewers keep the region you last applied; the uncropped source
  is never broadcast.
- KittyCast has no server of its own and collects nothing. It connects to:
  - the server you broadcast through: this PC (**Host from this PC**), your own server's address, or your own project at
    LiveKit Cloud (see "Online server" below);
  - the server in an invite or room code that you join, and, for rooms saved from a room code, that host
    again to ask whether the room is live;
  - with **Host from this PC**: GitHub (to download the two server programs), your router (to open the ports)
    and Let's Encrypt (for the certificate of your public IP address, which is then listed in public
    certificate logs);
- Finding your own internet address: a LiveKit server can tell everyone in a room to ask "STUN" servers for it.
  Those servers see your IP address, not the room, the picture or the sound.
  - With **Host from this PC**, and with a server started by the `tools/hosting` scripts, no outside company is
    asked: the only address given is your own PC.
  - If the host uses an older KittyCast (0.1.0.18 or earlier), older scripts, or a server set up another way
    without the setting in SELF_HOSTING.md, your PC asks servers run by Twilio and Google. The host's server
    decides this, not your KittyCast.
- Others in the room see your display name and a random id (one made for this install while you broadcast; when you watch, a new one each time you
  join with a room code, or the one in your invite). If you haven't typed a
  display name in Settings, it is your character's **first name** (A166). Type another name, or untick **When empty, use
  my character's first name** to appear as "KittyCast user". Your surname, world and account are never sent.
- **Bans** (A167): when you join with a room code, KittyCast sends the host an id made from a secret on your PC and the
  address of the host's server (the secret itself is never sent), so that a host can ban you. Different hosts can't tell from it that you are the same person.
  While KittyCast runs, the host's PC remembers which internet address and id each room-code guest used. If the host bans
  someone, it keeps on the host's PC only the name they used, the date and scrambled (hashed) fingerprints of these, never
  the address itself. (Someone who gets hold of the host's settings file could still work an address out from its fingerprint.)
  Pressing **Unban** deletes them.
- Right-click **Invite to KittyCast** (A97): by default the guest appears in the room as "Guest", and
  no character name is sent. If the host ticks **Use the player's first name in right-click invites**
  (Settings, off by default), the invited player's character first name is put in the invite's signed
  pass. It then reaches the host's server when the guest joins, and everyone in the room sees it in
  the viewer list. The world name is only used for the `/tell` line on the host's clipboard and is
  never sent.
- Watching only receives: no picture or sound from your PC is sent to the room. The room sees your name (above)
  and the host's server sees your IP address.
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
  the server operator does. If you host, you are that operator: guests connect to your address, and you can
  see theirs. Cinema does not record; viewers could still record their own screen.

## What the host's server learns about you

When you join a room, the host's server receives your display name, your IP address, your Windows version and your
PC's model name (the streaming software, LiveKit, sends the last two). With Host from this PC, the server's log on the
host's PC can contain them. That log is replaced each time hosting starts.

## Online server (A175)

Instead of hosting from your PC, you can go live through your own account at LiveKit Cloud, an outside company. Nothing is
sent there unless you set it up.

- **What LiveKit receives while you use it:** the picture and sound you broadcast, the room's name, each person's name and random id in
  the room, and the IP address, Windows version and PC model of you and everyone who joins. What it keeps, and for how long, is up
  to LiveKit's own privacy policy and your project's settings there. KittyCast never asks it to record.
- Your friends don't get your home IP address this way, and you don't see theirs in KittyCast.
- Your project's API key and secret are stored like those of an own server (encrypted, see above). The secret itself is never sent:
  **Check and use** sends LiveKit a one-minute pass made with it. **Paste what I copied** reads your clipboard once, when you
  press it, and only to fill in the boxes on your PC.
- If you join a room on someone's online server, LiveKit sees your IP address and the name in your invite. Its server may also
  have your PC ask "STUN" servers for your address, as described above.

## Whose IP address is visible (A130)

KittyCast doesn't show other people's IP addresses on screen: a room on someone's home connection is called
"their own PC". An address you typed yourself is shown where you typed it, in Settings. Someone with technical
know-how can still look addresses up:

| Situation | Whose IP address is visible |
|---|---|
| **You host from your PC** (Host from this PC, or a server at home) | Anyone with your room code or invite can find **your home IP address**: the code contains it, or a name that leads to it. They need it to connect. |
| **Friends join your room** | They connect straight to your PC, so **you could find their IP addresses**. |
| **You join someone's room** | The host could find **your IP address** in the same way. |
| **Trusted rooms** | Off by default. If you turn on "Join trusted rooms by themselves" and mark a room, KittyCast connects to that host **without asking** when it goes live or its code is posted in chat, so the host could find **your IP address** then. Only that exact code counts; chat is only looked at on your PC. |
| **People watching the same room** | They **don't** get each other's IP addresses from KittyCast: everything goes through the host. |
| **Saved rooms** | For a room saved from a room code, KittyCast asks its host about once a minute, while you're logged in, whether it is live. The host's server sees **your IP address** each time, even if you never join. **Forget** stops it. |
| **Public certificate log** | Hosting from your PC needs a security certificate for your IP address (or for your server's name). Certificates are listed in public logs and **the entry stays there**. It has no name, character or room of yours, except the server name you chose. |

An IP address usually shows a rough area and your internet provider, not your name or street address. The main
risk is someone flooding your connection to knock you offline.

**Staying safer**

- Give codes only to people you trust, and don't post them in public chats or Discord servers.
- If a room code gets out, press **New room code**. The old one stops working, but people who saw it may still have
  your IP address. Restarting your router sometimes gets you a new one, depending on your provider.
- An invite can't be cancelled by itself: it works until it expires, so choose a short time.
- To keep your home IP address out of codes, use a server that isn't at your home (see SELF_HOSTING.md). There is
  no simple built-in way yet; it is on the roadmap.

KittyCast tells you this too: once before you first host from your PC, under the copy buttons, and once per code
when your own room code appears in FC, linkshell, party or alliance chat. For that last one it only looks at chat
on your PC; nothing is sent. It keeps a short fingerprint of the codes it already mentioned, not the codes.

## Radio: audio-only broadcasts (A108–A112)

- An audio-only session captures only what you pick under Share → Sound only: everything your PC plays except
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

## The media player (A129)

- **What is read:** while the player window is open, or while you capture and it may open by itself, KittyCast asks
  Windows which apps have media controls, what is playing (title and artist) and which buttons work. This is what
  Windows itself shows next to the volume control. After you close the window it stops, unless you're capturing and
  it may still open by itself.
- **It stays on your PC.** Song titles and app names are never sent to the room, a server or anyone else, and are not
  saved or written to the log.
- **Only you can press the buttons**, by clicking them or with a `/kittycast` command. Nobody in the room can, and
  people who watch or listen don't get them.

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

- Today, if you host from your PC (or a server at home), your room codes and invites contain your home IP
  address. A server somewhere else avoids that, but you have to set it up yourself; a simple way is on
  the roadmap (Phase 5).
- Broadcasts are not recorded or retained by default.
- Only the data needed for rooms is stored (installation id, display name you type, room settings).
