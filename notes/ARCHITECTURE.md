# Model architecture

How the Terrabot model is built, how it learns, and how it decides what to do. Code: [`ml/model.py`](../ml/model.py) (the model), [`ml/train.py`](../ml/train.py) (training), [`ml/server.py`](../ml/server.py) (playing).

## The short version

It's **one model with two jobs**, sharing one "brain":

- **The policy** copies you: "in this situation, the human would do X."
- **The world model (JEPA)** imagines the future: "if I do X, this is what happens next."

Both read the same summary of the game, called **`z`**. They are trained together, at the same time, on the same recordings. This is a **JEPA + policy hybrid**.

## The picture

```
                        ┌──▶ POLICY         what would the human do?      (move, jump, attack, aim)
                        │
 game state ─▶ ENCODER ─▶ z ──▶ READOUT     how are things going?        (HP, got hit, boss hit)
 (59 numbers)          (64 numbers)
                        │
                        └──▶ PREDICTOR ─▶ z next ─▶ z next ─▶ ...     the world model:
                              ▲                                        imagine the future
                         an action
```

## The parts

| Part | Plain meaning | Input → output |
|---|---|---|
| **Encoder** | Squeezes the game into a short summary | 59 numbers (you, the boss, 8 nearest threats) → `z`, 64 numbers |
| **Predictor** (world model) | "If I press these keys, what does the game look like next?" Can be repeated to look several steps ahead | `z` + action → next `z` |
| **Readout** | Reads the important facts back out of `z` | `z` → boss HP, your HP, "I just got hit", "the boss just got hit" |
| **Policy** | Copies your play | `z` → move (left / none / right), jump, attack, aim direction |
| **Inverse model** (IDM) | "Which keys were pressed between these two moments?" Training only: it forces `z` to keep track of what actions do | two `z`s → action |

**`z` is a summary, not a picture.** JEPA means the world model predicts the *summary* of the next moment, not every raw number. It can ignore details that don't matter and focus on what does.

**The 8 threats** (boss attacks, servants) are encoded with one shared network and combined with attention. Their order doesn't matter, and empty slots are ignored.

About 227,000 numbers (parameters) in total. Small enough to run on a CPU in ~5 ms.

## How it learns

Training cuts your fights into 16-step clips (about 1 second each) and scores the model on five goals at once. All the scores are added up, and one optimizer nudges **every** part to lower the total.

| # | Goal | What's scored | Which parts learn |
|---|---|---|---|
| 1 | **Predict the future** | Imagine up to 8 steps ahead with the real actions; compare with the real `z`s | Encoder, predictor |
| 2 | **Keep `z` healthy** | `z`s must stay varied (VICReg) and change smoothly over time. Stops the lazy fix of making every `z` the same | Encoder |
| 3 | **Recover the action** | From two `z`s in a row, guess the keys pressed | Encoder, inverse model |
| 4 | **Read the facts** | HP and hit events must be readable from `z` | Encoder, readout |
| 5 | **Copy the human** | Predict the action you took next (behavior cloning, "bc") | Encoder, policy |

Every goal passes through the **shared encoder**, so they all shape `z` together:

- The policy gets a `z` that also understands what happens next.
- The world model gets a `z` that pays attention to what you'd react to.
- The cost: they can pull `z` in different directions.

**Checking progress fairly:** 4 whole fights are held out and never trained on. Training stops when the score on those fights stops improving (4 epochs in a row), and the best version is kept.

## How it plays

The mod sends the game state 15 times a second. The server encodes it into `z`, then decides in one of three ways:

| Mode | Command | Who decides |
|---|---|---|
| **Split** (default) | `python server.py` | Policy: attack and aim. World model: movement and jumping |
| **Policy only** | `python server.py --mode policy` | The policy alone |
| **Full planning** | `python server.py --mode full` | The world model can change every action |

**How the world model "plans"** (split and full modes):

1. The policy suggests a plan for the next 8 steps.
2. 128 variations of that plan are made.
3. The world model imagines each one 8 steps ahead. The readout scores each: hitting the boss is good, getting hit is bad.
4. The best 16 are blended into a better plan. Steps 2–4 repeat 3 times.
5. Only the **first** action is sent. Next step, it plans again from scratch.

The training doesn't change between modes. It's the same model, used three ways.

## Known weakness

The world model can't yet tell good movement from bad. When it imagines different moves from the same moment, its predicted chance of getting hit barely changes (about 0.3 percentage points on average). The reason is the data, not the design: in your demos you get hit in less than 1% of steps, and every move is a good one. It has never seen a bad move lead to a hit. See [PLAN.md](PLAN.md) for the fix.

## Changing the model

`model.py` is shared by training and the server, so a checkpoint only loads into the version of `model.py` it was trained with. Change the model → retrain. Change the state (e.g. add inputs) → rebuild the mod, record new demos, retrain.
