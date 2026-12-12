# LakeSync 0.1 test build

For the MSCLoader world-sync build, see [LakeSync 0.2](SummerSync/LAKESYNC.md).
The instructions below are for the earlier BepInEx prototype only.

This is a multiplayer experiment, not a shared campaign. Use copies of the
same save on both machines. Do not save a test session over your main game.

## Start a session

1. On the server, run `python3 server.py` with Python 3.10 or newer. It listens
   on loopback by default. For friends, use `python3 server.py --bind 10.0.0.5`
   with your own private LAN or VPN address in place of the example. Allow TCP
   27842 only from trusted peers. No authentication or encryption is built in.
   Do not forward this port to the public internet.
2. On each clean Windows x64 copy of MSC, set up
   [BepInEx 5 x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6).
   For Proton, use `WINEDLLOVERRIDES="winhttp=n,b" %command%` in Steam.
   Put `LakeSync.dll` in `BepInEx/plugins`. Launch once and exit. Check
   `BepInEx/LogOutput.log` for LakeSync. Do not run another multiplayer mod.
3. In `BepInEx/config/local.lakesync.coop.cfg`, set `Host` to the server's
   IPv4 address and `Port` to 27842. Use `127.0.0.1` on the server PC.
4. Load the matching test saves. Wait for physics to settle, then press F8
   on the first PC and check the log for `Connected as`. Repeat on the other PC.
   F8 disconnects. Restart the server before changing saves.
5. Walk apart. Each player should see a colored capsule. Aim at a vehicle or
   loose object and press F7 to request control before using it. Check for
   `local physics: True` in the log. Press F6 after leaving or dropping it.
   Without a manual selection, the mod uses ItemInHand and PlayerCurrentVehicle.
   To uninstall, exit and move LakeSync.dll out of the plugins directory.

## What to verify

Have one player move a loose part, then hand it to the other. Try driving
past a stationary observer. Disconnect the driver and check the vehicle on
the remaining PC. Rejoin and compare its position. Record both logs if
an object jumps, disappears, freezes, or fails to match.

The server sends full snapshots at about 20 Hz. It keeps one writer per
body, rejects stale ownership generations and keeps poses in memory until
shutdown. The first connected client supplies the clock and simulates
unclaimed physics. The next client takes over if it leaves. The server
does not run Unity. A stalled TCP stream can delay snapshots.

The registry covers up to 256 active eligible bodies at connection time.
It prioritizes vehicle roots, skips duplicate names and excludes jointed
loose parts. A registry mismatch rejects the connection. Matching IDs do
not prove matching save contents. Later spawns and assembly changes are
not tracked. Only transforms, velocities and selected clock globals are
sent. Engines, switches, bolts, damage, money, shops, NPCs, jobs, weather
and saves remain local. Ownership cannot prevent both games from triggering
local interactions. Disconnecting releases physics but does not undo changes.

## Build and test

From the source directory beside `mysummercar_Data`, run `bash build.sh`
with the .NET SDK installed. Set `BEPINEX` to the full path of a BepInEx 5
net35 DLL if it is not installed in the game directory. Run
`python3 test/run.py` with .NET 11 to exercise the C# transport on loopback.
The test does not launch the game. This AI-assisted build includes no game files.
