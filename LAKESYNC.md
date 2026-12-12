# LakeSync 0.2: MSCLoader world sync

Use this build instead of LakeSync 0.1. It is a modified version of Julian's
[SummerSync 0.2.43](https://github.com/ExLizer/SummerSync/tree/e4d2e7c30035a940574f432e9f0e0183f0081a88),
licensed under GPL-3.0. It keeps the SummerSync mod ID, DLL name and settings.
Do not install both clients, another multiplayer mod or an unmodified copy of
SummerSync alongside it. The old BepInEx DLL and TCP server are incompatible.

## Play on a private network

1. Back up your saves. Start with a disposable world. Use the same licensed
   game build and [MSCLoader 1.4.2](https://github.com/piotrulos/MSCModLoader/releases/tag/v1.4.2)
   on every PC. With the game closed, put `SummerSync.dll` in MSCLoader's
   configured `Mods` directory. Start the game from Steam.
2. Run `python3 relay.py --bind 10.0.0.5` on the server, replacing the example
   address with its private IPv4 address. Without `--bind` it listens on
   127.0.0.1 only. Allow UDP 27842 only from your friends' addresses.
3. At the main menu, the host opens the MSCLoader console with F12 and runs
   `ss lake host 10.0.0.5`. Wait for `LakeSync relay connected.` Run
   `ss worlds` to list saves, then `ss worlds host 1` for save number 1,
   substituting your test save's number. Use the same relay address on all
   PCs, including the host. No Steam invitation is needed for relay play.
4. At the main menu each guest runs `ss lake join 10.0.0.5`. Wait for the
   saved world to arrive before selecting ENTER GAME. `ss status` shows the
   connection. F8 shows connection info. `ss leave` disconnects.
5. Only the host saves. Saving or leaving ends the session. Stop the relay
   with Ctrl+C. After a host crash the relay frees the slot after about 90 s.

One relay serves one world with 2-4 players. It forwards packets, not Unity
physics. The host's game runs the world and must stay connected. Use only
with trusted friends on a private LAN or VPN. The relay has no passwords or
encryption. Do not expose it to the internet. The mod shares the host's save
and radio music with guests, plus mod lists, character customizations and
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

Changes on 2026-12-12: added the Python relay, LakeTransport, `ss lake`,
relay connection reporting and a three-peer integration test. Changed the
build marker and lobby status. Disabled upstream update checks and report
uploads for this fork. SummerSync provides the game bindings, world replication,
save handling, game data and existing tests. Changes made with AI assistance.
The archive includes corresponding source under `source` and the GPL license.

To rebuild, use the .NET 10 SDK and Python 3, with MSCLoader installed.
From the source root set `MSC_GAME_PATH` to the game directory, then run:

```sh
dotnet build src/SummerSync.Mod -c Release -p:SummerSyncEdition=Public \
  -p:InformationalVersion=0.2.43+lake0200 -p:IncludeSourceRevisionInInformationalVersion=false
dotnet test tests/SummerSync.Core.Tests
dotnet run --project tools/SummerSync.AsmInspect -- verify-refs \
  --against "$MSC_GAME_PATH/mysummercar_Data/Managed" \
  src/SummerSync.Mod/bin/Release/net35/SummerSync.dll
```

Use a different build suffix for modified versions. No game or loader binaries
are distributed with the mod.
