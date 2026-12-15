# LakeSync 0.6: multiplayer chat

This is a modified version of Julian's
[SummerSync 0.2.43](https://github.com/ExLizer/SummerSync/tree/e4d2e7c30035a940574f432e9f0e0183f0081a88),
licensed under GPL-3.0. It keeps the SummerSync mod ID, DLL name and settings.
Do not install both clients, another multiplayer mod or an unmodified copy of
SummerSync alongside it. The old BepInEx DLL and TCP server are incompatible.

## Lake Radio

Install the radio build of `Mods/SummerSync.dll` on each computer. Both
frequencies use the same playlist. Each car can play a different track.
Turning the radio off silences it without stopping the station clock. You can
turn off custom songs in MSCLoader's SummerSync mod settings to use the
game's original radio instead.

Each computer checks the local `LakeSyncRadio` folder beside `mysummercar.exe`
first, then its `LakeRadio-v1` cache in the mod settings. Missing tracks are
requested individually from a pinned revision of [mscsongs](https://github.com/checkthemailbox/mscsongs) via Steam HTTP.
The DLL checks each track against the embedded SHA-256 manifest. The host
relays track choices and timestamps, not the audio. If the repository is not
available or Steam HTTP fails, use the matching local Ogg files. An older
DLL won't follow the new per-car controls.

For a different music collection, run `python3 tools/radio.py SONG_DIR GAME_DIR`
with FFmpeg and ffprobe installed, then run `python3 tools/radio_manifest.py
GAME_DIR/LakeSyncRadio` before rebuilding. Use a new music commit and matching
URL for new tracks. Everyone needs the same manifest and exact encoded files.

## Pee customization

In MSCLoader's SummerSync mod settings you can adjust pee **length**,
**thickness**, **color**, **RGB rainbow mode**, and **shape** (`Default`,
`Circle`, `Square`, or `Custom image`). Click **Upload custom pee image...**
to pick any PNG or JPG from your computer; SummerSync automatically resizes it
to `64x64`, switches to `Custom image`, saves it, and syncs all pee settings
and custom images to everyone in the session. On Linux / Proton / GE-Proton,
the picker defaults to your Linux home/Pictures folder and pasted Linux paths
(`/home/...` or `~/...`) work automatically.

## Multiplayer chat

Press **T** after hosting or joining a session. Type a line, press **Enter** to
send it and **Esc** to close the box. Messages are plain text, up to 200
characters, with a small rate limit. Players joining and leaving also appear in
the chat history. `/report` still opens the bug-report window instead of sending.

While the box is open the game does not receive keyboard input. **T** normally
shows the game's clock, so during a connected multiplayer session LakeSync keeps
that opening press away from the game. Outside a session the clock still works.
The key can be changed in MSCLoader's keybind settings; rebinding chat away from
T restores T for the clock. LakeSync 0.2-0.5 used **Y** by default. On the first
0.6 launch, a saved binding still at the old **Y** default is migrated to **T**.
Other customized bindings are left alone; if Y is chosen again later, it is not
migrated a second time.

The chat wire format is unchanged, so chat works across compatible LakeSync
0.2-0.6 builds. Older builds may still use their original chat key.

## Change your multiplayer name

Press **'** (apostrophe) in the main menu or while playing. Enter a name and
press **Enter** to save or **Esc** to cancel. Use up to 24 letters, digits,
spaces or `. _ - '`, within 64 UTF-8 bytes. The mod stores `display-name.txt`
in its settings directory. This does not change your Steam profile or licence.

With a 0.4 or later host, names update in the lobby, new chat messages and 0.4+
overhead labels. LakeSync 0.2 and 0.3 clients receive the roster update but
may keep the previous overhead label until a rejoin. On a 0.2 or 0.3 host,
choose your name before joining or reconnect after saving. The 0.1 prototype
uses a different protocol. Game builds still have to match.

## Direct play

1. Back up your saves. Start with a disposable world. Use the same licensed
   game build and [MSCLoader 1.4.2](https://github.com/piotrulos/MSCModLoader/releases/tag/v1.4.2)
   on every PC. With the game closed, put `SummerSync.dll` in MSCLoader's
   configured `Mods` directory. On Proton, set the Steam launch options to
   `WINEDLLOVERRIDES="winhttp=n,b" %command%` so the loader can start.
   Start the game from Steam.
2. Host: select **Servers** in the main menu, choose a UDP port (default
   `27842`), then **Host on this port**. Pick a save and confirm. The host
   field is for joining only. The original **Host** button uses Steam.
3. Give your friends the IPv4 address or domain name they can reach you on,
   plus the UDP port. A domain can be a public name, dynamic-DNS name or LAN
   host name. Restrict incoming UDP to trusted friends. Direct hosting listens
   on all IPv4 interfaces and has no password or encryption. Prefer a LAN or
   private VPN. Do not publish the address or use an unrestricted public port.
4. Guests: open **Servers**, paste `host:port` (for example
   `play.example.com:27842` or `192.168.1.20:27842`) or fill in both fields, then
   select **Join**. Wait for the host's save to arrive before selecting
   **Enter Game**. **Esc** cancels a pending lookup or connection.
5. **Save** bookmarks an address. Successful connections also move to the
   top. The five most recent entries are kept as host names, not resolved IPs,
   in `servers.txt` in the mod's settings directory, so dynamic DNS is looked
   up again on every join. **Forget** removes an entry. No public directory
   or automatic discovery is involved.

Only the joining guest needs 0.5 or later for domain lookup; it resolves the first
IPv4 address returned by DNS and then uses the same UDP protocol as before.
IPv6-only hosts are not supported. From the console, use
`ss udpjoin play.example.com 27842` or `ss udpjoin play.example.com:27842`.
The console defaults to 27016 if you omit the port. Use the host's actual port.

Direct play needs no Python process. The host runs the game simulation.
Only the host saves. Closing the host game ends the session.

## Optional relay (instead of direct play)

1. Run `python3 relay.py --bind 10.0.0.5` on the server, replacing the example
   address with its private IPv4 address. Without `--bind` it listens on
   127.0.0.1 only. Allow UDP 27842 only from your friends' addresses.
2. At the main menu, the host opens the MSCLoader console with F12 and runs
   `ss lake host 10.0.0.5`. Wait for `LakeSync relay connected.` Run
   `ss worlds` to list saves, then `ss worlds host 1` for save number 1,
   substituting your test save's number. Use the same relay address on all
   PCs, including the host. No Steam invitation is needed for relay play.
3. At the main menu each guest runs `ss lake join 10.0.0.5`. Wait for the
   saved world to arrive before selecting ENTER GAME. `ss status` shows the
   connection. F8 shows connection info. `ss leave` disconnects.
4. Only the host saves. Saving or leaving ends the session. Stop the relay
   with Ctrl+C. After a host crash the relay frees the slot after about 90 s.

One relay serves one world with 2-4 players. It forwards packets, not Unity
physics. The host's game runs the world and must stay connected. Use only
with trusted friends on a private LAN or VPN. The relay has no passwords or
encryption. Do not expose it to the internet. The mod shares the host's save
and radio selections with guests, plus mod lists, character customizations and
some log messages between players. Logs can include Steam IDs and file paths.

## What to check in the game

- Install the left door. Turn two different bolts on different PCs, then
  compare `ss satsuma DatabaseBody/Door_Left` on both. Remove and reinstall.
- Have one player take a product at Teimo's and another pay. Compare stock,
  register total and cash. Deliver firewood or pump a well and check the job
  and payout on both PCs. Simultaneous spending can overdraw the wallet.
- Compare traffic, pedestrians and the bus from the same location. Check
  cloud positions, not just rain: players can be under different clouds.
- Rejoin after changes and compare again. Check `SummerSync.log` under
  `Mods/Config/Mod Settings/SummerSync` for missing PlayMaker states.

The source includes 244 assembly entries, 385 bolt slots and 25 job/progression
definitions. These counts describe the data, not a guarantee that all hooks
match a particular game release. The three-peer test uses real UDP sockets
and the replication code, with simulated player actions rather than Unity.
The in-game checklist has not been run. Not all NPC behavior is covered.

## Source and changes

Changes on 2026-12-12: made T the default multiplayer-chat key with saved-keybind
migration and clock-key input suppression, added chat status hints, added
domain-name resolution for direct joining,
asynchronous DNS lookups, domain bookmarks and console parsing, the
multiplayer name editor and roster updates, the direct UDP server browser,
saved addresses, connection validation, socket tests, the Python relay,
LakeTransport, `ss lake`,
relay connection reporting and a three-peer integration test. Changed the
build marker and lobby status. Disabled upstream update checks and report
uploads for this fork. SummerSync provides the game bindings, world replication,
save handling, game data and existing tests. Changes made with AI assistance.
The archive includes corresponding source under `source` and the GPL license.

To rebuild, use the .NET 10 SDK and Python 3, with MSCLoader installed.
From the source root set `MSC_GAME_PATH` to the game directory, then run:

```sh
dotnet build src/SummerSync.Mod -c Release -p:SummerSyncEdition=Public \
  -p:InformationalVersion=0.2.43+lake0600 -p:IncludeSourceRevisionInInformationalVersion=false
dotnet test tests/SummerSync.Core.Tests
dotnet run --project tools/SummerSync.AsmInspect -- verify-refs \
  --against "$MSC_GAME_PATH/mysummercar_Data/Managed" \
  src/SummerSync.Mod/bin/Release/net35/SummerSync.dll
```

Use a different build suffix for modified versions. No game or loader binaries
are distributed with the mod.
