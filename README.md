# terrabot

Monorepo for the Terrabot project.

| Folder | What |
|---|---|
| `mod/TerrabotStateTracker/` | tModLoader mod (C#, .NET 8). Reads live game state and draws a debug HUD. |

## Setup (macOS and Windows)

Linux isn't covered yet: the paths and the link command differ.

### 1. Install the requirements

- [Git](https://git-scm.com/downloads)
- Terraria (Steam)
- tModLoader (Steam, free, listed separately from Terraria)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (install version **8**; a newer SDK alone won't work)
- Optional: the Cheat Sheet mod (in-game Workshop → Download Mods), to spawn the Recenter item

### 2. Let tModLoader create its folders

1. Launch **tModLoader** from Steam.
2. In the main menu click **Workshop → Develop Mods**, then go back and quit the game.

This creates the `ModSources` folder and the `tModLoader.targets` file that the mod needs.

### 3. Clone the repo

```sh
git clone <repo-url>
cd terrabot
```

### 4. Link the mod into tModLoader

tModLoader only builds mods found in its own `ModSources` folder, but the code lives in this repo. A **symlink** (a
shortcut at the file-system level) makes tModLoader see the repo folder as if it were inside `ModSources`. No copying, so
edits you make in the repo show up in the game right away. Run the command for your system from the repo root.

**macOS** (Terminal):

```sh
ln -sfn "$PWD/mod/TerrabotStateTracker" \
  "$HOME/Library/Application Support/Terraria/tModLoader/ModSources/TerrabotStateTracker"
```

Check that it worked. You should see an arrow pointing into your repo:

```sh
ls -l "$HOME/Library/Application Support/Terraria/tModLoader/ModSources"
# TerrabotStateTracker -> /your/path/terrabot/mod/TerrabotStateTracker
```

**Windows** (PowerShell):

Windows only lets you make symlinks if you turn on **Developer Mode** (Settings → System → For developers) or run PowerShell
as administrator. Then:

```powershell
$modSources = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Games\Terraria\tModLoader\ModSources'
New-Item -ItemType SymbolicLink -Path "$modSources\TerrabotStateTracker" -Target "$PWD\mod\TerrabotStateTracker"
```

Check that it worked. The `Target` column should show your repo folder:

```powershell
Get-Item "$modSources\TerrabotStateTracker" | Select-Object LinkType, Target
```

If you move or rename the repo folder later, delete the link (`Remove-Item "$modSources\TerrabotStateTracker"` on Windows, or
`rm` on macOS, without a trailing `/`) and create it again, because the link points at the old path.

### 5. Build and load the mod

1. Launch tModLoader.
2. **Workshop → Develop Mods**.
3. Find **TerrabotStateTracker** and click **Build + Reload**.
4. Create or enter a world. The debug HUD appears at the top left.

(You may see the mod listed twice. That's harmless: both entries are the same code.)

### Controls

| Key | Action |
|---|---|
| F8 | Show / hide the debug HUD |
| F9 | Set the arena center to where you stand |
| P | Start / stop recording a demo |

Rebind them under Settings → Controls. The HUD also has clickable **Record / Stop** and **Extract** buttons, and its title
bar collapses the panel.

### Troubleshooting

| Problem | Fix |
|---|---|
| `TML003: Please close tModLoader` when building from a terminal | Quit tModLoader first, or build from inside the game |
| `NETSDK1127` or a missing .NET error | Install the .NET 8 SDK (step 1) |
| The mod doesn't appear in Develop Mods | Check the link from step 4 and that you launched tModLoader once (step 2) |

Terminal build (optional): `dotnet build mod/TerrabotStateTracker/TerrabotStateTracker.csproj`. Building from inside the game is easier.

## Recording human demos

In game, press **P** (or use the Record / Stop button on the debug HUD) to record at 15 Hz, one row per 4 game ticks.
Click **Extract** to write the buffered rows to `<tModLoader save folder>/TerrariaAI_Demos/demo_<timestamp>.csv`
(macOS: `~/Library/Application Support/Terraria/tModLoader/TerrariaAI_Demos/`,
Windows: `Documents\My Games\Terraria\tModLoader\TerrariaAI_Demos\`).

Each row has 69 columns: `episode_id`, `step`, 58 state floats, 6 action floats, then `boss_hp`, `player_hp`, `done`
(`1` boss defeated, `-1` player died or boss despawned, `0` otherwise). Column names are in the CSV header.
