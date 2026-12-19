# Terrabot State Tracker (mod)

tModLoader mod with a toggleable auto-combat (auto-aim and attack).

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

## Auto-combat

Toggle it ("Auto-combat" button) with the panel at the top-left of the screen (click the header to collapse). Off by default.

While on, steps 1-4 run every 3rd tick (20 Hz; Terraria runs at 60). The last result is re-applied on the ticks in between, because the game resets the mouse every tick.

1. **Candidates:** every active NPC that is a boss part (worm segments, Moon Lord eyes, etc.) or a damaging hostile.
2. **Filter:** drop any candidate that is off screen or has no clear line from the player (blocked by tiles, e.g. a boss underground).
3. **Pick:** the nearest remaining candidate. Moon Lord overrides this: forehead eye if open, then the core if vulnerable, then the nearest hand.
4. **Aim:** move the mouse to the target. For arrow weapons, aim higher to offset arrow drop.
5. **Attack:** hold the held item's use button every tick while a target is valid, so it fires on its own.
6. **No target:** don't move the mouse and block the held item from firing.

## Arenas

The generated benchmark world lists the same five arenas on the panel under these names: Surface, Corruption, Underworld, Jungle, Temple.

Arenas are spawn points you can teleport to, and some can be built for you.

- `/arena build <id>`: build that arena around where you stand (the tile under your feet is its floor, or the start of the bridge for `underworld`), save it, teleport you to its spawn and make that your respawn point and the world spawn. Singleplayer only. Per the spec in `World Specs.md`, with campfires, heart lanterns and torches.
  - `surface` (stand on the surface), `corruption` (underground corruption), `underworld` (runway, builds to the right), `jungle` (underground jungle), `temple` (jungle temple). Case does not matter.
  - Corruption, jungle and temple are built inside a shell, so stand in the matching biome (inside the rock, they carve their own room).
- `/arena save <name>`: just save the spot under your feet (same name replaces it).
- `/arena remove <name>` / `/arena list`.

Each saved arena is a button in the panel. Clicking it teleports you and sets your respawn point. Arenas are saved with the world.

## Benchmark world

One command builds a Small, Classic, Corruption world with the five arenas carved in, checks it, and reloads it:

```
python3 scripts/generate_benchmark_world.py --seed terrabot_v1_seed001
```

It builds the mod and runs a tModLoader server in an isolated workspace (`.benchmark-workspace/`), so your own saves and mods are never touched. Output goes to `worlds/master/`: the `.wld`, `.twld`, `arenas_manifest.json` (arena coordinates), `world_verify.json` (every check, pass or fail) and `artifacts/arena_*.txt` (text maps). The generator in `Benchmark/` only runs when the runner sets `TERRABOT_OUT_DIR`, so normal worlds are not affected.

## Layout

One mod, one folder per feature:

- `AutoCombat/`: `AimTargeting.cs` (target choice), `AutoCombat.cs` (scheduling, mouse, fire control).
- `Arenas/`: `Arena.cs` (saved arena), `ArenaSystem.cs` (list, save data, teleport), `ArenaCommand.cs` (`/arena`), `ArenaBuilder.cs` (runs a recipe and registers the arena), `ArenaCanvas.cs` (drawing helpers).
  - `Recipes/`: one file per arena (`SurfaceArena` A, `CorruptionArena` B, `UnderworldArena` C, `JungleArena` D, `TempleArena` E) plus `ArenaParts.cs` (shared room, platform, torch and healing pieces).
- `Benchmark/`: world generator (`BenchmarkWorld.cs` hooks, `BenchmarkArenas.cs` layout and builds, `BenchmarkVerifier.cs` audit, `ArenaRecord.cs` data, `ArenaAscii.cs` text maps).
- `Enemies/`: `EnemyFilter.cs` (panel toggle that removes hostile non-boss NPCs and stops spawns).
- `UI/`: `ControlPanel.cs` (the panel).
