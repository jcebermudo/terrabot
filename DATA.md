# Recorded data

One CSV row per 4 game ticks (15 Hz). 69 columns, in this order. Values are `F4`, invariant culture.

**Why this shape:** everything is relative to the player or arena and scaled to roughly -1..1, so a model sees a stable
input regardless of where the fight happens. Each row is (state, action, outcome) so we can train a world model
(predict next state from state + action) offline on human play before going live.

## Index

| Column | Meaning | Why |
|---|---|---|
| `episode_id` | Fight counter; goes up when recording starts or an episode ends | Keeps sequences separate so the model never learns across two fights |
| `step` | Row number within the episode, from 0 | Gives time order |

## State (58 floats)

**Player (10)**

| Column | Meaning | Why |
|---|---|---|
| `p_pos_x`, `p_pos_y` | Position relative to the arena center, divided by arena half-size (1600 x 900) | Where the player is in the arena, independent of world coordinates |
| `p_vel_x`, `p_vel_y` | Velocity / 15 | Momentum predicts where the player will be |
| `p_hp` | Life / max life | Survival pressure |
| `p_wing` | Wing time left / max | Whether flight is available |
| `p_dash_delay` | Dash cooldown / 30, clamped to -1..1 | Whether a dash is ready |
| `p_grounded` | 1 if Y velocity is 0 | Whether jump is available |
| `p_immune` | 1 during invincibility frames | The player can't be hit, so dodging matters less |
| `p_weapon_ready` | 1 if not mid-swing | Whether the player can attack |

**Boss (8, all 0 if no boss)**

| Column | Meaning | Why |
|---|---|---|
| `b_dx`, `b_dy` | Boss position minus player position, / 1000 | Where to dodge or aim |
| `b_vx`, `b_vy` | Boss velocity / 20 | Predicts movement and dashes |
| `b_hp` | Life / max life | Fight progress |
| `b_ai0`, `b_ai1` | Raw AI state values | Hints at the boss's current attack phase |
| `b_dir` | Facing direction (-1 or 1) | Which way attacks go |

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
| `done` | 0 ongoing, 1 boss defeated, -1 player died or boss despawned | Marks where an episode ends and whether it was a win |
