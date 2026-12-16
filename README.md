# Crytek mount for s&box

An experimental [s&box](https://sbox.game) mount that reads the files of **your own installed copy** of Crysis Remastered (Steam app 1715130) at runtime, so its models, textures, sounds, weapons and levels can be used inside s&box.

**This repository contains no game content.** It is only code: readers for the game's file formats and a few generic gameplay components. Nothing works unless the game is installed through Steam on the same machine, and nothing from the game is copied out of its install folder.

This is an unofficial fan project. It is not affiliated with, endorsed by or supported by Crytek, Saber Interactive or Facepunch. Crysis is a trademark of Crytek GmbH.

The assembly is named after the studio rather than the game so that it can hold mounts for more than one of its games. Crysis Remastered is the only one so far; its assets live under `mount://crysisremastered/`.

## Status

Work in progress, and rough. It was developed against the `island` level and the eleven hand-held weapons; other levels load through the same code but have not been checked. Expect missing features and wrong-looking things. See [Known gaps](#known-gaps).

## Installing

1. Install Crysis Remastered through Steam.
2. Download the release zip and extract it into `<s&box install>/mounts/`. It is laid out like the mounts that ship with s&box:

   ```
   mounts/Crytek/
     Assets/
     Mounts/
     package.local.crytek.dll
   ```
3. Start s&box. The mount appears in the mount list as *Crysis Remastered*; enable it.

Restart s&box after updating the mount.

### From source

To work on the mount instead, clone this repository into `<s&box install>/mounts/Crytek/` (so that `mounts/Crytek/crytek.sbproj` exists) and remove any `package.local.crytek.dll` from that folder. The editor compiles it on start and again whenever a file changes. Changes to weapons, prefabs or levels are cached by the engine, so those still need a restart.

## What it reads

| From the game's files | Becomes |
| --- | --- |
| `.pak` archives | The mount's file system |
| `.cgf` / `.cga` / `.chr` models, their `_lod` files and `.mtl` materials | Models with collision, levels of detail and materials |
| `.dds` textures (including split textures) | Textures |
| `.fsb` sound banks and `.ogg` music | Sounds |
| Skeletons, `.cal` lists and `.dba` animation databases | Animated first person weapon models |
| Weapon and accessory item scripts | Weapon prefabs: rate of fire, clip size, damage, sounds, magazines, attachments, projectiles |
| Particle libraries | Muzzle flashes, shell casings, impacts, explosions |
| Level `terrain.dat`, terrain colour tiles, mission and entity archetype files | A level prefab: terrain, placed objects, buildings, vegetation |

## Using it

- **Assets**: models, textures and sounds show up in the asset browser under the mount.
- **Weapons**: spawnable prefabs under `weapons/`. Hold secondary attack to aim. `T` raises the weapon to fit attachments; arrow keys choose, `Enter` fits or removes. Each kind of weapon has its own crosshair, drawn by the mount.
- **Pickups**: prefabs under `items/` (ammunition boxes, a medical kit, an energy cell).
- **Levels**: the game's levels are listed as maps wherever s&box lets you choose one (Maps > Mounts > Crysis Remastered). `crysis_level <name>` in the console (host only) swaps the running map for one, for example `crysis_level island`. Level prefabs are also listed under `levels/`.
- **Exo Suit**: an original powered-suit component with its own HUD, written for this mount; it is not a recreation of the game's suit. Nobody wears it by default: it is an item in the weapon list, worn while it is in your inventory. `H` cycles its modes.

Objects the game stores with a broken state fall apart when damaged, structures built from jointed parts lose those parts one at a time, small props can be pushed around, and fuel drums explode.

## Known gaps

- The game's own HUD is not drawn. A reader for its `.gfx` files exists (`Formats/GfxFile.cs`) but nothing renders them yet.
- Levels: no roads, decals, lighting or time of day, AI, vehicles, scripted events or cut scenes. The sky and water are s&box's own. Terrain uses the level's colour map only, without detail layers, so it is blurry up close.
- Materials are approximated with the standard s&box shader; material overrides placed per object in a level are ignored.
- Particle effects are a simplified translation; refraction and anything shader driven is skipped.
- Loading a whole level takes a while (about 50 seconds for `island` on the development machine).
- Multiplayer is largely untested.

## Layout

```
crytek.sbproj        mount project
Code/GameMount.cs    the mount: archives, materials, textures, registration
Code/Loaders.cs      model, texture and sound loaders
Code/Formats/        file format readers
Code/Weapons/        weapon prefabs and behaviour
Code/Effects/        particle library reader and player
Code/Items/          pickups, breakable and loose objects
Code/Levels/         level prefab, console command, sea sound, distance culling
Code/Suit/           the Exo Suit
```

## Licence

The code in this repository is released under the MIT licence; see [LICENSE](LICENSE). That licence covers this code only. The game and all of its content remain the property of their owners, and you need your own copy to use this mount.
