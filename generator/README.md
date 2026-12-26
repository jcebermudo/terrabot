# Generator

Makes the data that trains Terrabot to beat a boss. Making training examples with a program instead of collecting them from people is called synthetic data generation (SDG).

The game plays the fights by itself, without a window. No human plays, and nobody labels anything.

## Teacher and student

- The teacher is an algorithm. It tries exactly 200 plans in the game, 2 seconds ahead, and grades the 9 moves by how the plans turn out. It never trains.
- The student is a neural network (`model/`). It looks at the fight once and predicts the teacher's grades. It is what plays in the end.

The teacher needs to save, play ahead and rewind the game, which only works in the game without a window. The student doesn't, so it can play the normal game, and also bosses and arenas it has never seen.

The 9 moves are stand still, left or right, each with nothing, a jump or a drop. Aiming and shooting are not part of a move: the mod's auto-combat does both.

## How the pipeline works

`generate.py` makes the dataset for one boss with one command. It has 5 batches of fights. The teacher plays the first, and 4 students play one each. With the Eye of Cthulhu as an example:

| Batch | Who plays | Fights | Fights in the dataset afterwards |
|---|---|---|---|
| 1 | The teacher | 80 | 80 |
| 2 | Student 1, trained on those 80 | 80 | 160 |
| 3 | Student 2, trained on those 160 | 80 | 240 |
| 4 | Student 3, trained on those 240 | 80 | 320 |
| 5 | Student 4, trained on those 320 | 80 | 400 |

If the teacher wins less than half of its fights, the run stops there, because a student would learn to lose from it (`wins` in `RECIPE`).

Each student is a new network that starts from nothing. The teacher grades the moments of all 400 fights, also of those it doesn't play. Nothing is thrown away: lost fights stay in the dataset too.

Then the dataset is checked and saved in `data-generated/<boss>/`, and these 4 students have done their job. The final student trains on the whole dataset, together with those of the other bosses. It plays 15 fights against each boss (`headless.py evaluate`, or the mod's Evaluate button), and is kept if it beats the best model so far.

### How many fights, and how long

A boss with short fights gets more of them, so that every dataset has 100,000 to 250,000 moments (`FIGHTS` in `generate.py`):

| Boss | Teacher's fights | Students' fights | All fights | Saved moments | Time |
|---|---|---|---|---|---|
| Eye of Cthulhu | 80 | 4 x 80 | 400 | 170,000 | 20 minutes |
| Skeletron | 100 | 4 x 100 | 500 | 190,000 | 25 minutes |
| Plantera | 50 | 4 x 50 | 250 | 160,000 | 45 minutes |
| Golem | 80 | 4 x 80 | 400 | 190,000 | 55 minutes |
| The Twins | 50 | 4 x 50 | 250 | 120,000 | 1 h 5 min |
| Lunatic Cultist | 60 | 4 x 60 | 300 | 120,000 | 1 h 5 min |
| Wall of Flesh | 140 | 4 x 140 | 700 | 210,000 | 1 h 15 min |
| Skeletron Prime | 50 | 4 x 50 | 250 | 210,000 | 1 h 20 min |
| Eater of Worlds | 40 | 4 x 40 | 200 | 220,000 | 1 h 30 min |
| Moon Lord | 50 | 4 x 50 | 250 | 160,000 | 2 h 20 min |
| The Destroyer | 60 | 4 x 60 | 300 | 190,000 | 4 h 10 min |

The moments and times are estimates from the test fights under "Results", on an M5 Mac with 8 games at once. No whole run has been done yet. Training the 4 students comes on top; it took 13 and 23 minutes with the earlier pipeline.

The Destroyer is slow because the game moves its 82 parts and their probes one by one. If nobody needs the Mac meanwhile, `--workers 10` plays about 10% faster. More than that is slower.

### What happens to one moment

1. The teacher grades the 9 moves ("How a move is graded"). Say Right gets -0.1, Right + Jump -0.15, Idle -1.1, and the other six -5.1 or worse.
2. A move is played. In its own fights, the teacher plays the best one, here Right, and follows that plan until it grades again 0.2 seconds later. In a student's fight, the student plays what it chose itself, and the grades are only written down.
3. The grades become odds: `e ^ (-points worse than the best / 0.25)`, scaled to add up to 1. Here Right gets 54%, Right + Jump 45%, Idle 1%, and the others 0. Only the difference from the best move counts. If every move is bad, the least bad one is still the one to learn.
4. The moment is saved: what the player could see, and the odds.
5. A student trains on it. It gets what the player could see, gives its own odds for the 9 moves, and is corrected toward the teacher's. It goes through the whole dataset 12 times, and the final student 30 times. Each moment is also used flipped left to right.
6. In a fight, the student gets a moment it has never seen, gives its odds, and draws its move from them. It does that 20 times per second, without trying any plans.

In step 5 the trainer first raises the odds to the power of 8 (`TEACHER_SHARPNESS`), because a student that learns the saved odds as they are plays too loosely. In the example, Right becomes 83% and Right + Jump 17%. In general, the chance of a move compared with the best one:

| Points worse than the best move | 0 | 0.05 | 0.1 | 0.25 | 1 |
|---|---|---|---|---|---|
| Saved in the dataset | 100% | 82% | 67% | 37% | 2% |
| What the student learns | 100% | 20% | 4% | 0.03% | almost 0 |

### Why the student plays too

A student makes mistakes that the teacher doesn't, and gets into situations that the teacher's fights never show. When the student plays, those situations end up in the dataset, together with the teacher's grades for getting out of them. Its mistakes change as it improves, so one student isn't enough.

The teacher's own fights are as clean as it can play them. Showing what goes wrong is the students' job.

The teacher still has to know the way out of a bad situation, because the students learn it from its grades. `headless.py fight <boss> --mistakes` tests that: about once per second the teacher has to play a random move for a quarter of a second. Nothing is saved from these fights.

### What is saved

Each saved moment has what the player could see (health, speed, enemies, projectiles, the tiles around it), the move that was played, and the 9 odds (`move_odds`). The student learns the odds, not the move that was played. The files have the same format as the mod's recordings.

A decision is made every 3 ticks, 20 times per second. Only every 4th one is graded and saved, because neighbouring ones are nearly the same. The moves of all 4 are saved (`moves`), so that a fight can be played again.

The fights start at any time of day, unless the boss needs the night. The first graded moment comes 1 to 12 ticks after the boss, at random. Otherwise the saved moments of every fight would catch the boss's timers at the same points.

### How the dataset is checked

The dataset only counts as finished if it passes these checks. The first one also runs after every batch of fights, before a student trains on it:

1. Nothing in it may be impossible in a real fight. Every saved moment is compared with the ones around it. For example, everything must move as far as its speed says, the boss's health must go from full to nothing in a won fight, the player must stand on something when it is on the ground, and moves to the left must push to the left. All the rules are in `check.py`. No value that every fight changes may be stuck.
2. The first fight of each batch is played again with the same moves, but without the teacher. Every saved number must be what the game has at that moment. This shows that the teacher's playing ahead didn't change the fight or what was saved.
3. If there are recordings of a human in `data/<boss>/`, the dataset must look like them. They aren't used for training. A recording with an impossible value is left out, with a warning. The Corruption flag is left out: Corruption had spread into the Eye of Cthulhu's arena when it was recorded, and the dataset's world is as it was built.

The body and tail of worms, the Wall of Flesh's eyes and the Moon Lord's head are saved with a speed of 0, because the game moves them without one. A few others move differently from their speed at times, such as the Moon Lord's hands (`OWN_WAY` in `check.py`). All positions are right.

## How a move is graded

Every boss is graded the same way, with the same numbers. They are at the top of `mod/Teacher/Teacher.cs`.

1. The teacher makes 200 plans. A plan is what to do for the next 2 seconds: 40 decisions, or 120 ticks. 191 plans are always the same, such as "left for about half a second, then jump to the right". The other 9 go on with its last plan, one after each of the 9 moves.
2. It plays each plan ahead in the game and adds up the penalties.
3. A move gets the grade of the best plan that starts with it.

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

### Hits

Every hit in the plan counts, from enemies, projectiles and falls, and so does the health that burning or poison takes afterwards. The damage is the average for that attack, after defense. A hit that comes 2 seconds later costs half, because it is easier to still avoid. With 100 max health, for example:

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

At each decision, the teacher asks whether auto-combat could aim at any part of the boss. It can't when there are blocks in between or right next to the line, or when the boss is off the screen: more than 60 tiles to the side, or 33.75 above or below. Each such decision costs 0.25 points.

| Part of the 2 seconds without a shot | None | A quarter | Half | All |
|---|---|---|---|---|
| Points | 0 | 2.5 | 5 | 10 |

It isn't forbidden to hide. When the only other choice is a hit for 20 points, hiding for 10 is better.

When the boss is underground and no move can change that, every plan loses the same points, so the choice stays the same.

### Example

The Eye of Cthulhu is in its second form. One plan has these penalties:

| What happens | Points |
|---|---|
| A 16 health hit after 1 second | 11.3 |
| 5 tiles from the Eye of Cthulhu for half of the plan, 10 or more otherwise | 1.25 |
| Behind a wall for a quarter of the plan | 2.5 |
| 2 changes of move | 0.1 |
| Grade of the plan | -15.15 |

If another plan with the same first move gets -1.3, the move's grade is -1.3.

### Changing the standard

- Change the numbers in `mod/Teacher/Teacher.cs` and this section together, for every boss at once. `headless.py check` fails if the tables for distance or the rule for shooting don't fit the code.
- Don't mix datasets made with different grading. Every fight has the numbers it was graded with under `grading`, in its first line. Datasets from before 2026-12-25 don't have that, and their grades have no penalty for not being able to shoot.

## How the teacher plays ahead

`mod/Teacher/` does this, only when the game runs without a window. It saves the fight, plays a plan with the game's own code, puts the fight back, and goes on with the next plan. So the rules are always right, and a new boss needs no extra code.

- `Snapshot.cs` saves the player, the enemies and the projectiles, and puts them back.
- `Teacher.cs` has the plans and the grading. It only updates those three while it plays ahead, which takes 15 to 100 microseconds per tick. A whole game tick takes 300 to 500.
- `Headless.cs` runs the game without a window. During a plan, nothing else in the world may change: tiles, items, switches, deaths and loot are switched off.
- `Shortcuts.cs` skips work that can't change a grade, such as the player's looks and loops over empty slots.
- `HeadlessJobs.cs` has the fights and the checks below, and `LeakCheck.cs` belongs to one of them.

Plans that begin the same way share that part, and a plan stops as soon as it can't win any more. That skips about three quarters of the work and doesn't change a grade.

The teacher can't see the fight's future dice. It rolls its own. It doesn't foresee what is switched off, such as traps, or new falling stars.

`headless.py check` tests all this after a change in `mod/Teacher/`:

- `same` compares play-aheads with the whole game value by value, all through a fight. It fails if more than 1 in 10 differ. The known differences are the Wall of Flesh's death and a moment of the Moon Lord's arrival. Falling stars and the town's NPCs are left out.
- `exact` compares the grades with playing every plan to its end. It fails if one is wrong, or if there aren't exactly 200 plans. Like `same`, it also fails if the fight was over too soon to compare much.
- `leaks` lists everything in the game that a play-ahead didn't put back. The counters, dust and health bars in that list are harmless.
- `grading` compares the points for distance with the tables above. It also tests when the boss counts as impossible to shoot, and the health lost to falls and burning. It fails if one is wrong.

`headless.py window` tests whether a fight without a window is the same as in the normal game. The teacher plays one fight per boss without a window. Then the normal game opens and plays the same moves, and the player, the enemies and all shots must be the same on every tick. At the end it plays a fight with one wrong move in it, which must be noticed. On 2026-12-26 all 11 fights were the same, 80,188 ticks in total. The test gives both sides the same dice, a fresh copy of the world and no town NPCs at the start. It also turns off the explosions around a beaten Moon Lord, which only a window shows.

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

The Twins and the Moon Lord are the hardest. The penalty for not being able to shoot was added because of them: the teacher used to drift out of the arena, where hills blocked its shots. With mistakes on purpose it won 1 of 6 against The Twins and 0 of 6 against the Moon Lord before. Against the Moon Lord it still wins less than half, so its grades may not get a student out of trouble there. The Twins are not far above half. `generate.py` can't notice this, because it only sees the teacher's clean fights.

### The students

15 fights each in the real game:

| Boss | Player | Wins | Hits taken per minute |
|---|---|---|---|
| Eater of Worlds | Best model trained on human recordings | 10 | 13.9 |
| Eater of Worlds | Student `terrabot005` | 15 | 3.9 |
| Eater of Worlds | Student `terrabot007` | 15 | 5.1 |
| Eye of Cthulhu | Best model trained on human recordings | 15 | 1.4 |
| Eye of Cthulhu | Student `terrabot007` | 3 | 4.0 |

The human in the recordings took 7.0 hits per minute from the Eater of Worlds and 0.9 from the Eye of Cthulhu.

These students learned from an earlier version of this pipeline, where fights ran in a copy of the game's rules written in C. The one for the Eye of Cthulhu had walls that the real arena doesn't have, so `terrabot007` runs off the edge and falls. No student has been trained on fights from the real game yet.

## Limits of the teacher

The teacher only avoids penalties. It prefers places where it can shoot, but nothing rewards killing the boss faster. It looks just 2 seconds ahead and tries simple plans. A student that copies it picks up the same limits. Reinforcement learning (RL) could go past them, because it learns from winning and losing instead of from a teacher. It isn't built yet, and a good student is a better start for it than an untrained network.

## Use it

You need Python 3.11 or newer with `model/` installed (`model/README.md`, Install), tModLoader, the .NET 8 SDK, and the benchmark world in `worlds/classic/`. It has only been tried on macOS. Run from the repo's root with the Python in `model/.venv`.

```
python generator/headless.py fight eater-of-worlds --fights 4                     # the teacher plays, nothing is saved
python generator/headless.py check eater-of-worlds                                # after a change in mod/Teacher/
python generator/headless.py window all                                           # after a change in mod/: same fight with and without a window?
python generator/headless.py evaluate all --model model/checkpoints/NAME.pt       # 15 fights per boss, reports in evals/
python generator/generate.py eater-of-worlds --quick                              # small test of every step, keeps nothing
python generator/generate.py eater-of-worlds                                      # the dataset, takes hours
python model/train_behavioral_cloning.py --recordings data-generated/eater-of-worlds data-generated/eye-of-cthulhu --all-fights --output model/checkpoints/NAME.pt
```

Each command builds the mod by itself. Up to 8 games run at once, each with about 1 GB of memory (`--at-once` in `headless.py`, `--workers` in `generate.py`). The check `leaks` needs up to 7 GB, so check one boss at a time. `window` opens the normal game for a few minutes and closes it by itself. Steam has to be running. Everything they need is in `.headless/`, so your own saves, mods and worlds are never touched. Run one command at a time, because they share that folder.

If a run of `generate.py` stops, the same command picks up where it left off, as long as the mod, the trainer, the world and tModLoader are the same as before. `data-generated/<boss>/run/run.json` records the settings, code version, recordings, and the wins and hits per minute of each batch. Two full runs differ a little, because GPU training isn't exactly repeatable.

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
| `headless.py` | Runs the game without a window: the fights, the teacher's checks and evaluations (`mod/README.md`, "Evaluation"). `window` compares it with the normal game |
| `check.py` | Looks for impossible values in the finished dataset, and compares it with the recordings |
| `test_generator.py` | Tests that each check catches the fault it is there for. Run it after a change here |
| `mod/Teacher/` | The teacher, and the game's side of `headless.py` |

## When it stops

| Message | What to do |
|---|---|
| The mod didn't start within 180 seconds | The log it names says why the mod didn't load. After a tModLoader update, the mod may need a fix |
| The teacher won only so many fights | The boss may need other plans (`Family` in `Teacher.cs`). Changing the grading is the last resort ("Changing the standard") |
| A fight isn't the same without the teacher | The line above it names the first number that differs. Something in the game isn't put back after a play-ahead: `leaks` in `headless.py check` helps to find it (`Snapshot.cs`) |
| Something moves more times as far as its speed says, the boss's health doesn't end near 0, or another impossible value | Look at the fight it names. If the mod reads that number wrong, fix it (`mod/State/`) and start again. If the game itself does that, make an exception in `check.py` and run the same command to go on |
| WARNING, too few to compare | That enemy is rare, so the check says little about it. Compare it with the recordings by hand. This doesn't stop a run |
| The code, the game or the world changed during the run | Undo the change and run the same command to go on, or start again with another `--output` |
| The folder was made with another version | Expected after a change. Use another `--output`, or move the old folder away |
| A field never changes in the dataset, is missing, or is outside its range, or an enemy is hardly in it | The fights the game played differ from the recorded ones: look at the loadout, the arena, the time of day, or how long the fights last |
| The student isn't much better than the last one | More `rounds` or `fights` in `RECIPE`, at the top of `generate.py` |

## Limits

- Classic difficulty, one fixed arena and loadout per boss.
- Only macOS on Apple silicon has been tested.
