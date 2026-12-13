# ml

Python side of the project: clean demo data, train the model, test it.

## Setup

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

If PowerShell blocks the activate script, run this once:
`Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`

Next time, you only need to activate the environment again. Leave it with `deactivate`.

## Check it works

```bash
python -c "import torch, numpy, pandas; print(torch.__version__)"
```

## Start Jupyter

```bash
jupyter notebook
```

Open the notebooks in `notebooks/` in order.

## Folders

| Folder | What goes there |
|---|---|
| `data/raw/` | `demo_*.csv` files exported from the mod (see `../notes/DATA.md`) |
| `data/processed/` | Cleaned `.npz` datasets made by the notebooks |
| `checkpoints/` | Saved `.pt` model weights |
| `notebooks/` | Cleaning, training and testing notebooks |

Data and weights are gitignored. Only the folders are tracked.

## Getting demo data

The mod saves CSVs to the tModLoader save folder, under `TerrariaAI_Demos`.
Copy them into `data/raw/`.

- macOS: `~/Library/Application Support/Terraria/tModLoader/TerrariaAI_Demos`
- Windows: `Documents\My Games\Terraria\tModLoader\TerrariaAI_Demos`

Episode IDs restart each game session. Treat (file, `episode_id`) as the key.

## Running the live agent

The mod sends the game state to `server.py` over TCP (`127.0.0.1:5555`) 15 times a second. The server plans with the trained model and replies with an action.

1. Train a model first, so `checkpoints/ac_jepa.pt` exists (`notebooks/jepa.ipynb`).
2. Start the server from `ml/` with the environment active:
   ```bash
   python server.py
   ```
3. In game, summon the boss and press **O**. Press **O** again to take control back.

`model.py` is a copy of the model classes in `jepa.ipynb`. If you change the model in the notebook, copy the change into `model.py` too, or the checkpoint won't load.

