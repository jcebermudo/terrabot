# terrabot

An AI that learns to fight Terraria bosses (starting with the Eye of Cthulhu) by watching you play.

1. **You play.** A tModLoader mod records the fight 15 times a second: where you, the boss and its attacks are, and what you pressed.
2. **It learns.** Python turns those recordings into a dataset and trains a small model that copies your play and predicts what happens next.
3. **It plays.** The mod sends the live game state to the model, and the model sends back which keys to press and where to aim.

```
┌──────────── Terraria + mod (C#) ────────────┐           ┌────────────── Python (ml/) ──────────────┐
│ reads the game state (59 numbers)            │           │                                          │
│ records your fights ──────────── demo_*.csv ─┼──────────▶│ clean the data  → train the model        │
│                                              │           │                                          │
│ AI Play: sends the state 15x a second ───────┼── TCP ───▶│ server.py picks an action                │
│          presses keys + aims ◀───────────────┼───────────┤                                          │
│          logs the AI's run ─────── ai_*.csv  │           │                                          │
└──────────────────────────────────────────────┘           └──────────────────────────────────────────┘
```

| Folder | What's in it |
|---|---|
| `mod/TerrabotStateTracker/` | The tModLoader mod (C#, .NET 8): game-state reader, debug HUD, loadouts, recorder, AI client |
| `ml/` | The Python side: data cleaning, training, and the AI server. See [`ml/README.md`](ml/README.md) |
| `notes/` | [How the model works](notes/ARCHITECTURE.md), [the new design](notes/ARCHITECTURE_V2.md), [the action plan](notes/PLAN.md), [the long-term roadmap](notes/ROADMAP.md), [what each data column means](notes/DATA.md) and [the Eye of Cthulhu setup](notes/EOC_SETUP.md) |

## The full loop at a glance

| Step | Where | What you do |
|---|---|---|
| 1. Set up | once | Install, link and build the mod ([Setup](#setup-macos-and-windows)), then the Python environment ([`ml/README.md`](ml/README.md#1-set-up-python)) |
| 2. Record | in game | Fight the boss with recording on, click **Extract** after each fight ([Recording](#recording-your-fights)) |
| 3. Train | Python | Copy the CSVs into `ml/data/raw/`, run `python clean.py` then `python train.py` ([`ml/README.md`](ml/README.md#3-train)) |
| 4. Play | both | Start `python server.py`, click **AI Play** in game ([Letting the AI play](#letting-the-ai-play)) |
| 5. Review | Python | Copy the AI's `ai_*.csv` runs into `ml/data/raw/` and compare them with your demos |

## Setup (macOS and Windows)

Linux isn't covered yet: the paths and the link command differ.

### 1. Install the requirements

- [Git](https://git-scm.com/downloads)
- Terraria (Steam)
- tModLoader (Steam, free, listed separately from Terraria)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Install version **8**: a newer SDK alone won't work.
- [Python 3.10+](https://www.python.org/downloads/), for training and the AI server
- Optional: the Cheat Sheet mod (in game: Workshop → Download Mods), to spawn items like the Recenter item

### 2. Let tModLoader create its folders

1. Launch **tModLoader** from Steam.
2. In the main menu click **Workshop → Develop Mods**, then go back and quit the game.

This creates the `ModSources` folder and the `tModLoader.targets` file that the mod needs.

### 3. Clone the repo

```sh
git clone https://github.com/jcebermudo/terrabot.git
cd terrabot
```

### 4. Link the mod into tModLoader

tModLoader only builds mods inside its own `ModSources` folder, but the code lives in this repo. A **symlink** (a shortcut at the file-system level) makes tModLoader see the repo folder as if it were inside `ModSources`. Nothing is copied, so your edits show up in the game right away. Run the command for your system from the repo root.

**macOS** (Terminal):

```sh
ln -sfn "$PWD/mod/TerrabotStateTracker" \
  "$HOME/Library/Application Support/Terraria/tModLoader/ModSources/TerrabotStateTracker"
```

Check it. You should see an arrow pointing into your repo:

```sh
ls -l "$HOME/Library/Application Support/Terraria/tModLoader/ModSources"
# TerrabotStateTracker -> /your/path/terrabot/mod/TerrabotStateTracker
```

**Windows** (PowerShell):

Windows only allows symlinks with **Developer Mode** on (Settings → System → For developers) or in an administrator PowerShell. Then:

```powershell
$modSources = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Games\Terraria\tModLoader\ModSources'
New-Item -ItemType SymbolicLink -Path "$modSources\TerrabotStateTracker" -Target "$PWD\mod\TerrabotStateTracker"
```

Check it. The `Target` column should show your repo folder:

```powershell
Get-Item "$modSources\TerrabotStateTracker" | Select-Object LinkType, Target
```

If you move or rename the repo later, delete the link (`Remove-Item "$modSources\TerrabotStateTracker"` on Windows, `rm` without a trailing `/` on macOS) and create it again: it still points at the old path.

### 5. Build and load the mod

1. Launch tModLoader.
2. **Workshop → Develop Mods**.
3. Find **TerrabotStateTracker** and click **Build + Reload**.
4. Create or enter a world. The debug HUD appears at the top left.

Rebuild (step 3) every time the C# code changes, for example after a `git pull`. You may see the mod listed twice; that's harmless, both entries are the same code.

### Controls

| Key | Action |
|---|---|
| F8 | Show / hide the debug HUD |
| F9 | Set the arena center to where you stand |
| P | Start / stop recording |
| O | Turn the AI on / off (needs `ml/server.py` running) |

Rebind them under Settings → Controls. The HUD also has **Record / Stop**, **Extract**, **AI Play / Stop AI** and **Take Over** buttons. Click its title bar to collapse it.

Next to it is the **Loadout** panel: one button per boss set (gear, max HP, max mana). Click a set twice to apply it. It **wipes the inventory and equipment** first, so every fight starts the same; use a dedicated character. The set's ammo never runs out. The buttons are greyed out while recording or while the AI plays.

### Troubleshooting the mod

| Problem | Fix |
|---|---|
| `TML003: Please close tModLoader` when building from a terminal | Quit tModLoader first, or build from inside the game |
| `NETSDK1127` or a missing .NET error | Install the .NET 8 SDK (step 1) |
| The mod doesn't appear in Develop Mods | Check the link from step 4, and that you launched tModLoader once (step 2) |

Terminal build (optional): `dotnet build mod/TerrabotStateTracker/TerrabotStateTracker.csproj`. Building in game is easier.

## Recording your fights

The fight setup (Journey mode, gear, arena) is in [`notes/EOC_SETUP.md`](notes/EOC_SETUP.md).

1. Apply the boss's set in the **Loadout** panel (for now: **Eye of Cthulhu**).
2. Stand in the **middle of the arena** and press **F9**. Positions are measured from this point, so use the same spot every time.
3. Press **P** (or click **Record**) and summon the boss.
4. Fight. A fight ends when the boss dies, you die or the boss leaves.
5. Click **Extract** to save. Do this **after every fight**: recordings live in memory until then, so a crash loses everything since the last Extract.

Files go to `TerrariaAI_Demos/demo_<timestamp>.csv` in the tModLoader folder:

- macOS: `~/Library/Application Support/Terraria/tModLoader/TerrariaAI_Demos/`
- Windows: `Documents\My Games\Terraria\tModLoader\TerrariaAI_Demos\`

Each row is one moment (every 4 game ticks): 59 state numbers, your 6 inputs, then boss HP, player HP and `done` (`1` boss killed, `-1` you died or the boss left, `0` still fighting), then a 16×16 grid of the blocks around you (air, solid, platform, water, dangerous block, lava), then the full raw state for the next model (stats, hotbar, buffs, boss parts, threats, biome, heal and hotbar-slot inputs). [`notes/DATA.md`](notes/DATA.md) explains every column.

**Tips for useful demos:** the AI can only learn what you show it. Vary your play: move around the whole arena, use platforms, get hit sometimes, and when the Eye burrows into the ground, stop shooting and reposition instead of firing into the dirt.

## Letting the AI play

The model runs in Python and the game runs in C#. They talk over a TCP connection on your own computer (`127.0.0.1:5555`); nothing leaves your machine.

### Run it

1. Train a model first, so `ml/checkpoints/ac_jepa.pt` exists ([`ml/README.md`](ml/README.md#3-train)).
2. Start the server and leave the terminal open:
   ```sh
   cd ml
   source .venv/bin/activate        # Windows: .venv\Scripts\Activate.ps1
   python server.py
   ```
   It prints `Listening on 127.0.0.1:5555`.

   For the new model (tokens, learned reward and value), train it with `python clean_v2.py`, then
   `python train_v2.py` (and optionally `python train_v2.py --phase 2`), and start `python server.py --v2`.
3. In game: press **F9** in the middle of the arena, summon the boss, then click **AI Play** (or press **O**). Chat shows `AI agent on`.
4. Click **Stop AI** (or press **O**) to take control back. Leaving the world also stops it.

### How a decision is made

```
 Terraria (mod)                                   Python (ml/server.py)
 every 4 ticks (15x a second):
   send the game state (59 numbers) ───────────▶  1. normalize it the same way as in training
                                                  2. encode it into the model's 64-number summary
                                                  3. policy: picks attack and aim
                                                  4. world model: tries movement plans in its
                                                     head and keeps the best one
   press keys + aim the mouse        ◀───────────  5. send back: move, jump, dash, attack, aim, heal
   hold that action until the next reply
```

- **The game never waits.** The network call runs in the background. If a reply is late, the player keeps doing the last action. A reply takes about 5 ms.
- **Aim** is turned into a cursor position 200 px from the player in the aim direction.
- **Attack** is re-pressed whenever the weapon goes idle, because Terraria stops firing if the AI only holds the button.
- **No boss, no action:** with no boss alive the player stands still.
- **Wire format:** raw bytes, not JSON. 236 bytes in (59 float32), 24 bytes back (6 float32), little-endian.

### Who decides what

- **Policy (combat):** attack, aim and heal (Quick Heal), straight from what it learned from your demos.
- **World model (movement):** move and jump. It tries 128 movement plans 8 steps ahead, 3 rounds, and keeps the one with the fewest predicted hits and the most boss hits.

`python server.py --rounds 0` skips the planning and uses the policy's own moves, which is handy for comparing.

### Taking over from the AI

When the AI gets into trouble (frozen, cornered, losing in phase 2), click **Take Over**. The AI stops, you get control, and your play is recorded. Click **Stop Take Over** when you've recovered (or the fight ends): it's saved as `TerrariaAI_Demos/tkover_<timestamp>.csv`.

Take-overs teach the AI how to get out of the situations *it* gets itself into, which normal demos rarely show. `clean.py` trains on them together with your demos, so copy them into `ml/data/raw/` too. Take-overs shorter than about 7 seconds (100 steps) are skipped.

### AI runs are recorded

Every AI run is saved automatically when the AI stops, as `TerrariaAI_Demos/ai_<timestamp>.csv`, with the same columns as your demos. Copy them into `ml/data/raw/` to train on them: the `ai_` prefix means they teach the world model but never the policy, which only copies fights you won.

### Troubleshooting the AI

| Problem | Fix |
|---|---|
| `AI agent: can't connect` | Start `python server.py` first, then click AI Play |
| `AI agent: lost connection` | The server stopped or crashed. Check its terminal, restart it, click AI Play again |
| Server error loading the checkpoint (`size mismatch`) | The model was trained with older code. Re-run `clean.py` and `train.py` ([`ml/README.md`](ml/README.md#3-train)) |
| `Address already in use` | An old server is still running. Press Ctrl+C in its terminal (or close it) and start again |
| The player runs off or shoots at nothing | Check the arena center (F9 in the middle). Positions far from where you recorded confuse the model |

## Status

- **Model:** one combined model. The policy (copies you) and the world model (JEPA, imagines the future) share one encoder and are trained together. See [notes/ARCHITECTURE.md](notes/ARCHITECTURE.md).
- **Data:** 50 demos + 4 take-overs (76k steps).
- **Combat is good:** the policy aims at the boss 99% of the time. Best AI run so far: the Eye down to 15% HP.
- **Movement is weak:** the world model can't tell good moves from bad yet, because the demos almost never show a bad move leading to a hit (less than 1% of steps include a hit).
- **Plan:** test the movement planner, feed the tile grid to the model, collect AI and exploration runs so the world model sees consequences. See [notes/PLAN.md](notes/PLAN.md). Long term: one model that beats any boss in any setup, see [notes/ROADMAP.md](notes/ROADMAP.md).
