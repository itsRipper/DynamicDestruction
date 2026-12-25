# Changelog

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
