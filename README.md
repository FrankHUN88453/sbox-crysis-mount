# Crytek mount for s&box

An experimental [s&box](https://sbox.game) mount that reads the files of **your own installed copy** of Crysis Remastered (Steam app 1715130) at runtime, so its models, textures, sounds, weapons and levels can be used inside s&box.

**This repository contains no game content.** It is only code: readers for the game's file formats and a few generic gameplay components. Nothing works unless the game is installed through Steam on the same machine, and nothing from the game is copied out of its install folder.

This is an unofficial fan project. It is not affiliated with, endorsed by or supported by Crytek, Saber Interactive or Facepunch. Crysis is a trademark of Crytek GmbH.

The assembly is named after the studio rather than the game so that it can hold mounts for more than one of its games. Crysis Remastered is the only one so far; its assets live under `mount://crysisremastered/`.

## Supported games

What the Crytek mount supports so far:

| Game | Steam app | Status | What works |
| --- | --- | --- | --- |
| Crysis Remastered (Crysis 1) | 1715130 | **Supported** (work in progress) | Models, textures, sounds and music; the eleven hand-held weapons with their accessories and scopes; soldiers and animals; vehicles; props; the nanosuit with its HUD, mode ring and effects; all eleven single-player levels as maps, with their own pictures in the map picker, weather particles and colour filters |
| Crysis Warhead | 17330 | Not supported yet | Planned |
| Crysis 2 Remastered | 2096600 | Not supported yet | Planned |
| Crysis 3 Remastered | 2096610 | Not supported yet | Planned |

Only games installed through Steam on the same machine can be read.

## Feedback and bug reports

Found a bug or something that looks wrong? Please report it on the [GitHub issues page](https://github.com/FrankHUN88453/sbox-crysis-mount/issues). Say which game and level it happened in, what you did, and add a screenshot if you can.

## Status

Work in progress, and rough. It was developed against the `island` level, the eleven hand-held weapons, the game's soldiers and animals, its vehicles and its props; other levels load through the same code but have not been checked. Expect missing features and wrong-looking things. See [Known gaps](#known-gaps).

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
| `.cdf` character definitions, entity archetypes and equipment packs | Soldiers and animals to spawn, on the engine's own NPC behaviour |
| Vehicle scripts and their animations | Cars, tracked vehicles, boats and aircraft on the mount's own driving and damage, with their seats, turrets, cameras and HUDs |
| `MaterialEffects.xml` and the effect libraries | Bullet impacts per surface: particles, holes and sounds |
| Prop archetypes (`libs/entityarchetypes/props.xml`) | Spawnable barrels, crates and tanks that break, explode or leak as in the game |
| `.gfx` HUD movies, `libs/ui/*.xml` and the English text table | The game's own HUD screens, played as they are: the suit readout and menu, the accessory screen, scopes and crosshairs |
| Material effect flow graphs and the game's `.cfg` settings | The suit's mode-change picture effects, recharge and healing timings |
| Level time of day (Levels, photo filter, saturation, contrast, brightness, selective colour) | The level's own colour grading over the view |
| Light entities with beam materials | Volumetric light shafts from the lamps |
| `Levels/<name>/<Name>_preview.dds` | The level's picture in the map picker |

## Using it

- **Assets**: models, textures and sounds show up in the asset browser under the mount.
- **Weapons**: spawnable prefabs under `weapons/`. Hold secondary attack to aim. `T` raises the weapon and opens the game's own accessory screen; click an accessory to fit or remove it.
- **Pickups**: prefabs under `items/` (ammunition boxes, a medical kit, an energy cell).
- **Levels**: the game's levels are listed as maps wherever s&box lets you choose one (Maps > Mounts > Crysis Remastered). Each one shows the game's own preview picture of it. `crysis_level <name>` in the console (host only) swaps the running map for one, for example `crysis_level island`. Level prefabs are also listed under `levels/`.
- **Characters**: soldiers and animals under their own group in the spawn list. Nobody is placed in advance.
- **Vehicles**: prefabs under `vehicles/`. Use to get in; the free seat nearest you is taken.
- **Props**: prefabs under `props/`: barrels, crates and tanks with the game's own behaviour (explosive barrels burn and blow up, oil drums leak and leave a pool).
- **Suit**: an item in the weapon list (or `exosuit` in the console), worn while it is in your inventory. Its readout, its mode ring (hold the middle mouse button, point at a mode, let go; not while the tool gun is out), the mode-change readout, the picture effects and the spoken lines are all played from the game's own files. `H` also cycles the modes. Energy and healing follow the game's own settings; how much faster or stronger each mode makes you is the mount's own, since the game keeps that in its program rather than its files.

Objects the game stores with a broken state fall apart when damaged, structures built from jointed parts lose those parts one at a time, small props can be pushed around, and fuel drums explode.

## Known gaps

- Only some of the game's HUD screens are played (suit, accessory screen, scopes, crosshairs). The suit's misted-screen effect on cloaking has no counterpart and is left out; its colour washes are approximated by a tint over the view.
- Levels: no roads, scripted events or cut scenes; characters and vehicles are not placed from the level (on purpose: it is a sandbox). Lightning, distant rain and screen rain drops that the game starts from its scripts are not played. The sky is s&box's own; the sea is s&box's water coloured with the level's own ocean settings. Terrain uses the level's colour map only, without detail layers, so it is blurry up close.
- Materials are approximated with the mount's own shader and the standard ones; material overrides placed per object in a level are ignored.
- After the editor hot-reloads the mount's code, the first-person weapon can draw as a red checker; restarting the editor fixes it.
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
Code/Levels/         level prefab, console command, sea sound, distance culling, reflections
Code/Characters/     characters, soldiers and animals
Code/Vehicles/       wheeled vehicles: driving, seats, damage, sounds
Code/Hud/            player for the game's .gfx HUD movies
Code/Suit/           the suit: rules, readout, mode ring, effects, sounds
```

## Licence

The code in this repository is released under the MIT licence; see [LICENSE](LICENSE). That licence covers this code only. The game and all of its content remain the property of their owners, and you need your own copy to use this mount.
