# Generator

Turns a boss's recorded fights into a larger, better dataset for `model/`.

Recording fights by hand is slow, and a model that copies a human also copies the human's mistakes. So Claude Code writes a simulator of the boss, and we run hundreds of fights in it with every possible move rated. The model trained on those ratings is the starting point for reinforcement learning (RL), which isn't built yet.

Only the Eater of Worlds has a simulator so far. Results from 15 fights each in the real game:

| Model trained on | Wins | Hits taken per minute |
|---|---|---|
| Human recordings (best model so far) | 10 | 13.9 |
| Simulated fights | 15 | 3.9 |

The human in the recordings took 7.0 hits per minute. The 15-win model came from an earlier version of these scripts. The model made with the current command has won 48 of 48 simulated fights, but hasn't been tested in the game yet.

## Why a simulator

To rate a move, you have to try it, rewind, and try the others. Terraria can't rewind a fight. It's also slow: the mod's fast mode runs this boss at about 17 times normal speed, or 1.2 million decisions per hour. On the same Mac, a model makes more than 10 times as many in the simulator, which RL can use too.

## How the data is made

1. The simulator is checked against the recordings. If they don't match, the run stops.
2. A planner plays 140 fights. At each decision it tries about 490 ways to move over the next 2 seconds. Each of the 9 moves is graded by the best result that starts with it, mostly by damage taken. Now and then the planner makes a mistake on purpose, so the data shows how to recover.
3. Then come 4 rounds. Each one trains a new model on all the fights so far and lets it play 140 more, while the planner grades its options. This adds the situations the model gets itself into. Those change as it improves, so one round isn't enough.
4. The dataset is checked and saved in `data-generated/<boss>/`.

The files have the same format as the recordings, plus the 9 grades as odds (`move_odds`). The trainer learns those odds instead of the move that was played. Only every 4th decision is saved, because neighbouring ones are nearly the same.

For the Eater of Worlds that gives 700 fights and about 200,000 graded moments, in about half an hour on an M5 Mac.

## Why this comes before RL

This isn't the optimal way to train a model. The planner only avoids damage, so nothing rewards killing the boss faster. It looks just 2 seconds ahead and tries simple plans, and a model that copies it picks up the same limits. RL has no teacher to limit it and can reward winning.

But RL from zero spends a lot of time losing. The data made here is meant to give RL the best start: a model that already plays the boss like an expert. RL is then meant to improve it further, with fewer hits and faster kills.

## How Claude Code builds a simulator

1. You record a few fights with the mod.
2. Claude Code reads the boss's code, decompiled from your own copy of the game, and rewrites its rules in C.
3. `check.py` replays the recordings in the simulator, one second at a time, and lists every field that doesn't match. Claude Code fixes the rules until the check passes. For the Eater of Worlds, the simulator got the hits right in all 7,402 replays.

Claude Code is only needed for this part. The scripts make the data, so more fights cost nothing but computer time.

## Use it

You need Python 3.11 or newer with `model/` installed (`model/README.md`, Install), a C compiler (`cc`, or set `CC`), and recordings in `data/<boss>/`. Run from the repo's root with the Python in `model/.venv`.

```
python generator/generate.py eater-of-worlds --quick     # small test, 1 to 2 minutes, keeps nothing
python generator/generate.py eater-of-worlds             # the real dataset
python model/train_behavioral_cloning.py --recordings data-generated/eater-of-worlds data/eye-of-cthulhu --all-fights --output model/checkpoints/NAME.pt
python generator/evaluate.py eater-of-worlds model/checkpoints/NAME.pt
```

If a run stops, the same command picks up where it left off. When training, use `data/<boss>` or `data-generated/<boss>` for a boss, never both. Then test the model with the mod's Evaluate button, because only the real game counts.

`data-generated/<boss>/run/run.json` records the settings, code version, recordings, check results and hits per minute of each batch. Two full runs differ a little, because GPU training isn't exactly repeatable.

## Add a boss

Record about 5 fights into `data/<boss>/`. Losses are fine, but together they must show every phase and attack. Five is an estimate; the Eater of Worlds used 25. Then open Claude Code in the repo and ask for the simulator, for example:

```
Read generator/ADD_A_BOSS.md and build the simulator for skeletron.
```

Never commit the decompiled code. It belongs to Terraria's owners.

## Files

| File | What it does |
|---|---|
| `generate.py` | Runs the whole pipeline |
| `check.py` | Compares the simulator and the dataset with the recordings |
| `planner.py` | Rates the 9 moves |
| `fights.py` | Plays one fight and saves it |
| `evaluate.py` | Tests finished models in the simulator |
| `arena.py` | Prints the arena from the recordings, for a new boss |
| `game.py`, `player.h` | Shared by every boss: arena, player, recording format |
| `test_generator.py` | Tests that each check catches the fault it is there for. Run it after a change here |
| `bosses/<boss>/` | One boss: `sim.c` (rules), `sim.py` (loads and saves moments), `recipe.toml` (settings) |

## When it stops

| Message | What to do |
|---|---|
| The simulator doesn't match the recordings | Find the rule behind the field it names and fix it. Don't lower the pass mark. A field that can't match goes into the recipe's `[simulator]` table with its reason |
| The planner is hit as often as the human | The boss may need other plans (`plan_family` in `planner.py`) or settings (`[planner]` in the recipe) |
| Compared only N times, FAILED | The replays need the same enemies at the start and end of a second, and some hits. Record more fights, or longer ones |
| WARNING, compared only N times or too few to compare | That enemy is rare, so the check says little about it. Compare it with the recordings by hand. This doesn't stop a run |
| Fewer than 3 minutes played by a human | Record more fights yourself; fights the AI played don't count |
| The code or the recordings changed during the run | Undo the change and run the same command to go on, or start again with another `--output` |
| A field never changes in the dataset, is missing, or is outside its range, or an enemy is hardly in it | The simulator leaves out something the model reads. Add it in `sim.py` or `game.py` |
| The folder was made with other code, recordings or settings | Expected after a change. Use another `--output`, or move the old folder away |
| The model isn't much better than the last one | More `rounds` or `fights` in the recipe |

## Limits

- Classic difficulty, one fixed arena and loadout per boss.
- Windows has no `cc` by default; WSL should work. Only macOS on Apple silicon has been tested.
