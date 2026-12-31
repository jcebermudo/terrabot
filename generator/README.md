# Generator

This folder makes the data that trains Terrabot to beat a boss. The game plays the fights by itself, without a window. No human plays, and nobody labels anything. Making training examples with a program like this is called synthetic data generation (SDG).

## The pipeline in short

Two kinds of players take part:

- The teacher is an algorithm. Five times per second it tries 200 plans in the real game, each 2 seconds long, and uses them to grade the 9 moves the player could make. It never trains.
- The students are neural networks (`model/`). They look at the fight once and predict the teacher's grades. The 4 sub-students play while a dataset is made. The BC student trains on the finished datasets, and is what plays in the end. Where this page says network, it means both.

One command makes the dataset for one boss. Every fight starts in a fresh copy of the same world, in the arena built for that boss.

1. The teacher plays a batch of fights as well as it can. It grades the moves as it goes, and every graded moment is saved.
2. A sub-student trains on everything saved so far.
3. That sub-student plays a batch of fights. It gets into situations that the teacher never got into, and the teacher grades the moves there too.
4. Steps 2 and 3 are repeated until 4 sub-students have played. Each one is a new network, trained on more fights than the one before.
5. The dataset is checked.

The BC student then trains on the finished datasets of all bosses together.

The teacher can't be the final player, because it has to save, play ahead and rewind the game. That only works in the game without a window. The BC student doesn't need it, so it can play the normal game, and also bosses and arenas it has never seen.

## Words used here

| Word | Meaning |
|---|---|
| Tick | The game's smallest step. There are 60 in a second |
| Move | One of 9: stand still, left or right, each with nothing, a jump or a drop. Aiming and shooting are not part of it, because the mod's auto-combat does both |
| Decision | Choosing a move and holding it for 3 ticks. There are 20 in a second |
| Plan | A move for each of the next 40 decisions, which is 2 seconds |
| Grade | The points a move gets from the teacher. 0 is perfect, and lower is worse |
| Odds | The 9 grades turned into 9 chances that add up to 1. The networks learn these |
| Moment | One saved example: what the player could see, and the odds. There are 5 in a second |
| Batch | The fights that the teacher or one sub-student plays before the next sub-student trains |

## How the teacher works

### What it does, five times per second

The teacher grades every 4th decision, because neighbouring ones are nearly the same:

```
tick       0  1  2 | 3  4  5 | 6  7  8 | 9 10 11 | 12 13 14 | ...
decision   1       | 2       | 3       | 4       | 5        | ...
           graded                                  graded
           and saved                               and saved
```

At a graded decision, the fight waits while the teacher does this:

1. It saves the fight: the player, the enemies and the projectiles.
2. It plays one plan for 2 seconds with the game's own code, and adds up the penalties ("How a move is graded").
3. It puts the fight back as it was and plays the next plan, until all 200 are done.
4. Each of the 9 moves gets the grade of the best plan that starts with it.
5. The grades are turned into odds, and the moment is saved.
6. The fight goes on for 4 decisions, until the next grading.

Who chooses the moves in step 6 depends on whose fight it is. In its own fights, the teacher plays the best move and follows that move's best plan for the other 3 decisions. When another move is less than 0.05 points better than the one it is already making, it doesn't switch. In a sub-student's fight, the sub-student chooses all 4 moves, and the teacher's grades are only written down.

A move gets the grade of its best plan because the player can choose again right after it. So a move only gets a bad grade if every plan that starts with it goes badly.

### The 200 plans

191 of them are always the same:

| Plan | How many |
|---|---|
| One move for the whole 2 seconds | 9 |
| One move for 0.2 or 0.55 seconds, then another one until the end | 143 |
| A double jump straight up, left or right, which starts right away or after 0.15 or 0.3 seconds. Then stand still, left or right | 27 |
| Run left or right and drop through platforms 4 times, with shorter or longer drops and gaps | 12 |

The 143 are all 72 pairs of moves with both times, except a drop for 0.2 seconds and then standing still.

The other 9 go on with the plan that the teacher chose last time. They are what is left of it, once with each of the 9 moves as the first decision.

All 200 get the same dice, so that luck doesn't decide between two of them. These are not the dice of the real fight, which the teacher can't know.

### How it plays ahead and rewinds

The code is in `mod/Teacher/`, and only runs in the game without a window. The teacher uses the game's own code for every plan, so the rules are always right, and a new boss needs no extra code.

- `Snapshot.cs` saves the player, the enemies and the projectiles, and puts them back.
- `Teacher.cs` has the plans and the grading. It only updates those three while it plays ahead, which takes 15 to 100 microseconds per tick. A whole game tick takes 300 to 500.
- `Headless.cs` runs the game without a window. During a plan, nothing else in the world may change: tiles, doors, items, switches, deaths and loot are switched off.
- `Shortcuts.cs` skips work that can't change a grade, such as the player's looks and loops over empty slots.
- `HeadlessJobs.cs` has the fights. The tests are in `Tests/` (see "Tests").

Plans that begin the same way share that part, and a plan stops as soon as it can't win any more. That skips about three quarters of the work and doesn't change a grade.

The teacher doesn't foresee what is switched off, such as traps, or new falling stars.

## How a move is graded

Every boss is graded the same way, with the same numbers. They are at the top of `mod/Teacher/Teacher.cs`.

**0 is a perfect grade, and lower is worse. 1 point is a hit right now that takes 1% of max health.**

### The formula

```
grade of a plan = 0 - hits - too close - too far - can't shoot - changes

hits         sum over the plan of    100 * health lost / max health * 0.5 ^ (seconds until then / 2)
too close    average over the plan of    10 * (1 - gap / 10)²          when the gap is under 10 tiles
too far      average over the plan of    10 * (distance / 30 - 1)²     when the distance is over 30 tiles
can't shoot  10 * the part of the plan in which the boss can't be shot
changes      0.05 * the number of times the plan changes its move

grade of a move = the best grade of all plans that start with it
```

| Penalty | What it is for |
|---|---|
| Hits | Not getting hurt |
| Too close | Leaving room for mistakes |
| Too far | Not running away until the boss leaves |
| Can't shoot | Not hiding where the boss can't be hurt |
| Changes | Breaking ties, so the player doesn't switch moves for no reason |

A move that is more than 5 points worse than the best one counts as 5 points worse. Its odds are 0 either way.

### Example

The Eye of Cthulhu is in its second form. One plan has these penalties:

| What happens | Points |
|---|---|
| A 16 health hit after 1 second | 11.3 |
| 5 tiles from the Eye of Cthulhu for half of the plan, 10 or more otherwise | 1.25 |
| Behind a wall for a quarter of the plan | 2.5 |
| 2 changes of move | 0.1 |
| Grade of the plan | -15.15 |

If the best plan with the same first move gets -1.3, the move's grade is -1.3.

### Hits

Every hit in the plan counts, from enemies, projectiles and falls. So does the health that burning or poison takes afterwards. The damage is the average for that attack, after defense. A hit that comes 2 seconds later costs half, because it is easier to still avoid. With 100 max health, for example:

| Hit | Right away | 1 second later | 2 seconds later |
|---|---|---|---|
| Eye of Cthulhu, first form (8 health) | 8 | 5.7 | 4 |
| Eye of Cthulhu, second form (16 health) | 16 | 11.3 | 8 |
| Eater of Worlds, head (15 health) | 15 | 10.6 | 7.5 |

A fall of more than 25 tiles takes 10 health for each tile beyond that, minus half the defense: 43 for 30 tiles with the early armor. A jump in the air starts the count again, and a player with wings takes no damage from falls. If a plan ends in the middle of a fall, it is charged as if the ground came right then, because a plan is too short to see the end of a deep fall.

### Too close

The gap is between the player's hitbox and the nearest thing that can hurt, minions and projectiles included. It doesn't count while the player is immune after a hit.

| Gap in tiles | 10 or more | 7.5 | 5 | 2.5 | 0 |
|---|---|---|---|---|---|
| Points | 0 | 0.6 | 2.5 | 5.6 | 10 |

### Too far

The distance is sideways, between the centers of the player and the nearest part of the boss. Minions don't count.

| Tiles sideways | 30 or less | 37.5 | 45 | 52.5 | 60 | 75 |
|---|---|---|---|---|---|---|
| Points | 0 | 0.6 | 2.5 | 5.6 | 10 | 22.5 |

### Can't shoot

At each decision of a plan, the teacher asks whether auto-combat could aim at any part of the boss. It can't when there are blocks in between or right next to the line, or when the boss is off the screen: more than 60 tiles to the side, or 33.75 above or below. Each such decision costs 0.25 points.

| Part of the 2 seconds without a shot | None | A quarter | Half | All |
|---|---|---|---|---|
| Points | 0 | 2.5 | 5 | 10 |

Hiding is still allowed. When the only other choice is a hit for 20 points, hiding for 10 is better.

When the boss is underground and no move can change that, every plan loses the same points, so the choice stays the same.

### Changing the standard

- Change the numbers in `mod/Teacher/Teacher.cs` and this section together, for every boss at once. `headless.py check` fails if the formula, the tables for distance or the rule for shooting don't fit the code.
- Don't mix datasets made with different grading. Every fight has the numbers it was graded with under `grading`, in its first line. Datasets from before 2026-12-25 don't have that, and their grades have no penalty for not being able to shoot.

## How the pipeline works

`generate.py` makes the dataset for one boss, in 5 batches of 80 fights:

| Batch | Who plays | Fights | Fights in the dataset afterwards |
|---|---|---|---|
| 1 | The teacher | 80 | 80 |
| 2 | Sub-student 1, trained on those 80 | 80 | 160 |
| 3 | Sub-student 2, trained on those 160 | 80 | 240 |
| 4 | Sub-student 3, trained on those 240 | 80 | 320 |
| 5 | Sub-student 4, trained on those 320 | 80 | 400 |

If the teacher wins less than half of its batch, the run stops there, because a sub-student would learn to lose from it (`wins` in `RECIPE`).

The teacher grades the moments of all 400 fights, whoever plays them. Lost fights stay in the dataset too. A fight is only thrown away and replaced if the game itself broke a number in it ("What must be true").

The finished dataset is in `data-generated/<boss>/`. The 4 sub-students aren't needed after that. The BC student trains on the whole dataset, together with those of the other bosses. It plays 15 fights against each boss (`headless.py evaluate`, or the mod's Evaluate button), and is kept if it beats the best model so far.

### How the world and the arena are loaded

All fights are in one world that was made for this project: `worlds/classic/terrabot_v1_seed001_classic.wld`. It has five arenas:

| Arena | Bosses | Size in tiles | Platforms |
|---|---|---|---|
| A, on the surface | Eye of Cthulhu, Skeletron, The Twins, The Destroyer, Skeletron Prime, Lunatic Cultist, Moon Lord | 400 x 100 | 4 |
| B, underground Corruption | Eater of Worlds | 140 x 50 | 4 |
| C, underworld | Wall of Flesh | 1,500 x 40 | None |
| D, underground jungle | Plantera | 120 x 100 | 3 |
| E, jungle temple | Golem | 60 x 40 | 2 |

If that file isn't there, the first command makes it, which takes about a minute. `scripts/create_world.py` generates the world, builds the arenas into it and runs 115 checks. Then it loads the saved world and runs them again. The world is only put in place if everything passes. Otherwise the command stops before any fight.

Then, for the fights:

1. Several games run at once, and each plays one fight after another. Every game has its own copy of the world in `.headless/Worlds/`, because Windows doesn't let two games open the same file.
2. When a game starts, `headless.py` makes that copy, unless the one there is still the same as the original.
3. Before each new fight, the game loads the world from the file again, so nothing is left of the fight before. It never saves the world.
4. The game makes a new player for every fight, with nothing on it, in arena A, where the world's spawn point is. Your own character is never used. The game sets the time of day. If the boss has another arena, the player is teleported to that arena's spawn point.
5. All enemies and shots are removed. The player gets the boss's loadout with full health: armor, 5 accessories, a weapon, ammo, healing potions and the maximum health for that boss (`mod/BossLoadouts.cs`). The mod's boss buttons give the same one. Then the boss appears.

The arenas stay as they were built. Corruption doesn't spread while the mod is loaded, and beating the Wall of Flesh doesn't turn on Hardmode.

Before every fight, the game runs the checks for that boss's arena again: its size, platforms and spawn point, that the space inside is empty, and what the boss needs around it, such as Corruption or lava. If one fails, the run stops and says which. A run also stops if the world's files change during it.

A world that is made again has another ID. On the same computer it has the same tiles, and on another one the terrain around the arenas can differ. The trainer only mixes fights from one world ID and skips the others with a message, so keep the world for as long as you use its datasets.

### What happens to one moment

1. The teacher grades the 9 moves. Say Right gets -0.1, Right + Jump -0.15, Idle -1.1, and the other six -5.1 or worse.
2. The grades become odds: `e ^ (-points worse than the best / 0.25)`, scaled to add up to 1. Here Right gets 54%, Right + Jump 45%, Idle 1%, and the others 0. Only the difference from the best move counts. If every move is bad, the least bad one is still the one to learn.
3. The moment is saved: what the player could see, the odds, and the move that was played. That move is Right if the teacher plays. A sub-student may have played any of the 9.
4. Every later sub-student trains on it, and so does the BC student. The network gets what the player could see, gives its own odds for the 9 moves, and is corrected toward the teacher's. The move that was played has no part in this. A sub-student goes through the whole dataset 12 times, and the BC student 30 times. Each moment is also used flipped left to right.
5. In its own fight, a sub-student gets a moment it has never seen and gives its odds, 20 times per second, without trying any plans. It draws a move from those odds and holds it. A new one is drawn about every 0.4 seconds, or right away once the current move has less than 40% of the best move's odds.

In step 4 the trainer first raises the saved odds to the power of 8 (`TEACHER_SHARPNESS`), because a network that learns them as they are plays too loosely. In the example, Right becomes 83% and Right + Jump 17%. In general, the chance of a move compared with the best one:

| Points worse than the best move | 0 | 0.05 | 0.1 | 0.25 | 1 |
|---|---|---|---|---|---|
| Saved in the dataset | 100% | 82% | 67% | 37% | 2% |
| What the network learns | 100% | 20% | 4% | 0.03% | almost 0 |

### Why the sub-students play too

A sub-student makes mistakes that the teacher doesn't, and gets into situations that the teacher's fights never show. When it plays, those situations end up in the dataset, together with the teacher's grades for getting out of them. Its mistakes change as it improves, so one sub-student isn't enough.

The teacher's own fights are as clean as it can play them. Showing what goes wrong is the sub-students' job.

The teacher still has to know the way out of a bad situation, because the networks learn it from its grades. `headless.py fight <boss> --mistakes` tests that: about once per second the teacher has to play a random move for a quarter of a second. Nothing is saved from these fights.

### What is saved

Each moment has what the player could see (health, speed, enemies, projectiles, the tiles around it), the move that was played, and the 9 odds (`move_odds`). The moves of the 3 decisions after it are saved too (`moves`), so that a fight can be played again. "The format of the dataset" has every field.

The fights start at any time of day, unless the boss needs the night. The first graded moment comes 1 to 12 ticks after the boss, at random. Otherwise the saved moments of every fight would catch the boss's timers at the same points.

### How many fights, and how long

Every boss gets 400 fights, 80 per batch (`RECIPE` in `generate.py`). A boss with longer fights gets more moments from them:

| Boss | Saved moments | Time |
|---|---|---|
| Eye of Cthulhu | 160,000 | 20 minutes |
| Skeletron | 160,000 | 20 minutes |
| Wall of Flesh | 120,000 | 45 minutes |
| Golem | 190,000 | 55 minutes |
| Plantera | 260,000 | 1 h 10 min |
| Lunatic Cultist | 160,000 | 1 h 25 min |
| The Twins | 190,000 | 1 h 45 min |
| Skeletron Prime | 340,000 | 2 h 10 min |
| Eater of Worlds | 440,000 | 3 hours |
| Moon Lord | 260,000 | 3 h 45 min |
| The Destroyer | 250,000 | 5 h 35 min |

The moments and times are estimates from test fights, on an M5 Mac with 8 games at once. Training the 4 sub-students comes on top; it took 13 and 23 minutes with the earlier pipeline.

The Destroyer is slow because the game moves its 82 parts and their probes one by one. If nobody needs the Mac meanwhile, `--workers 10` plays about 10% faster. More than that is slower.

### How the dataset is checked

The dataset only counts as finished if it passes three checks. The first one also runs after every batch, before a sub-student trains on it.

1. Nothing in it may be impossible in a real fight. All the rules are in `check.py`. Every saved moment is compared with the ones around it. For example:
   - Everything must move as far as its speed says.
   - The boss's health must go from full to nothing in a won fight.
   - The player must stand on something when it is on the ground, and moves to the left must push to the left.
   - Every moment must have its 9 odds, and the teacher must play a move that it graded as good.
   - No value that every fight changes may be stuck, and no fight may be in the dataset twice.
2. Every fight is played again with the same moves, but without the teacher. Every saved number must be what the game has at that moment. This shows that the teacher's playing ahead didn't change the fight or what was saved. They are played in the opposite order, so that something left over from the fight before would show too.
3. If there are recordings of a human in `data/<boss>/`, the dataset must look like them. They aren't used for training. A recording with an impossible value is left out, with a warning. The Corruption flag may differ in the Eye of Cthulhu's arena: Corruption had spread into it when some fights were recorded, and the dataset's world is as it was built.

The body and tail of worms, the Wall of Flesh's eyes and the Moon Lord's head are saved with a speed of 0, because the game moves them without one. A few others move differently from their speed at times, such as the Moon Lord's hands (`OWN_WAY` in `check.py`). All positions are right.

## Use it

You need Python 3.11 or newer with `model/` installed (`model/README.md`, Install), tModLoader and the .NET 8 SDK. The first command makes the world if there is none. Making datasets, the teacher's checks and `window` have only been tried on macOS. Run from the repo's root with the Python in `model/.venv`.

```
python headless/headless.py fight eater-of-worlds --fights 4                      # the teacher plays, nothing is saved
python headless/headless.py check eater-of-worlds                                 # after a change in mod/Teacher/
python headless/headless.py window all                                            # after a change in mod/: same fight with and without a window?
python headless/headless.py evaluate all --model model/checkpoints/NAME.pt        # 15 fights per boss, reports in evals/
python generator/generate.py eater-of-worlds --quick                              # small test of every step, keeps nothing
python generator/generate.py eater-of-worlds                                      # the dataset, takes hours
python model/train.py --output model/checkpoints/NAME.pt                          # the BC student, from all bosses in data-generated/
```

Each command builds the mod by itself. Up to 8 games run at once, each with about 1 GB of memory (`--at-once` in `headless.py`, `--workers` in `generate.py`). The check `leaks` needs up to 7 GB, so check one boss at a time. `window` opens the normal game for a few minutes and closes it by itself. Steam has to be running. Everything they need is in `.headless/`, so your own saves, mods and worlds are never touched. Only one command can run at a time, because they share that folder. A second one stops right away.

If a run of `generate.py` stops, the same command picks up where it left off, as long as the mod (without `mod/RL/`), the trainer, the world and tModLoader are the same as before. `data-generated/<boss>/run/run.json` records the settings, code version, recordings, and the wins and hits per minute of each batch. Two full runs differ a little, because GPU training isn't exactly repeatable.

## Results

### The teacher

Test fights, once playing its best, as for a dataset, and once with mistakes on purpose. The fights with mistakes were played on 2026-12-26 with 207 plans instead of 200, which made no difference in 22 repeated ones. So few fights only give a rough idea:

| Boss | Wins | Hits taken per minute | Wins with mistakes | Hits taken per minute with mistakes |
|---|---|---|---|---|
| Eye of Cthulhu | 2 of 2 | 0.0 | 8 of 8 | 1.1 |
| Eater of Worlds | 2 of 2 | 0.4 | 8 of 8 | 2.6 |
| Skeletron | 2 of 2 | 0.0 | 8 of 8 | 0.8 |
| Wall of Flesh | 2 of 2 | 0.5 | 24 of 24 | 4.9 |
| The Twins | 2 of 2 | 1.5 | 14 of 24 | 7.6 |
| The Destroyer | 2 of 2 | 6.8 | 7 of 8 | 10.6 |
| Skeletron Prime | 2 of 2 | 0.7 | 8 of 8 | 4.5 |
| Plantera | 2 of 2 | 0.0 | 8 of 8 | 3.3 |
| Golem | 2 of 2 | 1.6 | 8 of 8 | 9.4 |
| Lunatic Cultist | 2 of 2 | 1.6 | 24 of 24 | 4.9 |
| Moon Lord | 2 of 2 | 4.2 | 2 of 8 | 11.4 |

The Twins and the Moon Lord are the hardest. The penalty for not being able to shoot was added because of them: the teacher used to drift out of the arena, where hills blocked its shots. With mistakes on purpose it won 1 of 6 against The Twins and 0 of 6 against the Moon Lord before. Against the Moon Lord it still wins less than half, so its grades may not get a sub-student out of trouble there. The Twins are not far above half. `generate.py` can't notice this, because it only sees the teacher's clean fights.

### The BC students

15 fights each in the real game:

| Boss | Player | Wins | Hits taken per minute |
|---|---|---|---|
| Eater of Worlds | Best model trained on human recordings | 10 | 13.9 |
| Eater of Worlds | BC student `terrabot005` | 15 | 3.9 |
| Eater of Worlds | BC student `terrabot007` | 15 | 5.1 |
| Eye of Cthulhu | Best model trained on human recordings | 15 | 1.4 |
| Eye of Cthulhu | BC student `terrabot007` | 3 | 4.0 |

The human in the recordings took 7.0 hits per minute from the Eater of Worlds and 0.9 from the Eye of Cthulhu.

These BC students learned from an earlier version of this pipeline, where fights ran in a copy of the game's rules written in C. The one for the Eye of Cthulhu had walls that the real arena doesn't have, so `terrabot007` runs off the edge and falls.

## Limits of the teacher

The teacher only avoids penalties. It prefers places where it can shoot, but nothing rewards killing the boss faster. It looks just 2 seconds ahead and tries simple plans. A BC student that copies it picks up the same limits. Reinforcement learning (RL) could go past them, because it learns from winning and losing instead of from a teacher. It is in `rl/`, and starts from a good BC student, which is a better start than an untrained network.

## The format of the dataset

This section says what a dataset must look like. If the code and this section differ, one of them is wrong. `generator/tests/test_generator.py` fails if a field is added, removed or renamed without changing it here.

A dataset is a folder with one file per fight:

```
data-generated/
  eye-of-cthulhu/
    eye-of-cthulhu_teacher_0000.jsonl.gz     a fight that the teacher played, with its seed
    eye-of-cthulhu_student_10000.jsonl.gz    a fight that sub-student 1 played. Sub-student 2's start at 20000, and so on
    run/                                     how the dataset was made: run.json, the sub-students and their training logs
```

A file is text, compressed with gzip. Every line is one JSON object. The first line describes the fight, the last one says how it ended, and each line in between is one saved moment:

```
episode_meta
step
step
...
episode_summary
```

The examples are from a real fight, with line breaks added. Distances are in tiles, speeds in tiles per tick, and times in seconds unless it says ticks. There are 60 ticks in a second. x goes to the right and y goes down.

### First line: the fight

```json
{
  "record_type": "episode_meta", "schema_version": "v1.0", "episode_id": "eye-of-cthulhu_teacher_0001", "boss": "eye-of-cthulhu",
  "player_id": "player", "mod_version": "1.0", "world_id": "fb96a5e5-b6d5-435d-911b-e060c06d9d89",
  "world_seed": "terrabot_v1_seed001", "screen_width": 1920, "screen_height": 1080, "zoom": 1, "difficulty": "classic",
  "arena_id": "A", "auto_combat": true, "decision_cadence_ticks": 12, "loadout_id": "eye-of-cthulhu", "ai_play": false,
  "simulated": true,
  "grading": {"steps": 40, "half_life": 120, "too_close": 10, "too_far": 30, "distance": 10, "no_shot": 10, "change": 0.05}
}
```

| Field | Meaning |
|---|---|
| `record_type` | Which of the three kinds of line this is. Every line has it |
| `schema_version` | Version of this format |
| `episode_id` | The file's name: boss, who played, seed |
| `boss` | The boss |
| `player_id` | Always `player` |
| `mod_version` | Version of the mod |
| `world_id`, `world_seed` | The world the fight was in |
| `screen_width`, `screen_height`, `zoom` | How much of the world the screen would show |
| `difficulty` | Always `classic` |
| `arena_id` | The arena |
| `auto_combat` | Whether the mod aimed and shot. Always `true` |
| `decision_cadence_ticks` | Ticks between two saved moments. Always 12 |
| `loadout_id` | The boss whose loadout the player had |
| `ai_play` | Whether a sub-student played |
| `policy_checkpoint`, `policy_sha256`, `policy_temperature` | Only in a sub-student's fight: its file; the start of the file's hash; how freely it draws its moves from its odds |
| `simulated` | Always `true`. Recordings of a human don't have it |
| `grading` | The numbers the teacher graded with ("How a move is graded") |

### Lines in between: one saved moment

```json
{
  "record_type": "step",
  "tick": 2598,
  "observation": {
    "player": {
      "vel_x": -0.25900146, "vel_y": 0, "frac_tile_x": 0.3857422, "frac_tile_y": 0.6875, "hitbox_width": 1.25,
      "hitbox_height": 2.625, "is_grounded": true, "is_on_platform": false, "jump_time_remaining": 0, "prev_jump_held": false,
      "extra_jumps_available": 1, "has_aerial_flight": true, "flight_time_fraction": 1, "max_flight_time": 0.11666667,
      "max_move_speed": 0.375, "move_acceleration": 0.0055, "jump_capability": 4.696875, "gravity_modifier": 1, "hp_fraction": 1,
      "max_hp": 100, "defense": 14, "damage_reduction": 0, "has_knockback_immunity": false, "immunity_time_remaining": 0,
      "healing_cooldown": 0, "potion_healing_amount": 50, "net_regen_rate": 3, "dot_dps": 0, "dot_time_remaining": 0,
      "is_immobilized": false, "is_pulled": false, "controls_reversed": false, "lava_immunity_time": 0, "abs_x": 2233.3857,
      "abs_y": 204.6875, "raw_buff_ids": [87, 89], "raw_buff_times": [1, 1]
    },
    "combat": {
      "attack_damage": 11, "projectile_speed": 0.63125, "attack_cooldown": 0.41666666, "ready_to_attack": false,
      "selected_target_rel_x": 16.417236, "selected_target_rel_y": -12.3962555, "has_valid_target": true,
      "line_of_sight_to_target": true, "knockback": 2
    },
    "encounter": {
      "boss_encounter_type": "eye-of-cthulhu", "time_since_fight_started": 42.283333, "encounter_hp_fraction": 0.5928571,
      "has_encounter_hp": true
    },
    "environment": {
      "active_biome_flags": ["ZoneOverworldHeight"], "world_depth_layer": "surface", "is_daytime": false,
      "time_to_day_night_transition": 497.7
    },
    "entities": [
      {
        "rel_x": 16.417236, "rel_y": -12.3962555, "vel_x": -0.3148219, "vel_y": 3.7252903e-09, "hitbox_width": 6.25,
        "hitbox_height": 6.875, "damage": 15, "rotation": 0.9227944, "is_hostile": true, "is_selected_target": true,
        "entity_category": "boss", "entity_subtype": "npc:4", "hp_fraction": 0.5928571, "is_damageable": true,
        "individual_phase": "phase_1", "attack_state": "p1_hover", "attack_state_timer": 7.2, "entity_id": 2,
        "name": "Eye of Cthulhu", "raw_ai": [0, 0, 432, 109]
      }
    ],
    "terrain_33x33": "2222...1111"
  },
  "action_executed": 1,
  "action_source": "teacher",
  "auto_combat": true,
  "terminated": false,
  "truncated": false,
  "move_odds": [0.1037, 0.176, 0.0671, 0.0782, 0.176, 0.0524, 0.1037, 0.176, 0.0671],
  "moves": [1, 1, 1, 1]
}
```

`terrain_33x33` is shortened here. It really has 1,089 digits.

The Eye of Cthulhu is above the player, 16 tiles to the right, and the player runs left. Left, Left + Jump and Left + Drop got the best grade, 17.6% each.

| Field | Meaning |
|---|---|
| `tick` | The game's tick |
| `observation` | What the player could see at that tick, before it moved. See below |
| `action_executed` | The move that was played, 0 to 8 |
| `action_source` | Who played it: `teacher`, or `student` for a sub-student |
| `auto_combat` | Always `true` |
| `terminated` | `true` only in the last moment, if the fight ended with a win or a death |
| `truncated` | `true` only in the last moment, if the fight ended in another way |
| `move_odds` | The teacher's grades of the 9 moves as odds, in the order of the table below. They add up to 1, except for rounding. This is what the networks learn |
| `moves` | The moves of this decision and the next three, which weren't graded. The first one is `action_executed`. The last moment may have fewer |

| Number | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 |
|---|---|---|---|---|---|---|---|---|---|
| Move | Idle | Left | Right | Jump | Left + Jump | Right + Jump | Drop | Left + Drop | Right + Drop |

### The observation

A dataset has more than the network reads. `model/helpers/encoder.py` lists what it reads: 16 of the player's numbers, the entities and the terrain. No network may read the fields marked "not read". Those are only for checking, or would let it learn the fight by the clock.

`player`:

| Field | Meaning |
|---|---|
| `vel_x`, `vel_y` | Speed |
| `frac_tile_x`, `frac_tile_y` | Where in its tile the player's center is, 0 to 1 |
| `hitbox_width`, `hitbox_height` | Size |
| `is_grounded`, `is_on_platform` | Stands on something; stands on a platform |
| `jump_time_remaining` | How long the jump can still rise |
| `prev_jump_held` | Jump was held on the tick before |
| `extra_jumps_available` | Jumps in the air that are left |
| `has_aerial_flight`, `flight_time_fraction`, `max_flight_time` | Has wings or rocket boots; part of the flight time that is left, 0 to 1; flight time when full |
| `max_move_speed`, `move_acceleration` | Top speed; speed gained per tick |
| `jump_capability` | Height of a jump |
| `gravity_modifier` | 1 is normal gravity |
| `hp_fraction`, `max_hp` | Health left, 0 to 1; maximum health |
| `defense`, `damage_reduction` | Armor's defense; part of the damage that is taken off, 0 to 1 |
| `has_knockback_immunity`, `immunity_time_remaining` | Can't be pushed; how long the player can't be hit after a hit |
| `healing_cooldown`, `potion_healing_amount` | Time until the next potion; health a potion gives |
| `net_regen_rate` | Health regained per second |
| `dot_dps`, `dot_time_remaining` | Health lost per second to burning or poison; how long it lasts |
| `is_immobilized`, `is_pulled`, `controls_reversed` | Frozen or webbed; caught by the Wall of Flesh's tongue; confused |
| `lava_immunity_time` | How long lava does no harm |
| `abs_x`, `abs_y` | Position in the world. Not read |
| `raw_buff_ids`, `raw_buff_times` | The game's numbers of the active buffs; ticks left on each. Not read |

`combat`:

| Field | Meaning |
|---|---|
| `attack_damage`, `knockback` | Damage of a shot; how far it pushes |
| `projectile_speed` | Speed of a shot |
| `attack_cooldown`, `ready_to_attack` | Time until the next shot; whether it can shoot now |
| `selected_target_rel_x`, `selected_target_rel_y` | Where the enemy that auto-combat aims at is, from the player. 0 without one |
| `has_valid_target`, `line_of_sight_to_target` | Whether there is one; whether nothing is in between |

`encounter`:

| Field | Meaning |
|---|---|
| `boss_encounter_type` | The boss |
| `time_since_fight_started` | Not read |
| `encounter_hp_fraction` | Health left of the whole boss, 0 to 1 |
| `has_encounter_hp` | Whether that is known |

`environment`:

| Field | Meaning |
|---|---|
| `active_biome_flags` | The game's names of the biomes the player is in |
| `world_depth_layer` | `space`, `surface`, `underground`, `cavern` or `underworld` |
| `is_daytime` | Whether it is day |
| `time_to_day_night_transition` | Time until sunrise or sunset. Not read |

`entities` has every boss, part of a boss, minion and hostile shot, the nearest first:

| Field | Who has it | Meaning |
|---|---|---|
| `rel_x`, `rel_y` | All | Position of its center, from the player's |
| `vel_x`, `vel_y` | All | Speed |
| `hitbox_width`, `hitbox_height` | All | Size |
| `damage` | All | The game's number for its damage, before the player's defense |
| `rotation` | All | Angle in radians |
| `is_hostile` | All | Whether touching it hurts |
| `is_selected_target` | All | Whether auto-combat aims at it |
| `entity_category` | All | `boss`, `boss_part`, `minion`, `projectile` or `hazard` (a beam) |
| `entity_subtype` | All | `npc:` or `proj:` and the game's number for its type |
| `entity_id`, `name` | All | The game's slot; its name. Not read |
| `hp_fraction`, `is_damageable` | Bosses, parts, minions | Health left, 0 to 1; whether it can be hurt now |
| `raw_ai` | Bosses, parts, minions | The game's own 4 numbers for what it is doing. Not read |
| `individual_phase`, `attack_state`, `attack_state_timer` | Bosses, parts | Its phase; what it is doing; for how long already |
| `remaining_lifetime` | Shots | Time until it disappears |
| `collision_shape`, `beam_length`, `beam_thickness` | The Moon Lord's beam | Always `beam`; length; thickness |

`terrain_33x33` has the 33 x 33 tiles around the player, row by row from the top left. The player's center is in the middle tile. Each digit is one tile:

| Digit | 1 | 2 | 3 | 4 | 5 | 6 |
|---|---|---|---|---|---|---|
| Tile | Block | Empty | Platform | Water or honey | Block that hurts | Lava |

### Last line: how it ended

```json
{
  "record_type": "episode_summary", "outcome": "victory", "total_steps": 397, "duration_sec": 79.35, "player_died": false,
  "hits": 0
}
```

| Field | Meaning |
|---|---|
| `outcome` | `victory`, `player_death`, `boss_despawn` (the boss left) or `timeout` |
| `total_steps` | Number of saved moments |
| `duration_sec` | Length of the fight |
| `player_died` | Whether the player died, also if the boss died on the same tick |
| `hits` | Hits the player took |

### What must be true

`check.py` stops the run if one of these is not true:

- Every line is there, in this order, and the ticks go up by 12.
- No field is missing or not a number, except those marked "not read". The game itself can break a number, for example when Skeletron Prime spins to exactly where the player is and it divides by 0. Then the fight is thrown away and another one is played: its file gets the ending `.broken`, which no training reads. The run stops if a dataset loses more fights that way than a tenth of one batch.
- The 9 odds are there in every moment, none is below 0, and they add up to 1.
- In a teacher's fight, the move that was played has at least 80% of the best move's odds.
- `moves` fits `action_executed` and the ticks.
- No two fights are the same.
- The numbers fit each other and the moment after ("How the dataset is checked").

## Tests

The code for them is in two folders:

| File | Question | Run it with |
|---|---|---|
| `mod/Teacher/Tests/TeacherChecks.cs` | Are the teacher's grades right? | `headless.py check <boss>` |
| `mod/Teacher/Tests/LeakCheck.cs` | Does playing ahead leave something behind? Used by the check `leaks` | `headless.py check <boss>` |
| `mod/Teacher/Tests/WindowCheck.cs` | Is a fight without a window the same as in the normal game? | `headless.py window all` |
| `mod/Teacher/Tests/ReplayCheck.cs` | Is a saved fight what really happened? | Runs by itself at the end of `generate.py` |
| `generator/tests/test_generator.py` | Does each check of the dataset catch the fault it is there for? Is the format still the one in this README? Does a run stop when it should, and go on correctly? | `python generator/tests/test_generator.py` |

Two more need no code of their own. `headless.py fight <boss> --mistakes` counts how often the teacher wins when things go wrong, and `generate.py <boss> --quick` runs the whole pipeline in small. What `generate.py` checks in every run is under "How the dataset is checked".

Run `headless.py check` after a change in `mod/Teacher/`. It has four parts:

- `same` compares play-aheads with the whole game value by value, all through a fight. It fails if one differs. Only the Wall of Flesh and the Moon Lord may differ in 1 of 10, because of two known differences: the Wall of Flesh's death and a moment of the Moon Lord's arrival. Falling stars and the town's NPCs are left out.
- `exact` compares the grades with playing every plan to its end, all through a fight. It fails if one is wrong, or if there aren't exactly 200 plans. Like `same`, it also fails if the fight was over too soon to compare much.
- `leaks` compares the whole game before and after the teacher plans a move, in three phases of the fight. It fails if anything is left behind that isn't in the short list of harmless things in `LeakCheck.cs`, such as counters and dust.
- `grading` works out the grade of a whole plan with the formula above and compares it with the teacher's. It also compares the points for distance with the tables, and tests when the boss counts as impossible to shoot, and the health lost to falls and burning. It fails if one is wrong.

`headless.py window` tests whether a fight without a window is the same as in the normal game. The teacher plays one fight per boss without a window. Then the normal game opens and plays the same moves, and the player, the enemies and all shots must be the same on every tick. At the end it plays a fight with one wrong move in it, which must be noticed. It also fails if the boss doesn't come or doesn't stay. On 2026-12-26 all 11 fights were the same, 80,188 ticks in total. The test gives both sides the same dice, a fresh copy of the world and no town NPCs at the start. It also turns off the explosions around a beaten Moon Lord, which only a window shows.

## Add a boss

1. The mod needs a loadout for it (`mod/BossLoadouts.cs`) and an arena in the benchmark world.
2. Run `headless.py check <boss>`. New differences in `same` or `leaks` mean that a play-ahead gets something about this boss wrong.
3. Run `headless.py fight <boss>`. If the teacher doesn't win, find out what hits it. A boss with dashes or many shots may need other kinds of plans (`Family` in `Teacher.cs`).
4. Record a few fights with the mod if you can. Anyone can play them, and losses are fine. They let `generate.py` compare the dataset with a human's fights.
5. Run `generate.py <boss> --quick`, then without `--quick`.

All 11 bosses with a loadout pass the checks of step 2. The table under "Results" says how the teacher does.

## Files

| File | What it does |
|---|---|
| `generate.py` | Makes a dataset |
| `headless/headless.py` | Runs the game without a window: the fights, the teacher's checks and evaluations (`mod/README.md`, "Evaluation"). `window` compares it with the normal game |
| `check.py` | Looks for impossible values in the finished dataset, and compares it with the recordings |
| `fields.py` | Measures how much each field varies, for `check.py` |
| `tests/` | Tests for the files above (see "Tests"). Run them after a change here |
| `mod/Teacher/` | The teacher, and the game's side of `headless.py` |

## When it stops

| Message | What to do |
|---|---|
| The mod didn't start within 180 seconds | The log it names says why the mod didn't load. After a tModLoader update, the mod may need a fix |
| An arena isn't as it was built | The message says what is wrong with it. Put a copy of the original files back in `worlds/classic/`, or move that folder away, and the next command makes the world again |
| The world couldn't be made, or it didn't pass its checks | The log it names says why. After a tModLoader update, the mod may need a fix |
| The teacher won only so many fights | The boss may need other plans (`Family` in `Teacher.cs`). Changing the grading is the last resort ("Changing the standard") |
| A fight isn't the same without the teacher | The line above it names the first number that differs. Something in the game isn't put back after a play-ahead: `leaks` in `headless.py check` helps to find it (`Snapshot.cs`) |
| Something moves more times as far as its speed says, the boss's health doesn't end near 0, or another impossible value | Look at the fight it names. If the mod reads that number wrong, fix it (`mod/State/`) and start again. If the game itself does that, make an exception in `check.py` and run the same command to go on |
| WARNING, too few to compare | That enemy is rare, so the check says little about it. Compare it with the recordings by hand. This doesn't stop a run |
| The code, the game or the world changed during the run | Undo the change and run the same command to go on, or start again with another `--output` |
| The folder was made with another version | Expected after a change. Use another `--output`, or move the old folder away |
| A field never changes in the dataset, is missing, or is outside its range, or an enemy is hardly in it | The fights the game played differ from the recorded ones: look at the loadout, the arena, the time of day, or how long the fights last |
| A sub-student isn't much better than the last one | More `rounds` or `fights` in `RECIPE`, at the top of `generate.py` |

## Limits

- Classic difficulty, one fixed arena and loadout per boss.
- Making datasets has only been tested on macOS with Apple silicon.
