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
