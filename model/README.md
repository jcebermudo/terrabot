# Terrabot behavioral cloning

This trains the movement policy on the fights that `generator/` makes (`.jsonl.gz`, schema `v1.0`). The model learns only the player's movement action. Target selection, aim, weapon fire, and healing stay in the deterministic C# controller.

## Install

Use Python 3.11 or newer and install the package dependencies:

```powershell
cd model
python -m pip install -e .
```

## Train

```
python train.py --output checkpoints/NAME.pt
```

This trains on all of `data-generated/`, subfolders included, and skips broken files with a message. It warns about a dataset that `generate.py` didn't finish, and still trains on it. For some bosses only, add their folders: `--recordings ../data-generated/golem ../data-generated/plantera`.

Every step has `move_odds`, the teacher's odds for the 9 moves (`generator/README.md`). The trainer learns those odds instead of the move that was played (`TEACHER_SHARPNESS` in `train.py`). Fights without them, such as recordings of a human, are skipped.

By default it trains on every fight for 30 epochs with batches of 256, and saves the model after every epoch, over the one before. Each epoch's line shows the time left. There is no score on unseen fights, so judge the model by its fights in the game: `headless/headless.py evaluate`, or the mod's Evaluate button.

The trainer prints how often each move is the best one, so a move with few or no examples is visible.

## Model

One network plays all 11 bosses (`helpers/policy.py`, about 8.9 million weights). `helpers/encoder.py` lists everything it reads.

| Part | What it does |
|---|---|
| Player | 16 numbers: position in the tile, speed, standing, jump and flight time, and how the gear moves. Not health, the weapon, the boss's name or the biome |
| Entities | Each boss, part, minion and projectile has 17 numbers and 3 labels: its type, its attack and its phase. The same small network (1024, 512, 512) reads each one together with the player's numbers and the terrain. Then the sum and the largest values of all of them are kept (DeepSets) |
| Terrain | The 33 x 33 tiles in 6 classes, read by a small convolutional network into 96 numbers |
| Body | Two layers of 2048 on top of those three |
| Actor | A score for each of the 9 moves |
| Critic | The expected points. Behavioral cloning doesn't train it. Reinforcement learning (`rl/`) trains a copy of the network as its critic |

Each number is read at up to 3 scales and as waves, so that 3 and 5 tiles away look different, and 100 and 200 too. The scales are set by hand in `encoder.py`. The labels come from the training data, and a label that wasn't in it counts as unknown.

Projectiles more than 130 tiles away are left out. Enemies and beams never are.

A model only works with the network it was trained with. Models of the networks before this one don't load here: `terrabot_behavioral_cloning_v1`, such as `terrabot-all-test-001.pt`, and `terrabot_behavioral_cloning_v2`, such as `terrabot-bc-002.pt` and `terrabot-rl-001-best-v1.pt`.

The action IDs follow `notes/ACTION_SPACE.md`: Idle, Left, Right, Jump, Left + Jump, Right + Jump, Drop, Left + Drop, Right + Drop. Missing action classes in the recordings are reported before training.

## Use the trained policy in Python

```python
from server import load_policy
from helpers.policy import predict_action

model, encoder = load_policy("checkpoints/behavioral_cloning.pt")
action_id, probabilities = predict_action(model, encoder, observation)
```

The shared code is in `helpers/`: `recordings.py` reads and checks fight files, `encoder.py` turns an observation into arrays, `policy.py` is the network, and `common.py` holds the small functions that several files use. `train.py` uses the first three; `server.py` uses the encoder, the network and `common.py`.

`observation` is one raw `step["observation"]` dictionary from a decoded recorder episode. The output action ID can be applied through the same 3-tick action mapping used by `ActionTracker`.

## Play in tModLoader

The mod's **AI play** button starts `server.py` as a child process, which loads `checkpoints/behavioral_cloning.pt`. Every three ticks the mod writes one observation as a JSON line to the process's standard input and reads the move back from its standard output; there is no network port. The local `.venv` Python is used when present; otherwise the mod tries `python` (Windows) or `python3` from `PATH`. Set the Python executable, server path, or checkpoint path under **Settings → Mod Configuration → AI Play Config** if the defaults do not match your setup. AI play controls movement; the mod's target selection, firing, and healing remain active.
