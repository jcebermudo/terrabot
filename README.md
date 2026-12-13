# terrabot

Monorepo for the Terrabot project.

| Folder | What |
|---|---|
| `mod/TerrabotStateTracker/` | tModLoader mod (C#, .NET 8). Reads live game state, draws a debug HUD, records demos, and connects to the AI server. |
| `ml/` | Python side: cleans demos, trains the model, runs the AI server. See `ml/README.md`. |
| `notes/` | Design notes (data columns, boss setup). |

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
| O | Turn the AI agent on / off (needs `ml/server.py` running) |

Rebind them under Settings → Controls. The HUD also has clickable **Record / Stop**, **Extract** and **AI Play / Stop AI** buttons, and its title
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

Each row has 70 columns: `episode_id`, `step`, 59 state floats, 6 action floats, then `boss_hp`, `player_hp`, `done`
(`1` boss defeated, `-1` player died or boss despawned, `0` otherwise). Column names are in the CSV header.

## Letting the AI play

The model runs in Python, but the game runs in C#. They talk over a local network connection (TCP) on your own
computer. Nothing leaves your machine.

### How it works

```
 Terraria (mod)                                  Python (ml/server.py)
 ──────────────                                  ─────────────────────
 every 4 ticks (15 times a second):
   read the game state (59 numbers) ──────────▶  1. normalize the state like in training
                                                 2. encode it into the model's "latent" summary
                                                 3. imagine 128 short action plans with the model
                                                 4. keep the plans that hurt the boss most
                                                    and keep the player safest
   press keys + aim the mouse       ◀──────────  5. send back the first action of the best plan
   hold that action until the next reply
```

- **State:** the same 59 numbers the demo recorder writes to the CSV (player, boss, 8 nearest threats).
- **Action:** 6 numbers: move left/right, jump, dash, attack, and an aim direction. The mod turns them into key presses
  and points the cursor 200 px from the player in the aim direction. Dash is always off, because the demos never dash.
- **Speed:** 15 decisions a second, the same rate the demos were recorded at, so one model step equals one game step.
  A reply takes about 5 ms.
- **The game never waits.** The network call runs in the background. If a reply is late, the player keeps doing the
  last action.
- **No boss, no action.** When no boss is alive, the server tells the player to stand still.
- **Format:** raw bytes, not JSON: 236 bytes in (59 float32), 24 bytes back (6 float32), little-endian.

### Run it

1. Build the mod (Setup step 5) and set up the Python environment (`ml/README.md`).
2. Make sure a trained model exists: `ml/checkpoints/ac_jepa.pt` (run `ml/notebooks/jepa.ipynb`).
3. Start the server and leave the terminal open:
   ```sh
   cd ml
   source .venv/bin/activate        # Windows: .venv\Scripts\Activate.ps1
   python server.py
   ```
   It prints `Listening on 127.0.0.1:5555`.
4. In game, go to the arena, summon the boss, and press **O** (or click **AI Play** on the HUD). Chat shows `AI agent on`.
5. Press **O** again to take control back. Leaving the world also turns it off.

Every 100 steps the server prints how long it took and the last action, so you can see it working.

Every AI run is recorded automatically and saved when the AI stops (O, the button, leaving the world, or a lost
connection) as `TerrariaAI_Demos/ai_<timestamp>.csv`, next to the demos and with the same columns. The `ai_` prefix keeps
these runs out of training, which only reads `demo_*.csv`.

### Troubleshooting

| Problem | Fix |
|---|---|
| `AI agent: can't connect` | Start `python server.py` first, then press O |
| `AI agent: lost connection` | The server stopped or crashed. Check its terminal, restart it, press O again |
| Server error loading the checkpoint | The model in `ml/model.py` must match the notebook that trained it |
| `Address already in use` | An old server is still running. Close that terminal (or press Ctrl+C in it) and start again |

The agent only plays as well as the model. With 20 demos it mostly attacks and drifts right, so treat this as a test
that everything is connected, not as a finished bot.
