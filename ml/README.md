# ml

The Python side of Terrabot: turn your recorded fights into a dataset, train the model, and run the server that plays the game. For the mod and the big picture, see the [main README](../README.md).

| File / folder | What it is |
|---|---|
| `clean.py` | Step 1: raw CSVs → one cleaned dataset (`data/processed/terraria_eoc_clean.npz`) |
| `train.py` | Step 2: trains the model → `checkpoints/ac_jepa.pt` |
| `server.py` | Plays the game: receives the live state from the mod, sends back actions |
| `model.py` | The model itself, shared by `train.py` and `server.py` |
| `notebooks/` | The original notebooks these scripts came from. Kept for reference and experiments; the scripts are what to run |
| `data/raw/` | Your `demo_*.csv` recordings and the AI's `ai_*.csv` runs |
| `data/processed/` | The cleaned `.npz` dataset |
| `checkpoints/` | Trained model weights (`.pt`) |

Data, datasets and weights are gitignored: everyone makes their own by running the steps below.

## 1. Set up Python

You need Python 3.10 or newer.

**macOS / Linux**

```bash
cd ml
python3 -m venv .venv
source .venv/bin/activate
pip install -r requirements.txt
```

**Windows (PowerShell)**

```powershell
cd ml
py -m venv .venv
.venv\Scripts\Activate.ps1
pip install -r requirements.txt
```

If PowerShell blocks the activate script, run this once: `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`.

A **virtual environment** (`.venv`) keeps this project's packages separate from the rest of your computer. Activate it (the `source` / `Activate.ps1` line) every time you open a new terminal; leave it with `deactivate`. Check the install with:

```bash
python -c "import torch, numpy, pandas; print(torch.__version__)"
```

## 2. Get the data

Record fights in game (see the [main README](../README.md#recording-your-fights)), then copy them here:

```bash
# macOS
cp ~/Library/Application\ Support/Terraria/tModLoader/TerrariaAI_Demos/*.csv data/raw/
```

On Windows the files are in `Documents\My Games\Terraria\tModLoader\TerrariaAI_Demos\`.

- Every CSV in `data/raw/` is used. All of them train the world model. Only fights you **won** in `demo_*.csv` and `tkover_*.csv` train the policy (the "copy" flag), because it imitates and must only see good play. `ai_*.csv` runs and your deaths still teach the world model what happens after a mistake.
- Files recorded before the line-of-sight input (`b_visible`) existed are skipped automatically.
- Episode IDs restart when the game restarts, so two files can both have an "episode 1". That's fine: each file is processed on its own.

## 3. Train

With the environment active, from `ml/`:

```bash
python clean.py
python train.py
```

1. **`clean.py`** prints a table with one line per fight: `kept`, or why it was skipped (`skipped_old_format`, too short, wrong boss HP, missing steps), then how many wins and losses were saved.
2. **`train.py`** trains for up to 20 epochs (a few seconds each) and stops early when the score on held-out fights stops improving. The best epoch is saved to `checkpoints/ac_jepa.pt`, overwriting the previous one.

Both scripts work from any folder. Options (all optional):

| Script | Option | Default | What it does |
|---|---|---|---|
| `clean.py` | `--raw` | `data/raw/demo_*.csv data/raw/tkover_*.csv` | Which CSVs to read (one or more patterns) |
| | `--out` | `data/processed/terraria_eoc_clean.npz` | Where to save the dataset |
| | `--boss-hp` | `2800` | Keep only fights with this boss max HP. `0` = keep all |
| | `--min-steps` | `100` | Drop fights shorter than this |
| `train.py` | `--epochs` | `20` | Maximum epochs |
| | `--val` | `4` | Whole fights held out for validation. You need more fights than this |
| | `--patience` | `4` | Stop after this many epochs without improvement |
| | `--ckpt` | `checkpoints/ac_jepa.pt` | Where to save. Use a new name to keep an older model |
| | `--npz`, `--batch`, `--lr`, `--seed` | | Dataset path, batch size, learning rate, random seed |

Re-run both scripts whenever you add new demos. Restart a running `server.py` afterwards so it loads the new model.

## 4. Play

```bash
python server.py
```

Then click **AI Play** in game. Options:

| Option | Default | What it does |
|---|---|---|
| `--mode` | `split` | `split`: policy attacks and aims, world model plans movement. `policy`: policy only. `full`: world model plans everything |
| `--rounds` | `3` | Planning rounds (`split` and `full`) |
| `--H` | `8` | Planning: how many steps ahead it looks (the model was trained on 8-step rollouts) |
| `--N` | `128` | Planning: how many action variations it tries per round |
| `--leash` | `0.45` | Walk back toward the arena center past this distance (fraction of half the arena width). `0` = off |
| `--device` | `cpu` | `cpu`, `mps` (Apple GPU) or `cuda`. CPU is fast enough (~5 ms per decision) |
| `--port` | `5555` | The mod always connects to 5555 |
| `--weights`, `--npz` | `checkpoints/ac_jepa.pt`, `data/processed/terraria_eoc_clean.npz` | Which model and normalization stats to load |

Every 100 steps it prints how long a decision took and the last action.

## What happens in the data cleaning

1. Each CSV is split into fights (episodes).
2. Only the part where the boss is alive is kept, plus the final row where it dies.
3. Fights that are too short, have the wrong boss HP, or have gaps are dropped.
4. **Actions are shifted one row earlier.** The recorder writes the state at the end of a 4-tick window together with the buttons pressed *during* that window, so a row's buttons happened *before* its state. Shifting pairs each state with the action taken *after* it, which is what the model needs.
5. Threats are sorted by distance, and empty slots get a mask so the model ignores them.
6. Extra labels are added: "player got hit" and "boss got hit" this step.
7. Everything is saved with the fight boundaries, the win/loss of each fight, and the mean and spread used to normalize inputs.

## The model

A plain-language walkthrough is in [`notes/ARCHITECTURE.md`](../notes/ARCHITECTURE.md).

`TerrariaACJEPA`, about 227k parameters. Everything works on a 64-number summary of the state (the **latent**, `z`).

```
 state (59) ─► encoder ─► z_t ─┬─► policy head      → what you would do (move, jump/attack, aim)
                               ├─► readout head     → boss HP, player HP, "boss hit", "player hit"
                               └─► predictor (GRU) + action ─► z_{t+1} ─► z_{t+2} ... (world model)
```

| Part | What it does |
|---|---|
| **Encoder** | Player + boss values (19) go through a small network. The 8 threats go through a shared network and are combined with attention, so their order doesn't matter and empty slots are ignored. Both are fused into `z`. |
| **Predictor** | The world model: given `z` and an action, it predicts the next `z`. Rolled forward step by step to imagine the future. |
| **Policy head** | Copies your play: from `z`, predicts the move, buttons and aim you would choose. |
| **Readout head** | Reads boss HP, player HP and hit events out of `z`. Planning uses these to score imagined futures. |
| **Inverse model** | From two consecutive `z`s, guesses which action happened. Used only in training, so `z` keeps action-relevant detail. |

Training combines several goals: predict future latents 8 steps ahead, keep the latents varied (VICReg) and smooth over time, recover actions (inverse model), read HP and hits (readouts), and copy your actions (policy). Four whole fights are held out to measure progress fairly.

**Changing the model means retraining.** `model.py` defines the architecture for both training and the server, so a checkpoint only loads into the version of `model.py` it was trained with.

## Data format

The state sent by the mod and stored in the CSVs has 59 numbers: player (10), boss (9, including `b_visible`), and 8 nearest threats (5 each). New CSVs also hold a 16×16 tile grid around the player; `clean.py` ignores it until the model uses it. Every column is explained in [`notes/DATA.md`](../notes/DATA.md). The mod and `server.py` must agree on this layout: if it changes, rebuild the mod, record new demos, and retrain.
