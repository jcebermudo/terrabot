# Terrabot State Tracker (mod)

A tModLoader mod for the Terrabot project. It does four things:

| Feature | What it does | Where |
|---|---|---|
| **Auto-combat** | Locks the cursor on the nearest valid target and attacks it | `AutoCombat/` |
| **Enemy filter** | Optional switch that removes hostile NPCs and stops spawns (not during boss fights) | `Enemies/` |
| **Arenas** | Saved spawn points with teleport buttons, plus `/arena build` to build the five boss arenas | `Arenas/` |
| **Benchmark world** | Generates a full test world with the arenas carved in, headlessly, and audits it | `Benchmark/` |

The panel at the top-left of the screen (`UI/`) is the control surface for the first three.

## Setup

1. Install tModLoader (Steam) and launch it once.
2. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
3. Link this folder into ModSources. Keep the link name `TerrabotStateTracker`.

   **macOS** (from `mod/`):
   ```sh
   ln -sfn "$(pwd)" ~/Library/Application\ Support/Terraria/tModLoader/ModSources/TerrabotStateTracker
   ```

   **Windows** (cmd, from `mod\`):
   ```bat
   mklink /J "%USERPROFILE%\Documents\My Games\Terraria\tModLoader\ModSources\TerrabotStateTracker" "%cd%"
   ```
   If Documents is redirected (e.g. OneDrive), use that path.

4. In tModLoader: **Workshop → Develop Mods → Build + Reload**.

Bump `version` in `build.txt` when you change code. The Mods menu shows it, which is the quickest way to tell whether the game loaded your latest build.

## How the code is organized

Everything is plain tModLoader. Four base classes carry the whole mod:

| tModLoader type | Used for | Classes |
|---|---|---|
| `ModPlayer` | Per-tick hooks on the local player | `AutoCombatPlayer` |
| `ModSystem` | World-level hooks (draw UI, save data, world generation) | `ControlPanel`, `ArenaSystem`, `BenchmarkWorld` |
| `ModCommand` | Chat commands | `ArenaCommand` |
| `GlobalNPC` | Change how every NPC behaves | `EnemyFilter` |

```
mod/
├── TerrabotStateTracker.cs     empty Mod class (tModLoader needs one)
├── AutoCombat/
│   ├── AutoCombatPlayer.cs     the SetControls hook: calls AutoCombat.Tick each tick
│   ├── AutoCombat.cs           the loop: look → aim lock → attack decision
│   └── TargetPicker.cs         chooses the target; knows what counts as a boss part
├── Enemies/
│   └── EnemyFilter.cs          GlobalNPC: blocks spawns, removes hostiles
├── Arenas/
│   ├── Arena.cs                a saved arena: name + floor tile
│   ├── ArenaSystem.cs          the list, per-world save data, teleport
│   ├── ArenaCommand.cs         /arena build | save | remove | list
│   ├── ArenaBuilder.cs         picks a recipe, runs it, registers the arena
│   ├── ArenaCanvas.cs          drawing helpers (fill, clear, walls, liquid, torches, furniture)
│   └── Recipes/                one file per arena + ArenaParts.cs (shared room, platforms, torches)
├── Benchmark/
│   ├── BenchmarkWorld.cs       world-gen hooks, outputs, save data, reload check
│   ├── BenchmarkArenas.cs      where each arena goes and how it is built
│   ├── BenchmarkVerifier.cs    the audit (115 pass/fail checks)
│   ├── ArenaRecord.cs          everything known about one built arena
│   └── ArenaAscii.cs           text map of an arena
└── UI/
    └── ControlPanel.cs         the collapsible panel
```

## Auto-combat

Toggle it with the **Auto-combat** button. Off by default. The panel also shows a `Target:` line: the target's name, `no target`, or `<name> (hold a weapon)`.

`AutoCombatPlayer.SetControls` runs on the local player every tick, after the game has read the mouse and before it uses the held item. That is the right moment to change what the player "pressed". `AutoCombat.Tick` then does three things:

1. **Look** (every 3rd tick, 20 Hz; Terraria runs at 60). `TargetPicker.Pick` chooses a target:
   - Candidates are active NPCs that are boss parts (worm segments, Moon Lord eyes and so on) or hostiles that can damage the player.
   - Drop any that are off screen or have no clear line from the player (so bosses underground are ignored).
   - Take the nearest. Moon Lord overrides this: forehead eye if open, then the core if vulnerable, then the nearest hand.
2. **Aim lock** (every tick). Put the cursor on the target. The game resets the cursor each tick, so this cannot be skipped. For arrow weapons the point is raised to offset arrow drop.
3. **Attack decision** (every tick). Attack only if the cursor is locked on a target **and** the held item is a weapon (damage above 0, not a pickaxe, axe, hammer or placeable block).
   - Weapons with auto-reuse, and channeled ones (Last Prism), are held down.
   - Other weapons are pressed every other tick, because the game only starts a use on a fresh press.
   - With no target, the use button is released so the held item cannot fire.

Gotcha: while the real mouse is over a UI panel, the game sets `delayUseItem` every tick, and that blocks item use until the button is released. A held button never releases, so `AutoCombat.Hold` clears `mouseInterface` and `delayUseItem` whenever it presses.

Melee only connects if the target is within reach. Auto-combat aims and swings. It does not move the character.

## Enemy filter

The **Enemies** button. While it reads `OFF`:

- `EditSpawnPool` clears the spawn pool, so nothing spawns naturally.
- `PreAI` removes hostile NPCs that already exist.
- **During a boss fight nothing is removed.** The check is "is any boss or boss part alive" (`TargetPicker.IsBossPart`), looked up once per tick. This keeps the boss, all its parts and its minions.
- Town NPCs, critters and target dummies are never touched.

Singleplayer only: the switch is not synced to a server.

## Arenas

An arena is a name plus the tile you stand on. `ArenaSystem.Arenas` holds the list, saves it with the world (`SaveWorldData` / `LoadWorldData`), and clears it between worlds (`ClearWorld`). Each arena is a teleport button on the panel. Teleporting also sets your respawn point.

Chat commands (`ArenaCommand`):

- `/arena build <name>`: build that arena around where you stand, save it, teleport you in, and make it your respawn and the world spawn. Singleplayer only. Names: `surface`, `corruption`, `underworld`, `jungle`, `temple` (case does not matter).
- `/arena save <name>`: save the spot under your feet (same name replaces it).
- `/arena remove <name>` and `/arena list`.

How a build works:

1. `ArenaBuilder` takes the tile under your feet as the origin and looks up the recipe in `Recipes/`.
2. The recipe draws on an `ArenaCanvas`, which uses coordinates relative to that origin: `dx` is columns right, `up` is rows above the floor row (`0` is the floor row, `1` is the first air row, negative is below). A rectangle's `(dx, up)` is its bottom-left corner and it grows right and up.
3. `canvas.Finish()` lets Terraria fix tile frames, then the arena is registered and you are teleported.

| Arena | What it is | Built around |
|---|---|---|
| `surface` | 400-wide open arena, 4 platforms | the spot you stand on |
| `corruption` | 140×50 room in an Ebonstone shell, 4 platforms | inside rock |
| `underworld` | 1,500-tile ash bridge over lava, builds to the right | the bridge start |
| `jungle` | 120×100 room, mud shell with jungle grass, 3 platforms | inside rock |
| `temple` | 60×40 Lihzahrd room with an altar, 2 platforms | inside rock |

Sizes come from `World Specs.md`. The in-game builder uses thin shells (8 or 4 tiles). The benchmark world uses thick ones, so biome counts hold.

## Benchmark world

One command builds a Small, Corruption world with the five arenas carved in, checks it, and reloads it:

```sh
python3 scripts/generate_benchmark_world.py --seed terrabot_v1_seed001
```

Options: `--world-name` (defaults to the seed), `--difficulty` (`0` Classic default, `3` Journey), `--out-dir` (default `worlds/master`), `--workspace`, `--port`, `--timeout`.

What the script does, all headless:

1. Copies the mod into an isolated workspace (`.benchmark-workspace/`) and builds it there. Your own saves and mods are never touched.
2. **Boot 1:** runs a tModLoader server with `autocreate`. The mod forces Corruption (`PreWorldGen`), then after every vanilla pass carves the arenas and audits them (`PostWorldGen`).
3. Checks that `.wld`, `.twld` and `world_verify.json` exist and passed.
4. **Boot 2:** loads the saved world and re-runs the full audit on it (during the exit save), so what is delivered is known to survive a save and load.
5. Copies the original generated world and the results to `--out-dir`.

The generator only runs when the script sets `TERRABOT_OUT_DIR`, so normal worlds you create with the mod enabled are left alone.

Output in `--out-dir`:

- `<name>.wld` and `<name>.twld`: the world and the mod's data in it.
- `arenas_manifest.json`: arena coordinates for other tools (`arena_id` is the letter A–E).
- `world_verify.json`: every check with pass or fail and a detail line. Read this first if the run fails.
- `artifacts/arena_*.txt`: text maps of each arena.

Layout and key numbers (x grows right, y grows **down**):

| Arena | Letter | Where | Spawn |
|---|---|---|---|
| Surface | A | centered, on the natural surface | center, on the floor |
| Corruption | B | Cavern layer, x = 900 | center, on the floor |
| Underworld | C | Underworld, x = 2400–3899 | 30 tiles from the right end |
| Jungle | D | Cavern layer, x = 2100 | center of the lowest platform |
| Temple | E | Cavern layer, x = 3300 | 10 tiles from the left wall |

A spawn tile is the bottom-left tile of the player's 2×3 hitbox. The floor is one row below.

Generated arenas are also added to the panel's teleport list (names: Surface, Corruption, Underworld, Jungle, Temple).

## Things to know

- **Tile coordinates:** x grows right, y grows down. "Up" in `ArenaCanvas` means a smaller y.
- **Placing a tile clears the wall behind it** (`ResetToType`). Draw walls last.
- **The game resets the mouse every tick**, which is why aim lock re-applies every tick.
- **Panel clicks use the real mouse** (`PlayerInput.MouseX/Y`), because auto-combat overwrites `Main.mouseX/Y`.
- **Crash on Build + Reload (Apple Silicon):** tModLoader can crash while unloading the old mod. The fix is `"System.GC.Concurrent": false` in `tModLoader.runtimeconfig.json` in the tModLoader folder. A tModLoader update can overwrite it.
- **Localization:** `Localization/` is generated by tModLoader. Keep it as is.
