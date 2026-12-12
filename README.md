# terrabot

Monorepo for the Terrabot project.

| Folder | What |
|---|---|
| `mod/TerrabotStateTracker/` | tModLoader mod (C#, .NET 8). Reads live game state and draws a debug HUD. |

## Mod setup (macOS)

tModLoader only builds mods found in its `ModSources` folder, so link the mod there:

```sh
ln -sfn "$PWD/mod/TerrabotStateTracker" \
  "$HOME/Library/Application Support/Terraria/tModLoader/ModSources/TerrabotStateTracker"
```

Then in tModLoader: Workshop → Develop Mods → Build + Reload.
Command-line build needs the .NET 8 SDK: `dotnet build mod/TerrabotStateTracker/TerrabotStateTracker.csproj` (close tModLoader first).

## Recording human demos

In game, press **P** (or use the Record / Stop button on the debug HUD) to record at 15 Hz, one row per 4 game ticks.
Click **Extract** to write the buffered rows to `<tModLoader save folder>/TerrariaAI_Demos/demo_<timestamp>.csv`
(on macOS: `~/Library/Application Support/Terraria/tModLoader/TerrariaAI_Demos/`).

Each row has 69 columns: `episode_id`, `step`, 58 state floats, 6 action floats, then `boss_hp`, `player_hp`, `done`
(`1` boss defeated, `-1` player died or boss despawned, `0` otherwise). Column names are in the CSV header.
