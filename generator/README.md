# Generator

Turns recorded boss fights into a better dataset for `model/`. It simulates the fight, lets models play in it, and has a planner rate every possible move. A model trained on those ratings learns to dodge better than the human it would otherwise copy. First result (Eater of Worlds, 15 fights in the game): 15 wins at 3.9 hits per minute, against 5 wins at 15.3 for a model trained on the recordings themselves. The human was hit 7.0 times per minute.

```
Terraria's code -> simulator <- checked against data/<boss>/
                       |
                   planner rates all 9 moves
                       |
                   simulated fights -> train a model
                       ^                     |
                       +-- the model plays --+      (repeat)
                       |
                   data-generated/<boss>/ -> model/
```

## Use it

Needs Python 3.11 or newer with `model/` installed (`model/README.md`, Install), and a C compiler (`cc`, or set `CC`). Run from the repo's root; `python` is the one in `model/.venv`.

```
python generator/generate.py eater-of-worlds --quick     # every step in small, 1 to 2 minutes, keeps nothing
python generator/generate.py eater-of-worlds             # the real dataset, about 40 minutes on an M-series Mac
python model/train_behavioral_cloning.py --recordings data-generated/eater-of-worlds data/eye-of-cthulhu --all-fights --output model/checkpoints/NAME.pt
python generator/evaluate.py eater-of-worlds model/checkpoints/NAME.pt
```

After a stop, the same command goes on where it was. Give the trainer either `data/<boss>` or `data-generated/<boss>` for a boss, not both. The result that counts is the mod's Evaluate button in the real game.

`data-generated/<boss>/run/run.json` has the recipe, the code version, the recordings used, the check results, and per batch the hits per minute and a hash of the data. The planner's batch has the same hash every time on one Mac. The model batches differ a little between full runs, because training on a GPU doesn't round the same way each time (short runs did match). So compare hits per minute there, not hashes.

## Files

| File | What it does |
|---|---|
| `generate.py` | The command: check, planner plays, rounds of training and playing, check |
| `check.py` | Simulator against recordings, dataset against recordings. Stops the run on a mismatch |
| `planner.py` | Rates the 9 moves by simulating about 490 plans over 2 seconds |
| `fights.py` | Plays one fight and saves it |
| `evaluate.py` | Lets finished models fight in the simulator |
| `arena.py` | Prints the arena as the recordings saw it, for a new boss |
| `game.py`, `player.h` | What every boss shares: arena, player, recorder format |
| `bosses/<boss>/` | One boss: `sim.c` (rules), `sim.py` (recording to simulator and back), `recipe.toml` (settings) |

## Add a boss

The work is the simulator. Everything else is shared. `bosses/eater_of_worlds/` is the example to follow.

**1. Record about 5 fights** with the mod, into `data/<boss>/`. Wins and losses both work. Together they must show every phase and attack, up to the end of the fight. More fights give more starting points; the Eater used 25.

**2. Read the game's rules.** Decompile the classes you need from your own copy of the game, outside this repo. The output is Terraria's copyrighted code: never commit it. This needs the .NET SDK.

```
dotnet tool install ilspycmd --version 11.3.0.10298 --tool-path ./ilspy
DOTNET_ROLL_FORWARD=Major ./ilspy/ilspycmd -t Terraria.NPC "<Steam>/steamapps/common/tModLoader/tModLoader.dll" > NPC.cs
```

If it can't find .NET, also set `DOTNET_ROOT` to the folder `dotnet` is in. Delete the `//IL_` comment lines first; they make the files hard to read.

- `Terraria.NPC` has every enemy: stats in `SetDefaults`, behavior in `VanillaAI_Inner`. Search there for `aiStyle == N`, with the boss's `aiStyle` from `SetDefaults`. The code is either right there (Eye of Cthulhu) or in the `AI_...` function it calls (Eater of Worlds: `AI_006_Worms`).
- `UpdateNPC_Inner` is an enemy's whole tick: the AI, gravity unless `noGravity`, a horizontal speed under 0.005 becomes 0, then the move, with tile collisions unless `noTileCollide`. Both flags are set in `SetDefaults`.
- `Terraria.Player` has movement, `Update_NPCCollision` and `Hurt`. `Terraria.Projectile` has attacks that fly.
- Local variables have no names, so work out each one from how it is used. Follow only the Classic difficulty branches (`Main.expertMode` and `Main.masterMode` are false).

The mod already decodes part of this. `mod/State/Bosses/<Boss>State.cs` says which `ai[]` values mean which phase and attack, and `mod/State/Features/*.cs` is the exact list of recorded fields.

**3. Copy a boss folder.** Copy `bosses/eater_of_worlds/` to `bosses/<boss_with_underscores>/` and empty the `[simulator]` table in its `recipe.toml`.

**4. Write `sim.py` and `sim.c`.** `SimFight` in `game.py` lists what they need. Work in this order, and run `python generator/check.py <boss>` after each step. It compares two things: the same moment, before anything moves, and the result after replaying 1 second of recorded moves.

1. The arena. `python generator/arena.py <boss>` prints it in world tiles. Which boss fights where is in `mod/Benchmark/BenchmarkArenas.cs`.
2. `read_enemies` and `enemies`, with empty `world_tick` and `grade_plans`. All "same moment" fields should pass. Minions have no phase or attack fields.
3. The player in `world_tick`: immunity, `heal`, `player_speed`, `player_move`, in the order of the Eater's `sim.c`. `replay.player.position` should pass except in replays with hits. `player.h` has the movement of the "early" accessories; the loadouts are in `mod/BossLoadouts.cs`, and other accessories have other numbers. The enemy fields after a replay count only when the player is in the right place, so do this before the enemies.
4. The enemies' movement, one type at a time. The game moves the player first, then enemies by id, then projectiles, and the mod records after all of that. `attack_state_timer` is the mod's own count of ticks since `attack_state` changed.
5. Contact, projectiles and knockback (`hurt` in `player.h`). `replay.hits` counts only replays with a hit in the recording or the simulation.
6. The player's shots, so the boss loses health. Fit their damage to how fast its health falls in the recordings.

The check can't see three things: the player's shots (not recorded, so replays have none), changes that lost health causes during a replay, and enemies that appear or die (those replays are skipped). Compare these by hand, for example how often minions appear per minute.

`grade_plans` plays the planner's plans. Start with this version, which is right for any boss once you write `gap`, the distance in pixels from the player's hitbox to the nearest thing that hurts. The Eater's own version plays 8 plans side by side and is 8 times faster.

```c
void grade_plans(const World *now, const Arena *a, const uint8_t *plans, int count, int steps, float wanted, float half_life,
                 float *out) {
    for (int i = 0; i < count; i++) {
        World w = *now;
        float cost = 0, close = 0, first_hit = steps * 3;
        for (int t = 0; t < steps * 3; t++) {
            int hits = w.p.hits, damage = w.p.damage;
            float near = w.p.immune > 1 ? 0 : 1 - fmaxf(gap(&w), 0) / 16 / wanted;
            if (near > 0) close += near * near;
            world_tick(&w, a, plans[i * steps + t / 3], 0);
            if (w.p.hits > hits) {
                cost += (w.p.damage - damage) * exp2f(-t / half_life);
                if (first_hit == steps * 3) first_hit = t;
            }
        }
        out[i * 3] = cost; out[i * 3 + 1] = close / (steps * 3); out[i * 3 + 2] = first_hit;
    }
}
```

**5. Run** `generate.py <boss> --quick`, then the real run.

**6. Compare with the game.** Evaluate the model in the simulator and with the mod's Evaluate button. Hits per minute and fight length should be close (Eater: 4.0 and 219 s simulated, 3.9 and 224 s in the game). If the game is much worse, the simulator is missing something the check doesn't cover.

## When it stops

| Message | What to do |
|---|---|
| The simulator doesn't match the recordings | Find the rule behind the field it names. Don't lower the pass mark. A field that can't match goes into the recipe's `[simulator]` table with its reason |
| The planner is hit as often as the human | The boss may need other plans (`plan_family` in `planner.py`) or settings (`[planner]` in the recipe) |
| A field never changes in the dataset, or is outside its range | The simulator leaves out something the model reads. Add it in `sim.py` or `game.py` |
| The folder was made with other code, recordings or settings | Expected after a change. Use another `--output`, or move the old folder away |
| The model isn't much better than the last one | More `rounds` or `fights` in the recipe |

## Limits

- The planner only minimizes damage. Nothing rewards killing the boss faster.
- Classic difficulty, one fixed arena and loadout per boss.
- Windows has no `cc` by default; WSL should work. Only macOS on Apple silicon has been tested.
