# Changelog

## 0.1.0.33 — testing build (2027-01-02)

- **Your own server:** the **Use this PC's KittyCast server** button now only shows if you set up a server by hand on this PC. Once your
  address and keys are filled in, KittyCast says they are saved and that you can go live (A178).
- **Online server:** the button under the hosting error now takes you straight to the steps, or switches to your online server if it's
  already set up. **Your own server** under Advanced points there too, so you only have to enter your details in one place (A179).
- **Small capture indicator:** a new setting under **Privacy** shrinks the bar that shows while you share to a dot and a word, such as
  **LIVE**. Point at it to get the full bar with the Stop button. It can't be hidden completely (A180).
- **Going live:** where your broadcast goes can't be changed by accident while you're live or while hosting is starting, and **Stop hosting**
  now also works while it's still starting (A181, A184).
- **Fixes:** the capture bar's Stop button stays on the screen, the free hours shown for an online server are right at every quality, and
  several messages are clearer (A182–A188).

## 0.1.0.32 — testing build (2027-01-02)

- **Online server, easier setup:** **Open my API keys** takes you to the right page on LiveKit's website, and **Paste what I copied** puts the
  address, key and secret in the right boxes for you. The steps also say what to skip, and what to do if you can't see the secret (A177).

## 0.1.0.31 — testing build (2027-01-01)

- **Online server for everyone:** Settings now has an **Online server** card, whether or not you can host from your PC. You go live
  through a free LiveKit account of your own, with step-by-step help: no router or firewall setup, and your friends don't get your
  home IP address. It has a monthly limit, and friends join with invites instead of a room code. Not yet tried with a real LiveKit account (A176).

## 0.1.0.30 — testing build (2027-01-01)

- **Can't host because your provider shares your internet address (CGNAT)?** When hosting stops with that message, a new button,
  **Use an online server instead**, gives step-by-step help to go live through a free LiveKit account of your own. It has a monthly limit, and
  friends join with invites instead of a room code. This is new and not yet tried with a real LiveKit account (A175).
- The "private internet address" message now says that your provider may be the cause, not only a second router (A175).
- **Sound only:** if a broadcast fails or ends with a problem, Share now says why (A175).

## 0.1.0.29 — testing build (2027-01-01)

- **First-person view:** screens you placed stayed hidden if you had been in first person since KittyCast started. They now show
  there too (A172).
- **Corner screen:** with a larger Dalamud interface scale, it could first open partly past the right edge (A173).
- **Media player:** outside the game window, it now stays on the monitor when it grows from small to large (A174).

## 0.1.0.28 — testing build (2027-01-01)

- **Invisible screens in windowed mode:** screens you placed could disappear when the game window didn't start at the top-left
  corner of your desktop, for example in windowed mode or on a second monitor. They now show wherever the window is (A170).
- The capture indicator and the corner screen now first appear on the game window in that case too (A171).

## 0.1.0.27 — testing build (2026-12-31)

- **Your name in rooms:** if you haven't typed a display name, others now see your character's first name instead of
  "KittyCast user". Your surname and world are never sent. To use another name, type it in Settings under **Your name**. To stay
  "KittyCast user", untick **When empty, use my character's first name** there (A166).
- **Remove or ban someone:** while you're live, click a name under **Watching** or **In your room**. **Remove from the room** makes
  them leave, but they can come back. **Ban** also keeps them out of your rooms from then on, until you undo it in Settings
  under **Banned people**. After a ban, KittyCast suggests a new room code, with a button to make one (A167).

## 0.1.0.26 — testing build (2026-12-31)

- **Hosting with a VPN on:** when a VPN is running, **Host from this PC** now shows what to change in its app so you can keep
  it on, with exact steps for Mullvad and NordVPN and general ones for others. Two buttons copy the program paths you need (A161).
- **Finding the router:** KittyCast asks your router several times instead of once, and always through your home connection,
  so one lost question no longer stops hosting (A161).
- **Stuck on "Getting the security certificate" with a VPN on:** KittyCast could wait there for minutes and then fail, even
  though the server was ready. It now notices the server when the VPN has moved it to your home network address (A163).
- **Friends stuck on "Connecting to the server" when the host has a VPN on:** the video server also used the VPN's connection,
  so picture and sound never arrived. It now uses only your home connection (A164).

## 0.1.0.25 — testing build (2026-12-31)

- **Trusted rooms can join by themselves:** a new setting, **Join trusted rooms by themselves**, off by default. When it's on,
  the Join prompt has a "Join this room by itself next time" box, and My rooms has an **Auto-join** button. You then go
  straight in when that room goes live (within about a minute), or when its code is posted in FC, party, linkshell or tell chat.
  It never does this while you share, watch, fight or are in a duty, or for 10 minutes after you leave. If the host makes a new
  code, it asks again (A158).
- **Star your favorite rooms:** with that setting on, each room under My rooms has a star. When a starred room goes live, you
  join it first, and you're moved there even if you're watching a room without a star (A159).
- **When a broadcast ends**, a trusted room that goes live a minute or more later takes over, so you aren't left in an empty room (A160).
- **"Went live" is not announced again** after a short internet hiccup (A160).
- **Watched sound follows your headset:** unplugging it, or picking another output in Windows, no longer silences the
  stream for good. The sound moves to the new device within a few seconds (A141).
- **No hidden guests:** a join you cancelled, or one that failed, can't slip into the room later (A142).
- **The last picture arrives:** when a video is paused or a page finishes loading, you and your viewers see the final
  picture, not the one just before it (A143).
- **Going live again right after stopping** works with Host from this PC. It used to fail with "Not hosting" (A144).
- **Hosting without a home network** says so, instead of blaming the router. PCs that share their connection with Hyper-V can
  host now (A145).
- **Router ports are closed** even if you stop while hosting is still opening them (A146).
- **Sturdier capture helper:** a full disk, a last line from the server, a short server secret or a hanging game can no
  longer end it or hold it up. If the game crashes, the helper ends with it. If your graphics card is reset, KittyCast says so and
  you can carry on by reopening its window (A147–A150, A156).
- **Join prompts hold still:** when a newer invite replaces the one on screen, the buttons wait a second, so you can't join
  the wrong room by accident. An old "screens placed" message no longer hides the next invite (A151, A152).
- **Sound only:** the indicator names the new source when you switch while capturing (A155).
- **Clearer connection message** when a host's server doesn't answer: it used to be cut off in the middle (A157).
- Smaller fixes for Undo, Redo and Restart companion, and for saving the watch volume (A153, A154).

## 0.1.0.24 — testing build (2026-12-31)

- **Your crop stays on:** pressing **Refresh** while the window you share is minimised no longer drops the area you
  picked. Viewers could see the whole window before (A136).
- **Only what you confirmed goes live:** if you switch to another capture while hosting is still starting, it doesn't go
  live by itself any more. KittyCast asks you to press Go live again (A137).
- **Emergency stop catches a capture that is just starting**, too (A138).
- **Paused videos and still windows:** viewers now get a picture when you go live or when they join, and a new crop
  reaches them even if nothing on screen moves (A139).
- **Home IP addresses stay off your screen:** the join prompt, the join box and connection errors no longer show the
  host's address (A140).

## 0.1.0.23 — testing build (2026-12-31)

- **Hosting problems say what to do:** if your router can't be reached from outside, KittyCast now shows the address it
  reports, what to do with one box or two, and which ports hosting uses (TCP 443, TCP 7881 and UDP 7882). The old
  message suggested opening the ports by hand, which didn't help (A135).
- **Routers with several internet connections:** some provider boxes list more than one, and KittyCast only looked at the
  first. It now picks the one people can reach (A135).

## 0.1.0.22 — testing build (2026-12-30)

- **Stop really means stopped:** KittyCast now says "Stopping…" until the capture has actually ended, instead of
  "Stopped" right away. If it gets stuck, KittyCast shuts its capture helper down after 15 seconds (A134).
- **Stop capture** no longer waits for the broadcast to finish leaving its room (A134).
- **Watching a stream while you're live:** fixed a mistake in how the two pictures share the graphics card, which may be
  what froze them for one player. If the picture ever freezes that way again, KittyCast says so in chat and lists what to do: press
  Stop, use the emergency stop (Ctrl+Shift+F12), or turn KittyCast off and on in /xlplugins (A134).

## 0.1.0.21 — testing build (2026-12-30)

- **Setting up hosting no longer gets stuck without a word:** if **Allow through the Windows firewall** doesn't work,
  KittyCast now tells you why, and shows when it's still waiting for Windows (A133).
- That step now runs in a plainer way that security programs are less likely to block (A133).

## 0.1.0.20 — testing build (2026-12-24)

- **Less stutter in Sound only:** on a busy PC, KittyCast could drop bits of the music before sending them. It now
  keeps more sound ready and gets its turn sooner. Listeners hear the music a fraction of a second later (A131).
- **Music players are always in the application list:** Spotify, Apple Music, iTunes, TIDAL, VLC, foobar2000 and other
  common players can now be picked while they're open, even before you press play (A132).
- **Hosting from your PC and your IP address:** KittyCast now tells you plainly that people you give a room code or
  invite can find your home IP address. It says so once before you first host, and under the copy buttons (A130).
- **Your room code in group chat:** if your own code appears in FC, linkshell, party or alliance chat, a small
  notice reminds you once what that means, with a **New room code** button. Nothing is blocked (A130).
- The privacy notes have a table of whose IP address is visible to whom, and how to stay safer (A130).

## 0.1.0.19 — testing build (2026-12-20)

- **New look:** a soft night-purple theme with pink, lavender and mint, rounder corners, bigger buttons
  and three hand-made cats (A115, A117).
- **Three tabs instead of many:** **Home** (watch and join), **Share** (your screen or just your sound)
  and **Decorate** (screens in your house). **Settings** opens from the gear in the title bar or with
  `/kittycast settings` (A115).
- **Corner screen** has its own button on Decorate, with a short explanation, instead of a tick box in Settings (A127).
- **Advanced** in Settings (off by default) shows the technical parts: frame rates, encoder,
  diagnostics, your own server and developer tools (A115).
- **One paste box on Home** takes room codes and invites. **Save for later** keeps a room without
  joining it (A116).
- **Invites you join are saved too**, marked with when they expire, and removed by themselves then. An
  invite KittyCast already remembered moves to My rooms (A116).
- **Your room is at the top** of My rooms while you host, with Copy code and how many are watching (A116).
- One switch in Settings turns all "went live" notifications off (A116).
- **Clearer privacy texts:** the microphone question now says plainly that it is sent to everyone in the room while
  you're live and stays on your PC when you're not, and Settings says your own server's keys are stored
  encrypted. PRIVACY.md now lists everything KittyCast connects to (A119, A120).
- The Sound only questions now say "capture" instead of "record", like the screen ones: KittyCast records and saves
  nothing (A125).
- **More private hosting:** friends who join a room you host from your PC no longer ask Twilio and Google for their
  internet address. If you run your own server, SELF_HOSTING.md says how to turn that off there too (A126).
- **Media player:** a small window with Previous, Play/Pause and Next for the app you share, such as Spotify or YouTube
  in your browser. It opens by itself when you share an app that has media controls. Drag it anywhere, lock it, or shrink
  it to just the buttons. Only you see it. For macros and hotbars: `/kittycast player`, `play`, `pause`, `playpause`,
  `next` and `prev`. Its options are in Settings (A129).
- **Share your browser's sound:** browsers such as Edge, Chrome and Firefox are now always in the application list while
  they're open, so you can play YouTube or anything else to your room. It shares every tab's sound (A128).
- Host from this PC now also works when you go live with sound only (A118).
- **Sound only** (on Share): broadcast sound without a picture, for music and DJ sets. Pick desktop audio (always without FFXIV
  and KittyCast) or one application, optionally your microphone (its own confirmation every time), a
  quality (Standard 96, High 128 or Studio 160 kbps; listeners hear it in mono for now), and go live in your room. Music is sent
  untouched; only the microphone can have background noise reduced (A108, A110, A121).
- Sound only sends each bit of sound twice, which should make brief network losses harder to hear. If your
  upload is tight, turn on **Save upload** in Settings, Advanced: about half the upload per listener (A121).
- Screen-share broadcasts send their sound at up to 96 kbps with silence suppression off, so quiet
  passages and fade-outs come through cleanly, and with a backup copy of each packet, which
  should make brief network losses harder to hear (A114).
- **Talk-over:** while you speak, the music goes down by 6–18 dB and comes back smoothly (A109).
- Listeners see "Listening: <room>" on Home and the corner screen, with the audio rate and
  how much was lost on the way (A108).
- Enter your upload speed under Sound only to see roughly how many listeners it carries (A108).
- One thing at a time: starting a screen capture during audio only (or the other way round) asks
  first and stops the other. Ctrl+Shift+F12, `/kittycast stop` and the Stop buttons end audio only
  too, and the indicator says "Capturing audio" and "ON AIR (audio)" (A110, A111).
- On Linux (Wine/Proton) you can listen but not broadcast, like screen sharing (A112).
- **My rooms** (on Home): rooms you join are saved there (up to 20). Room codes show
  whether the room is live now and how many are watching, with Join, Notify and Forget buttons (A101–A104).
- **Live notifications:** turn on Notify for a room and KittyCast tells you when it goes live, with a
  Watch button. Never during combat or duties, and at most once every 30 minutes per room (A105).
- If a host made a new room code, the join error now offers **Remove this room**.
- Hosts: saved rooms ask your KittyCast whether you're live. Host from this PC handles it by itself; if
  you run your own server, add the `/cinema/status` route (see SELF_HOSTING.md) (A103).
- **Router ports close themselves:** when you host from your PC, the router ports now expire after an
  hour unless KittyCast renews them, so a crash or power cut can't leave them open. Ports left over
  from an earlier session are cleaned up when you start (A93).
- **Your own port forwards are safe:** if your router already sends one of KittyCast's ports to
  another device or program, hosting stops and tells you which, instead of taking it over (A94).
- **Stop works straight away:** stopping while hosting is still starting no longer waits for it to
  finish (A95).
- The server programs are checked again before every start. The first time you host after this
  update, KittyCast downloads and checks them once more by itself ("Updating the server programs
  (one time)…"); no need to press Set up (A96, A106).
- **Right-click invites say "Guest":** no character name is sent unless you turn on "Use the player's
  first name in right-click invites" in Settings (A97).
- Your own server's keys are now stored encrypted for your Windows account (A98). If they can't be
  read on a PC (another account, or a Linux setup that can't decrypt them), Settings says "Keys not
  set on this PC" instead of failing (A107).
- KittyCast's companion now has the same version number as the plugin (A99).
- **Fewer pop-ups from chat:** invite and code prompts wait until combat or a duty is over, each
  person can open at most one every 30 seconds, and you can turn them off for tells or group chats
  in Settings (A100).

## 0.1.0.18 — testing build (2026-12-15)

- **Forget my own server:** a new button in Settings clears an old server address and keys in one
  press. Host from this PC never used them, but now they're easy to remove (A92).
- The "Use local dev-server keys" button is tucked away under Developer tools, since it's only for
  testing KittyCast itself.

## 0.1.0.17 — testing build (2026-12-09)

- **The host is on the guest list:** the "Watching" and "In the room" lists now show the person
  broadcasting first, with a star, and count them. Hosts see themselves as "(host, you)" (A91).
- The Broadcast tab now says how many are watching, to match the list.

## 0.1.0.16 — testing build (2026-12-09)

- **Cinema is now KittyCast.** Only the name changed: your settings, screens and invites carry
  over. The command is now `/kittycast`; `/cinema` still works (A88).
- **Corner screen:** a small picture of the broadcast that stays on your game screen while your
  character travels, so you don't miss anything. Turn it on from the Watch tab, the Screens tab or
  `/kittycast corner`. Drag it to move it, drag an edge to resize it, and lock it so clicks pass
  through to the game (A90).
- **Share your screen setup:** the Screens tab can copy a screen code. Paste it in chat or send it
  to a friend, and they can use the same screens with one click (A89).
- **Steadier broadcasts:** small changes to the shared window's size (like a title bar appearing)
  no longer restart the picture for viewers; the picture gets thin black bars instead. A lasting
  big change still resizes it after two seconds (A87).

## 0.1.0.15 — testing build (2026-12-09)

- **Room codes are harder to disrupt:** joining is now limited per person, so one person sending
  wrong passwords can no longer stop everyone else from joining (A86).
- **Room codes no longer clash with the Clash proxy:** Cinema now answers joins on port 7884
  instead of 7890. Host from this PC needs nothing. If you run your own server and added the room
  code route, change 7890 to 7884 in its Caddyfile (see SELF_HOSTING.md).
- Joining a room code is safer: Cinema sends the room password only to the address in the code
  (never on to another one) and copes with unexpected answers from a server.

## 0.1.0.14 — testing build (2026-12-09)

- **What's new in Cinema:** after each update, a window shows what changed since you last played.
  Type `/cinema changelog` any time to read the notes for every version (A85).
- **Watching on Linux works:** a Linux player joined from a room code and saw the picture with
  sound (A83, A84).

## 0.1.0.13 — testing build (2026-12-09)

- **Watching on Linux (testing):** a Linux viewer joined and heard the sound but saw no picture.
  Some Wine builds hide the usual Wine marker, so Cinema used the Windows way of passing pictures,
  which does not work under DXVK. Cinema now also recognises Wine by its registry key, and if the
  game cannot use the shared picture it switches to shared memory instead of giving up (A84).
- Fixed a freeze of several seconds when that happened: the error log now runs in the background.
- Room codes now work on Linux: a Linux player joined a room from a room code (A83).

## 0.1.0.12 — testing build (2026-12-09)

- **Room codes on Linux (testing):** joining a room hosted with Host from this PC failed under Wine
  with "Could not reach the host's server". Wine's certificate check likely does not match
  certificates issued for an IP address; Cinema now accepts such a certificate when it really is
  valid for that address (any other certificate problem is still refused) (A83).
- **Clearer join errors:** the real reason goes to the log, and a refused secure connection no
  longer says the host "may not be hosting".
- The Watch tab now says room-code viewers appear under their Settings display name.

## 0.1.0.11 — testing build (2026-12-09)

- **Room codes: clearer when they can be joined.** With Host from this PC, the Live tab now says
  "Not joinable yet: go live first" until hosting runs, instead of "Room code works". Before,
  friends got "Could not reach the host's server" with no hint why (A82).
- Room codes verified in game: an FC member joined from a room code under their own name (A81).

## 0.1.0.10 — testing build (2026-12-09)

- **Room codes for watch parties:** one reusable code for the whole group instead of an invite per
  person. On the Live tab, **Make a room code**, then **Copy room code** and post it in FC chat,
  Discord or anywhere. **New room code** makes the old one stop working (people already watching
  stay). The Live tab shows how many joined with it and who joined last (A81).
- **Everyone joins under their own name:** the display name from their Cinema Settings. Each joiner
  gets their own identity, so nobody can push someone else out of the room.
- **Join prompt from chat:** a room code posted in a tell, FC, party, alliance or (cross-world)
  linkshell chat brings up the Join prompt. It can also be pasted on the Watch tab, and a saved
  room code keeps working until the host makes a new one.
- The code holds the room's password, never the server keys, and every pass is watch-only.
  Joining works while the host has Cinema open (and is live, when hosting from their PC).
- **Own server (advanced):** a server set up with the hosting scripts needs one new route in its
  Caddyfile; see SELF_HOSTING.md. Host from this PC sets it up by itself.
- 281 unit tests; probe and hosting probe all pass.

## 0.1.0.9 — testing build (2026-12-09)

- **Host from this PC works on friends' connections too:** checked in game on two home
  connections with different routers; a friend watched at 1920×1044, 29 FPS (A77, A79).
- **Join from an invite prompt:** opens the Watch tab and joins as soon as Cinema's companion is
  ready, also when Cinema was closed (before, the window opened on Home and nothing joined; A78).
- **Stopping a broadcast always stops hosting**, also when it was started with "Test hosting now".
- **Clearer join timeout:** says the server may not be running or the host's video ports
  (TCP 7881, UDP 7882) may be blocked, instead of "The server did not answer".
- **Who is here, bigger and in colour:** names show larger, each in its own colour, on the Live tab,
  the Watch tab and the Home tab. Viewers now see everyone in the room too, not only the host (A80).
- The hosting log now records what the router really forwards for each port, to find routers
  that accept a forward without applying it. Caddy no longer saves a config copy outside
  Cinema's folder.
- 272 unit tests; probe and hosting probe all pass.

## 0.1.0.8 — testing build (2026-12-09)

- **Host from this PC:** friends can now broadcast without running a server. Settings has three
  steps: **Set up hosting** (downloads two free server programs, about 38 MB, and checks them
  against built-in checksums), **Allow through the Windows firewall** (one Windows prompt), and
  **Broadcast through this PC** (A76, A77).
- After that, **Go live** starts the server on your PC, opens three ports on your router (UPnP),
  gets a security certificate for your internet address, then goes live. When the broadcast
  stops, the server stops and the router ports close.
- Invites use your internet address automatically; friends can join while you are live.
- Some connections cannot host: routers without UPnP, a second router in front, or an internet
  provider that shares one address between customers (CGNAT). Cinema says which in plain words.
- Your own server still works: Settings → "Your own server (advanced)".
- **Window capture warning:** when a captured window stops sending pictures for 5 seconds (often a
  covered browser), the Broadcast tab says so and how to fix it (A75; see Troubleshooting).
- 271 unit tests; probe all checks pass (74); hosting checked end to end on a real router,
  including a guest joining by invite. Not yet tried in game.


## 0.1.0.7 — testing build (2026-12-09)

- **Invite from the game:** right-click a player → "Invite to Cinema" copies a ready
  `/tell Name@World <invite>` line; paste it into chat and press Enter. Cinema never sends chat
  itself (A74).
- **Short invites:** about 170 characters instead of 400–600, so they fit in a tell. Older long
  invites still work, but **everyone must update**: older versions cannot read the short ones.
- **Join prompt:** an invite that arrives by tell opens a small window with who sent it, the room
  and the server; nothing happens until you press Join or Ignore.
- **Who is watching:** while live, the Live tab lists viewers by the names they chose (A72).
- **Broadcast tab preview** now works on PCs where it stayed black: it switches to shared memory
  like watching does (A71).
- **Linux (Wine/Proton):** Cinema no longer fails at startup; it runs watch-only there, since screen
  capture does not exist under Wine (A73). Untested on Linux so far.
- 245 unit tests; probe all checks pass (74), including a short invite accepted by a real server.


## 0.1.0.6 — testing build (2026-12-08)

- Watching now works on PCs where the game refuses Cinema's shared picture both ways (black picture,
  "Could not open the capture texture (0x80070057)"): Cinema switches that watch to ordinary shared
  memory, and the game uploads each picture itself (A70). It is logged when this happens. Costs one
  extra copy per picture, only on those PCs.
- Not covered yet: on those PCs the **Broadcast tab preview** stays black.
- 237 unit tests; probe all checks pass.


## 0.1.0.5 — testing build (2026-12-08)

- Fix for a black picture with "Could not open the capture texture (0x80070057)" on some PCs, in the
  preview and when watching (A69): when the game cannot open Cinema's shared picture by name, it now
  takes it straight from the capture companion instead. When that happens, or both ways fail, the
  log says so, with the game's GPU and the graphics files loaded in the game (names and versions only).
- Lip sync can hold the picture up to 1.5 s (was 0.5 s), for viewers on long connections (A68). The
  pictures waiting are capped at 256 MB, so at 1080p it covers about 1 s; use 720p for far viewers.
- 229 unit tests; probe all checks pass.


## 0.1.0.4 — testing build (2026-12-08)

- Lip sync when watching: sound spends longer on its way than the picture (mainly WebRTC's network
  buffer), so voices came after the lips. The viewer now measures both once a second and holds the
  picture back by the difference — gradually, at most half a second (A66). The 5 s `Watch … stats`
  log line shows the sound and picture delays and the hold.
- The viewer's sound buffer is kept between 40 and 80 ms (was 60–120).
- Screens with nothing playing are hidden, instead of standing in the world as black panels. They
  still show while the Screens tab is open, so you can place them (A67).
- 228 unit tests; probe 66/66.


## 0.1.0.3 — testing build (2026-12-08)

- Sound kept up with the picture: audio could wait up to about a second in buffers on the way and
  never catch up (testers heard voices ~1 s after lips). The buffers are now kept short on both ends;
  a viewer whose buffer runs long skips a few hundredths of a second instead of staying behind (A63).
  Broadcaster and viewer log how much audio is waiting, every 5 s.
- The Watch tab warns when your saved invite is for a different room than the one you are live in (A65).
- Viewers far away: broadcast at 720p · 30 FPS. Cinema sends one quality to everyone, so a slow
  connection stutters at 1080p (A64; a lower second layer is planned).
- 222 unit tests; probe 66/66.


## 0.1.0.2 — testing build (2026-12-08)

- Fix: on some PCs Cinema showed only **Start companion**, which failed with "The capture companion
  did not respond in time". The companion stopped at once because Windows would not let it watch the
  game process; it now carries on (it still exits with the game; AUDIT A62).
- Release builds no longer carry the build folder's path or a source-control link in their debug files (AUDIT A58).
- Capture probe: a viewer stays while the broadcaster stops and goes live again in the same room
  (passes; a tester's freeze in that case is still being looked into, AUDIT A61). 66 checks, all pass,
  including watching through an invite over the public `wss://` address.


## 0.1.0.1 — testing build (2026-12-08)

First hosting test in game: going live on your own PC, inviting yourself through the public address
and watching worked end to end (30 FPS, sound), after these fixes.

- **Use this PC's Cinema server** now reads the server's key from its folder every time it goes live
  or makes an invite, instead of copying it into Cinema's settings (where it could go stale; AUDIT A59).
  Settings shows "Keys: this PC's Cinema server" and no key fields.
- When the server refuses a key or an invite (401), the message now says what to do.
- If the server's files can't be read, Settings says which folder was checked and what is in it.
- `Install-CinemaServer.ps1` keeps the server folder's normal profile permissions.
- Diagnostics: while live or watching, the log records message traffic from the companion and when
  the broadcaster and picture arrive (one slow first join was seen and not reproduced; AUDIT A60).
- 222 unit tests. Audit A59–A60.


## 0.1.0.0 — testing build (Phase 4, milestone 3, 2026-12-07)

First build released for testers through a custom Dalamud plugin repository (README → Install).

- **Invites:** on the Broadcast tab, **Invite a viewer** makes a code for one friend (their name,
  valid 6 hours, 1 day or 7 days) and copies it. They press **Paste invite** on the Watch tab and
  **Join**: no server keys needed, and they can only watch. Codes are checked before use (right room,
  watch-only, not expired, encrypted address unless the server is on your own network).
- **Hosting on your own PC** for friends over the internet: scripts in `tools/hosting` set up LiveKit
  with your own keys, a free DuckDNS name and a Let's Encrypt certificate (Caddy), and open the router
  ports only while the server runs (SELF_HOSTING.md). Settings → **Use this PC's Cinema server** fills
  everything in.
- Not yet checked: joining through an invite over the internet, and the two-PC tests (latency, sound
  in step, reconnecting, several viewers). Please report how it goes.
- 218 unit tests. Audit A53–A58.


## Unreleased (Phase 4, milestone 2 — verified in game on one PC, 2026-12-07)

- Broadcasts are encoded on the **graphics card** (Media Foundation hardware H.264: NVENC, AMF or
  Quick Sync) instead of the processor, so the stream no longer competes with the game for CPU. If the
  card's encoder can't be used, Cinema falls back to software by itself. New setting **Encode on the
  graphics card (recommended)**; Diagnostics name the encoder in use.
- Survives a short outage of the server: after reconnecting, a later region change still reaches
  viewers (AUDIT A47).
- Hardware encoder tuned for a small receive buffer (constant bitrate, two-frame rate buffer; A48).
  Screen-to-viewer delay on one PC with the game closed: 58–70 ms median (local server).
- Companion logs more every 5 s: encoder wait and time, WebRTC pacer delay, key frames and requests,
  frame-handling time and the longest gap between received frames; exit timing (A49, open).
- Fix: in some house interiors a world screen with "Hide behind walls and characters" on stayed
  hidden; the depth test now uses the same corrected camera matrix as the camera position (AUDIT A51).
- Fix: fewer lost frames when live and watching: uneven frames are no longer thrown away by the
  broadcaster's rate cap, and the viewer hands the newest frame to the game as soon as it can
  instead of discarding it (AUDIT A52).
- 199 unit tests; capture probe: encoder name, screen-to-viewer latency, software-fallback broadcast
  (60 checks with a server). Audit A47–A52.

## Unreleased (Phase 4, milestone 1 — verified in game on one PC, 2026-12-07)

- **Go live** (Broadcast tab): stream the running capture to a room on your own LiveKit test server,
  after a separate confirmation naming the room, server, picture, sound and microphone. LIVE shown
  in the capture indicator, window header and preview. Ends whenever the capture ends.
- Viewers get the saved region; while you edit the region they keep the previous one.
- **Watch** tab: join a room, see and hear the broadcast, volume/mute. World screens show the watched
  broadcast while you watch.
- **Settings → Streaming server**: server address, test-server keys (one button for a local
  `--dev` server), display name. No default server.
- Companion: GPU crop/scale for streaming, LiveKit (Livekit.Rtc.Dotnet 0.1.9) publishing and
  receiving; protocol v3. Software encoding for now (hardware H.264 is milestone 2).
- Phase 4 audit A37–A44 (docs/AUDIT.md). 190 unit tests; capture probe has a Live section (51 checks).

## Unreleased (Phase 3, verified in game 2026-12-07)

- **Screens** tab (experimental): place virtual screens in the world that show your capture
  preview. Add in front of you from presets (1.5 / 3 / 5 / 9 m), edit position, turn, tilt, roll and
  width with numbers or by dragging, snapping, undo/redo, face me / move to me, hide, delete, opacity.
- Screens are hidden behind walls and characters (game depth) and under game windows; both can be
  switched off, and a red debug view shows what is being hidden.
- Saved per zone, or per world/ward/plot/room in housing. Only you see them.
- Screens stay when the UI is hidden or in group pose; "Forward / Back 5 cm" to pull a screen off a wall.
- Wall-mounted screens no longer flicker hidden while the camera turns (depth allowance on the front face only).
- 149 unit tests. Phase 3 audit (docs/AUDIT.md A25–A36). `/cinema` help text fixed (showed "â€”").

## Unreleased (Phase 2)

- Audio capture in the companion (NAudio 3.3, WASAPI process loopback): the captured window's app,
  one chosen application, or everything except FFXIV and Cinema. Mixed to 48 kHz stereo in 10 ms frames.
- Optional microphone: off by default, its own consent at start and mid-capture, never saved as on,
  off after every stop, "MIC ON" in the capture indicator.
- Volume (0–200 %), mute and peak/RMS meters for source, mic and mix; Diagnostics show the
  capture-side A/V offset, underruns, resyncs and clipping.
- Protocol version 2 (audio messages). 121 unit tests; probe 38 checks.
- Phase 2 audit (docs/AUDIT.md A20–A24).

## 0.1.0.0 — unreleased (Phase 1)

- Phase 0 research, architecture, roadmap and documentation.
- Companion process `Cinema.Capture`: Windows Graphics Capture of monitors and windows, cursor
  toggle, FPS cap, live region crop, auto-stop when the source closes, system-wide emergency stop
  (Ctrl+Shift+F12), exits with the game.
- Plugin: authenticated named-pipe link to the companion, GPU shared-texture preview in the
  Broadcast tab, confirmation before every capture, persistent capture indicator, `/cinema stop`,
  diagnostics panel.
- Drag-to-select capture region on the preview (move/resize handles, exact values), remembered per
  monitor and per application.
- The companion now runs as `Cinema.Capture.exe` (visible by name in Task Manager) on XIVLauncher's runtime.
- MIT licence.
- Phase 1 audit (docs/AUDIT.md): fixed the companion failing to start in game (pipe options), crop
  region falling back to the full source, stale-session stop messages, a droppable StopCapture,
  and several robustness issues. Messages now carry a capture session id.
- Applying or lifting a region now shows at once, even when the captured window isn't changing
  (AUDIT A18); fixed a possible pipe deadlock between plugin and companion (A19).
- 59 unit tests; out-of-game capture probe (20 checks).
