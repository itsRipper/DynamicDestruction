# Changelog

## 2.0.1

- For SPT 5.0.0 and Fika 3.0.
- C4 and TNT can now be put in the quick slots: bind them from your rig or pockets, then press the slot key while facing a wall.
- Raised the prices: sledgehammer 60,000, blowtorch 25,000, TNT 50,000 and C4 90,000 roubles.
- Fixed small stutters while walking near many breakable walls.
- Optimized wall loading: nearby walls are prepared in small steps instead of all at once.
- Optimized memory use: about 75% less temporary data while moving around.
- Optimized explosions and charges: shorter hitches, especially on the first one in a raid.
- Fixed small billboards, road signs, lamps and shelves appearing as rubble under holes, on all maps.

Compared to 2.0.0, measured on Streets without bots:

| | 2.0.0 | 2.0.1 |
|---|---:|---:|
| Walking, 1 % low | 71 FPS | **92 FPS** |
| Walking, frames over 16.7 ms | 60 | **8** |
| Walking, frames over 33 ms | 16 | **0** |
| Grenade blast at a wall, longest frame | 86 ms | **43 ms** |

## 2.0.0

- For SPT 5.0.0 and Fika 3.0. For SPT 4.1, keep using version 1.x.
- Blowtorch cuts are now calculated more precisely: they stay narrow and follow your whole line.
- Broken pieces and rebar no longer float in openings made by several blasts next to each other.
- Charges placed near the edge of a wall section now open the neighbouring section too, instead of leaving a straight cut.
- Charges beside windows and doors no longer leave thin strips of wall or paper-thin edges, and openings under a ceiling break off unevenly.
- Walls between two windows can now be blown open.
- Cabinets and other objects fixed to a wall no longer stay half cut in mid-air, and window trim breaks with the wall.
- Charges placed low on a wall now open it down to the floor in more places.

## 1.1.1

- Fixed walls and doors never breaking in Fika raids hosted by a headless client. Explosions did nothing, and charges could not be placed.
- Fixed doors breaking apart and staying usable for Fika clients when a charge blew them, instead of coming off their hinges.

## 1.1.0

- Fika co-op support: the host's game decides what breaks and every player in the raid sees the same openings, including those made with the sledgehammer, blowtorch and charges.
- Fixed the S-9 Black Sledgehammer and BT-43 Industrial Blowtorch looking like an axe and a knife, including old inventory icons that stayed in the icon cache.
- Placed C4 packs and TP-200 bricks are now used up. Before, they stayed in your inventory and worked again in the next raid.

## 1.0.1

- The log now only shows startup, a short raid summary, warnings and errors. Detailed logging for troubleshooting can be turned on with Diagnostics > DetailedLogging.

## 1.0.0

First release.

- Grenades, grenade launchers, rockets and placed charges open holes in interior walls, floors, fences and doors on every map. Bullets, movement and visibility follow the openings.
- Openings break unevenly along the material, with broken edges, rebar in concrete, falling pieces, dust and rubble.
- Added the S-9 sledgehammer, BT-43 blowtorch and C4 breaching pack, and made the TP-200 TNT brick a breaching charge. Prapor sells them at loyalty level 1.
- Charges can be placed on walls with a key or on closed doors from the interaction menu, and blow doors out of their frames.
- Added destruction sounds for breaking walls, landing debris, charges and the blowtorch.
- Keys, explosion strength, fuse time, debris and sounds are configurable.
