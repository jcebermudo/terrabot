# Recorded data

One CSV row per 4 game ticks (15 Hz). 326 columns, in this order: 70 numbers (state, actions, outcomes; `F4`,
invariant culture), then 256 tile codes (whole numbers). Files recorded before the tile grid have only the 70.

**Why this shape:** everything is relative to the player or arena and scaled to roughly -1..1, so a model sees a stable
input regardless of where the fight happens. Each row is (state, action, outcome) so we can train a world model
(predict next state from state + action) offline on human play before going live.

## How recording works (in plain words)

1. **You play, the mod watches.** Press **P** (or click **Record**) and fight the boss as normal. 15 times a second the mod takes a
   "snapshot" of the fight: where you are, where the boss and nearby attacks are, and what buttons you pressed in the last
   moment. Each snapshot becomes one row.
2. **Rows stay in memory while you fight,** so saving to disk never makes the game stutter.
3. **A fight is one "episode".** It ends when the boss dies, you die or the boss leaves. The last row of an episode has `done`
   set, so the data shows how it ended (win or loss). Then a new episode starts.
4. **Click Extract** to save everything to a CSV file in `TerrariaAI_Demos/`.

## How it helps training

The goal is an AI that can beat the boss. Learning that from scratch by trial and error would need thousands of lost fights.
Human demos give it a head start:

- **Learn the game's rules.** Each row says "in this situation, this action was taken, and this is what happened". The
  JEPA world model learns to predict what comes next from the current state and an action: how the boss moves, how attacks
  travel, how you move when you jump or dash. It learns this from real fights, not guesses.
- **Learn what good play looks like.** The actions are from a human who is winning (or learning to), so the AI can copy
  useful habits such as when to dodge and when to attack.
- **Learn what matters.** `boss_hp`, `player_hp` and `done` tell it which situations lead to progress and which to losing.

This is the pre-training step. Afterwards we connect the game to Python live over a socket, and the AI practices on its own,
starting from what it learned here instead of from nothing. More and better demos (more fights, clean wins) mean a better
starting point.

## Index

| Column | Meaning | Why |
|---|---|---|
| `episode_id` | Fight counter; goes up when recording starts or an episode ends | Keeps sequences separate so the model never learns across two fights |
| `step` | Row number within the episode, from 0 | Gives time order |

## State (59 floats)

**Player (10)**

| Column | Meaning | Why |
|---|---|---|
| `p_pos_x`, `p_pos_y` | Position relative to the arena center, divided by arena half-size (1600 x 900) | Where the player is in the arena, independent of world coordinates |
| `p_vel_x`, `p_vel_y` | Velocity / 15 | Momentum predicts where the player will be |
| `p_hp` | Life / max life | Survival pressure |
| `p_wing` | Wing time left / max | Whether flight is available |
| `p_dash_delay` | Dash cooldown / 30, clamped to -1..1 | Whether a dash is ready |
| `p_grounded` | 1 if Y velocity is 0, not mid-jump, and there is a solid tile or platform just below the feet | Whether jump is available |
| `p_immune` | 1 during invincibility frames | The player can't be hit, so dodging matters less |
| `p_weapon_ready` | 1 if not mid-swing | Whether the player can attack |

**Boss (9, all 0 if no boss)**

| Column | Meaning | Why |
|---|---|---|
| `b_dx`, `b_dy` | Boss position minus player position, / 1000 | Where to dodge or aim |
| `b_vx`, `b_vy` | Boss velocity / 20 | Predicts movement and dashes |
| `b_hp` | Life / max life | Fight progress |
| `b_ai0`, `b_ai1` | Boss AI values on a signed log scale: sign(x) * log(1+\|x\|) / log(1001), clamped to -1..1 (raw values are timers or counters that can reach hundreds) | Hints at the boss's current attack phase |
| `b_dir` | Facing direction (-1 or 1) | Which way attacks go |
| `b_visible` | 1 if nothing blocks the line from player to boss, 0 if blocks are in the way (the Eye burrowing, walls) | Shooting at a boss inside blocks only hits terrain. Added after the first 20 demos; files without it are skipped |

**Threats (8 slots x 5 floats = 40, nearest first, zero-padded)**

Hostile projectiles and non-boss hostile NPCs, sorted by distance to the player.

| Column | Meaning | Why |
|---|---|---|
| `t{i}_is_proj` | 1 = projectile, 0 = NPC | They behave differently |
| `t{i}_dx`, `t{i}_dy` | Position relative to the player, / 1000 | What to dodge and from which direction |
| `t{i}_vx`, `t{i}_vy` | Velocity / 20 | Where it is going |

## Actions (6 floats, latched over the 4-tick window)

| Column | Meaning | Why |
|---|---|---|
| `move_x` | -1 left, 1 right, 0 neither or both | The human's movement choice |
| `jump` | 1 if jump was held on any tick | Quick taps are kept |
| `dash` | -1 or 1 if a dash started (by facing), else 0 | Dash timing |
| `attack` | 1 if use-item was held on any tick | When the human attacks |
| `aim_dx`, `aim_dy` | Unit vector from player to mouse | Aim direction |

## Outcomes (3 raw values)

| Column | Meaning | Why |
|---|---|---|
| `boss_hp` | Boss life in HP (0 if none) | Real damage numbers for reward signals |
| `player_hp` | Player life in HP | Same, for damage taken |
| `done` | 0 ongoing, 1 boss defeated, -1 player died or boss despawned | Marks where an episode ends and whether it was a win. The boss counts as gone only when no boss NPC is left. Time spent dead is not recorded. |

## Tile grid (256 codes)

A 16x16 grid of tiles (16 px each) centered on the player, so the model can see the ground, walls and hazards nearby.
Columns `tile_r{row}_c{col}`, row 0 = top, col 0 = left. The player's tile is row 8, col 8 (16 is even, so it sits just
right of and below the exact middle). Recorded only; not yet part of the model's input.

| Code | Meaning | Examples |
|---|---|---|
| 1 | Safe solid | Dirt, stone, closed doors |
| 2 | Air | Empty, torches, grass, furniture you can't stand on, actuated blocks |
| 3 | Platform (stand on top, drop through) | Platforms, tables, workbenches |
| 4 | Water (safe liquid) | Water, honey, shimmer |
| 5 | Dangerous block | Spikes, hellstone, meteorite, thorns, cactus |
| 6 | Dangerous liquid | Lava |

When a cell is several at once, the first match wins: 5, 6, 3, 1, 4, 2.
The codes are categories, not amounts: give them to a model one-hot, never as one number.
