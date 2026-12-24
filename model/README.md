# Terrabot behavioral cloning

This trains the movement policy from completed tModLoader recorder files (`.jsonl.gz`, schema `v1.0`). The model learns only the player's movement action. Target selection, aim, weapon fire, and healing stay in the deterministic C# controller.

## Install

Use Python 3.11 or newer and install the package dependencies:

```powershell
cd model
python -m pip install -e .
```

## Train

Point the trainer at the `TerrabotRecordings` directory. It scans boss subfolders recursively and skips malformed or unsupported files with a message.

```powershell
python train_behavioral_cloning.py `
  --recordings "$env:USERPROFILE\OneDrive\Documents\My Games\Terraria\tModLoader\TerrabotRecordings" `
  --output checkpoints\behavioral_cloning.pt
```

By default it trains for 30 epochs with batches of 256 and four CPU threads. It writes the best validation checkpoint to the requested output path and the final epoch to a sibling `_last.pt` file. Validation holds out whole fights when there are at least two recordings. With one fight, it reserves the final 20% of that episode and prints a warning because that validation segment is not an independent fight.

`--all-fights` trains on every fight with no validation. It saves only the final epoch, to the output path, so there is no score on unseen fights: judge the model in game with the Evaluate button.

With the five current recordings, the trainer holds one complete fight out for validation and uses the other four for training. It reports the action counts so sparse or missing movement actions are visible.

## Model

- Fixed player, combat, encounter, and environment features are flattened, categorical fields are one-hot encoded, and numeric fields are standardized from training steps.
- The ragged entity list uses a shared entity MLP and permutation-invariant DeepSets sum pooling. Numeric values include presence indicators; entity category, subtype, and collision shape use embeddings.
- The 33 × 33 six-class terrain map is one-hot encoded and processed by a convolutional encoder.
- The fused representation feeds a categorical 9-action movement actor and a scalar value critic. Behavioral cloning trains the actor with cross-entropy. It also trains the critic output to predict whether the player is hit within the next second (`--hit-loss`), which makes the shared layers track threats. That output is not a PPO value yet.

The action IDs follow `notes/ACTION_SPACE.md`: Idle, Left, Right, Jump, Left + Jump, Right + Jump, Drop, Left + Drop, Right + Drop. Missing action classes in the recordings are reported before training.

## Use the trained policy in Python

```python
import torch
from ai_server import load_policy
from policy import predict_action

model, encoder = load_policy("checkpoints/behavioral_cloning.pt", torch.device("cpu"))
action_id, probabilities = predict_action(model, encoder, observation)
```

The shared code is in three files: `recordings.py` reads and checks fight files, `encoder.py` turns an observation into arrays, and `policy.py` is the network. `train_behavioral_cloning.py` uses all three; `ai_server.py` uses the encoder and the network.

`observation` is one raw `step["observation"]` dictionary from a decoded recorder episode. The output action ID can be applied through the same 3-tick action mapping used by `ActionTracker`.

## Play in tModLoader

The mod's **AI play** button starts `ai_server.py` as a child process, which loads `checkpoints/behavioral_cloning.pt`. Every three ticks the mod writes one observation as a JSON line to the process's standard input and reads the move back from its standard output; there is no network port. The local `.venv` Python is used when present; otherwise the mod tries `python` (Windows) or `python3` from `PATH`. Set the Python executable, server path, or checkpoint path under **Settings → Mod Configuration → AI Play Config** if the defaults do not match your setup. AI play controls movement; the mod's target selection, firing, and healing remain active.

## Simulated Eater of Worlds fights

`worm_sim.c` is the Eater of Worlds fight (Classic, arena B, early loadout), written from the decompiled game code. It needs a C compiler (`cc`) and is built on first use. Four scripts use it:

```
.venv/bin/python worm_sim.py ../data/eater-of-worlds             # compare the simulation with recorded fights
.venv/bin/python sim_eval.py checkpoints/A.pt checkpoints/B.pt   # let models fight in it, about 15 s per 16 fights
.venv/bin/python make_worm_fights.py --output ../data-ideal-v2/eater-of-worlds --name planner --moments 40000
.venv/bin/python make_worm_fights.py --output ../data-ideal-v2/eater-of-worlds --name round1 --seed 10000 --player checkpoints/A.pt
```

`worm_expert.py` is the planner: it tries about 490 ways to move over the next 2 seconds and picks the safest. `make_worm_fights.py` saves how good it finds each of the 9 moves (`move_odds`), either while it plays or while a model plays. The trainer learns those odds instead of the move that was played (`PLAN_SHARPNESS` in `train_behavioral_cloning.py`).

## Comparing evaluations

The mod's Evaluate button saves a report to `evals/` (`mod/README.md`, "Evaluation"). To compare two of them:

```
.venv/bin/python compare_evals.py ../evals/A.json ../evals/B.json
```

It prints both averages for wins, fight length, hits and damage, and how likely each gap is to be chance.
