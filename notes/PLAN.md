# Action plan

Goal: an AI that beats the Eye of Cthulhu on its own. The long view (any boss, any setup) is in [ROADMAP.md](ROADMAP.md).

**Decision:** keep the current combined model (one encoder shared by the policy and the world model, trained together). See [ARCHITECTURE.md](ARCHITECTURE.md). The split happens only at play time: the **policy** attacks and aims, the **world model** plans movement.

## Where we are

| | Status |
|---|---|
| Data | 50 demos + 4 take-overs, 76k steps (49 wins, 5 deaths) |
| Combat (policy) | Good. Aims at the boss 99% of the time on fights it didn't train on |
| Best AI run | Eye down to 15% HP, AI at 38% HP (policy only, 30-demo model) |
| Movement (world model) | Weak. It can't tell good moves from bad yet |
| Server default | Split mode: policy for combat, world model for movement |

**The main problem:** the world model learns what actions lead to only from the recordings. In your demos you get hit in less than 1% of steps, and every move is a good one, so it never sees a bad move lead to a hit. More demos of good play won't fix this.

## Steps

### 1. Test the movement planner
- The server now runs one way only: policy for combat, world model for movement. No leash, no other modes.
- Play a few runs with `python server.py` and a few with `python server.py --rounds 0` (the policy's own moves).
- Compare the `ai_*.csv` runs: hits taken, boss HP left, time stuck against terrain.
- **Done when:** we know whether the world model's movement beats the policy's.

### 2. Add a surroundings tracker to the state
- Today the only terrain information is `b_visible`. The model can't see walls, the floor or platforms.
- Done: the mod records a 16×16 grid of nearby blocks (codes: safe solid, air, platform, water, dangerous block, lava; see `DATA.md`). It is in the CSVs only, not yet in the model's input.
- One recorder logs everything, combat and surroundings together. No separate recordings.
- Also done: the mod records the full raw state for the next model (stats, hotbar, buffs, boss parts, 16 threats, biome, heal and slot inputs). See `ARCHITECTURE_V2.md`, "Order of work."
- Still needed: `clean.py` and `model.py` update (an encoder branch for the grid, codes one-hot), send the grid live to `server.py`, new demos (20+ fights), retrain.
- **Done when:** new demos with the grid train without errors and the AI still fights as well as before.

### 3. Collect data where things go wrong
This is the step that makes the world model useful.
- **AI runs** (`ai_*.csv`): train the world model and readout on them, not the policy. The labels (got hit, boss hit) come from the game, so they're correct even when the AI plays badly.
- **Exploration runs:** the AI plays with random movement mixed in, so the data shows bad moves and their results.
- **Take-overs** (`tkover_*.csv`): keep doing these when the AI gets into trouble, especially in phase 2. They teach the policy how to recover.
- Done: `ai_*` files (and your deaths) skip the policy loss automatically. Still needed: a `--explore` option in the server.
- **Done when:** a good share of the training steps include a hit taken.

### 4. Measure the world model before trusting it
- Rerun the movement test: from the same moment, imagine left / stay / right / jumps and compare predicted hits.
- Today: picking a different move changes the predicted chance of getting hit by only 0.3 percentage points on average, and makes a real difference in just 2% of moments.
- **Done when:** different moves clearly change the predicted hits, and those predictions match what happens in real AI runs.

### 5. Play, take over, retrain, repeat
- Let the AI play. Take over when it fails. Add the new files to `ml/data/raw/`, run `clean.py` and `train.py`.
- Each loop gives the policy recovery examples and the world model more consequences.
- **Done when:** the AI beats the Eye of Cthulhu without help.

## Ideas for later
- **Mirroring:** flip fights left-to-right to double the data, if the arena is symmetric.
- **Own bullets in the state:** so the model knows a shot is already on its way.
- **Separate training:** train the JEPA first, then the policy on a frozen `z`. Only worth trying if the shared `z` turns out to be the bottleneck once the data has enough hits.
