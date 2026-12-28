# Dynamic Destruction

Dynamic Destruction lets explosions, breaching charges, a sledgehammer and a blowtorch cut real openings into interior walls, floors, fences and doors on every map. You can see, shoot and walk through the openings. Prapor sells the new tools at loyalty level 1.

![A wall opened by a grenade launcher on Factory](https://raw.githubusercontent.com/itsRipper/DynamicDestruction/main/media/HoleFactory.png)

## Tools

| Item | Prapor LL1 | Use |
|---|---:|---|
| S-9 Black Sledgehammer | 60,000 RUB | Melee slot. One overhead slam opens plaster, drywall and wood. |
| BT-43 Industrial Blowtorch | 25,000 RUB | Melee slot, quick slot or the blowtorch key. Hold fire close to a surface and trace a cut. |
| TP-200 TNT brick | 50,000 RUB | Quick slot or TNT key while facing a wall, or "Place TNT" in a closed door's menu. |
| C4 breaching pack | 90,000 RUB | Quick slot or C4 key while facing a wall, or "Place C4" in a closed door's menu. Opens a wider breach. |

![C4 breaching pack](https://raw.githubusercontent.com/itsRipper/DynamicDestruction/main/media/C4.png)

Grenades, grenade launchers and rockets open walls too. Charges explode after a short fuse and are used up when placed.

## Features

- Openings break unevenly along the material, with broken edges, rebar in concrete, falling pieces, dust and rubble.
- Plaster, drywall and wood break easily; brick, concrete and metal take more.
- Charges blow doors out of their frames.
- Destruction sounds for breaking walls, landing debris, charges and the blowtorch.
- Exterior walls, roofs, vehicles and furniture stay intact.

## Fika co-op

Dynamic Destruction works in Fika 3.0 co-op raids. The host's game decides what breaks, and every player sees the same openings. Every player needs Dynamic Destruction, in the same version.

## Screenshots

![Openings in a Streets of Tarkov building](https://raw.githubusercontent.com/itsRipper/DynamicDestruction/main/media/StreetsDestruction.png)

![Holes from a grenade launcher](https://raw.githubusercontent.com/itsRipper/DynamicDestruction/main/media/LauncherHoles.png)

![Cutting through a grate with the BT-43 blowtorch](https://raw.githubusercontent.com/itsRipper/DynamicDestruction/main/media/Blowtorch.png)

## Known limitations

- In co-op, other players do not see your sledgehammer and blowtorch animations or a placed charge before it explodes. They see the opening and its effects.
- In co-op, falling debris and doors blown out of their frames are simulated separately for each player.
- In co-op, sledgehammer and blowtorch hits on some props can be lost when the host is far away.
- In co-op raids hosted by a headless client, rockets do not open walls. This is not caused by this mod: the rocket fails with an error on the headless client before it can explode. Grenades, charges and tools work.
- In co-op, the edge of an opening in a metal grate can differ by a few centimetres between players.
- Bots do not walk through openings.
- Large rubble and garbage piles of the map can stay floating over a hole in the floor.
- Enlarging the same opening again and again leaves extra broken edges and rebar.
- Loot on a collapsing floor stays where it was. Structural collapse is experimental and off by default.

## Requirements

- SPT 5.0.0 (Escape from Tarkov 1.3.5.1.48982). For SPT 4.1, use version 1.x of this mod.
- For co-op: Fika 3.0.

## Installation

Close the game and server, then extract `DynamicDestruction-2.0.1-SPT5.0.zip` into the SPT folder containing `EscapeFromTarkov.exe`.

## Configuration

Use the BepInEx configuration manager (F12) or edit `BepInEx/config/itsripper.dynamicdestruction.cfg`.

| Setting | Default | Description |
|---|---|---|
| Keys: PlaceC4, PlaceTNT, Blowtorch | Numpad 9, 8, 7 | Place a charge on the wall in front of you; draw or put away the blowtorch. |
| Destruction: ExplosionStrength | 1 | Size of openings from explosions. |
| Destruction: ChargeFuseSeconds | 3 | Fuse time of placed charges. |
| Destruction: StructuralCollapse | false | Let unsupported walls and floors collapse (experimental). |
| Effects: DestructionSounds, DestructionVolume | true, 1 | Destruction sounds and their volume. |
| Effects: OpeningDetail | true | Rebar and broken edges in openings. |
| Debris: Enabled, MaxPieces | true, 160 | Falling debris and its limit. |
| Diagnostics: DetailedLogging | false | Log every wall change, cut and effect, for troubleshooting. |

## Uninstallation

Sell or discard the S-9, BT-43 and C4 pack from each profile, including insurance returns and mail. Then delete `BepInEx/plugins/DynamicDestruction` and `SPT_Runtime/user/mods/DynamicDestruction`.

## Building

See [Building Dynamic Destruction](docs/BUILDING.md).

## Licence

MIT.
