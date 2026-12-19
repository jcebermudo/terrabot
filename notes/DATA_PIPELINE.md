# Dataset and data pipeline

How fights are recorded, stored and batched for Phase 1 (behavioral cloning) and Phase 2 (corrective takeover). The raw logs also keep what Phase 3 (PPO) needs.

Feature names, order and units are in `OBSERVATION_SPACE.md`. Episode start and end are in `COMBAT_CONTROLLER.md`.

## 1. Two-stage storage

1. **Raw per-fight recordings (`.jsonl.gz`).** The C# side streams them line by line with `System.Text.Json` and `GZipStream`. There is one file per boss fight, and files are never overwritten. All values are in raw game units.
2. **Preprocessed training caches (`.npz`).** Python builds these offline from the `.jsonl.gz` files. It normalizes the values and packs them into NumPy arrays, with CSR-style entity offsets for fast loading. Rebuild them whenever normalization or features change.

### Directory layout

```text
data/
├── recordings/                      # Raw fights (.jsonl.gz), one folder per boss
│   ├── eye-of-cthulhu/
│   │   ├── eye-of-cthulhu_jc_20261219T143205Z_7f3a.jsonl.gz
│   │   └── ...
│   ├── eater-of-worlds/
│   ├── skeletron/
│   ├── wall-of-flesh/
│   ├── the-destroyer/
│   ├── the-twins/
│   ├── skeletron-prime/
│   ├── plantera/
│   ├── golem/
│   ├── lunatic-cultist/
│   └── moon-lord/
├── processed_v1/                    # Rebuildable .npz caches, same folders and file names
│   └── eye-of-cthulhu/
│       └── eye-of-cthulhu_jc_20261219T143205Z_7f3a.npz
└── splits/                          # Train/val/test lists, by whole fight
    └── eye-of-cthulhu_v1.json
```

The folder name is the boss's ID, the same value as `boss` in `episode_meta`. `data/` is not in git (see section 7).

Three versioned files define the format:

- `features.json`: the feature list in order, with each feature's normalization scale.
- `entity_subtypes.json`: maps entity keys such as `npc:4` to class indices, plus `UNKNOWN`.
- The token table: maps each entity feature to its `feature_id` and token type (number or category).

### Disk footprint

For a fight of about 2 minutes (about 2,400 steps at 20 Hz):

- Raw `.jsonl.gz`: about 400 to 600 KB.
- Processed `.npz`: about 4 to 5 MB.
- 100 fights: about 50 MB raw and about 450 MB processed, which fits in RAM.

## 2. Recording rules (C# / tModLoader)

### When to capture and when to act

Decision ticks are every 3rd tick. For decision tick $t$:

1. **Capture $s_t$ in `ModPlayer.PostUpdate` of tick $t - 1$.** This is the state right before tick $t$'s movement, and every stat has its final value for the tick. Don't read stats inside `SetControls`: values like `maxRunSpeed`, `wingTimeMax`, `lifeRegen` and `statDefense` are rebuilt every tick, and reading them there can catch them half reset.
2. **Pick the target in the same `PostUpdate`,** before the observation is written, so the target fields in $s_t$ are fresh.
3. **Apply $a_t$ in `ModPlayer.SetControls` on ticks $t$, $t+1$ and $t+2$.**

This keeps the order $s_t \rightarrow a_t \rightarrow s_{t+1}$, so $a_t$ can't leak into $s_t$.

### Snapping human input to the 9 actions

- A key counts for a decision if it is held on the decision tick, or was pressed at any point since the previous decision. Taps shorter than 3 ticks are not lost.
- Left and Right together count as neither.
- Jump and Down together count as Jump.
- The snapped action is held for all 3 ticks, exactly like an agent action.
- During demos and takeover, the combat controller owns the mouse and the Use button. The human only moves.

### Saving each recording

- **File name.** The file is named after its `episode_id`: `<boss>_<player_id>_<UTC start time>_<4 random hex digits>`, for example `eye-of-cthulhu_jc_20261219T143205Z_7f3a.jsonl.gz`. Names can't collide between people or between fights, so there are no counters to keep in sync.
- **Location.** The mod writes to `<recordings root>/data/recordings/<boss>/` and creates the folder if it's missing. The recordings root is a mod config setting, so each person can point it at their clone of the repo. `player_id` is a mod config setting too: a short handle, not a real name.
- **While recording.** The mod writes `episode_meta` on line 1, then one `step` line per decision, flushing periodically, to `<episode_id>.jsonl.gz.partial`.
- **When the fight ends.** The mod writes `episode_summary`, closes the file, and renames it to `<episode_id>.jsonl.gz`. A finished name means a complete recording. A `.partial` file left behind means the game crashed mid-fight.

## 3. Raw format (`.jsonl.gz`)

Each line is one compact JSON object. The `"record_type"` field says which kind. Keys match the feature names in `OBSERVATION_SPACE.md`.

### Line 1: `episode_meta`

Written once when the episode starts. `mod_version` is the mod's version plus its git commit. `world_id` is the world's unique ID (`Main.ActiveWorldFileData.UniqueId`), which stays the same across saves, unlike a hash of the `.wld` file. `arena_check` is the result of the arena audit run at episode start (see `COMBAT_CONTROLLER.md`). Screen size and zoom are logged for checking, since the combat controller is meant to ignore them (see `COMBAT_CONTROLLER.md`).

```json
{
  "record_type": "episode_meta",
  "schema_version": "v1.0",
  "episode_id": "eye-of-cthulhu_jc_20261219T143205Z_7f3a",
  "boss": "eye-of-cthulhu",
  "player_id": "jc",
  "mod_version": "0.4+a09c5f3",
  "world_id": "5c2e8f0a-41d3-4b7e-9a61-2f8d0c3e7b19",
  "arena_check": "passed",
  "screen_width": 1920,
  "screen_height": 1080,
  "zoom": 1.0,
  "difficulty": "classic",
  "arena_id": "A",
  "world_seed": "terrabot_v1_seed001",
  "rng_seed": 184467,
  "decision_cadence_ticks": 3,
  "combat_controller_version": "v1.0",
  "loadout_id": "pre_eoc_v1"
}
```

### Lines 2 to $T+1$: `step`

One line per decision: the observation $s_t$ in raw units, the executed action $a_t \in \{0..8\}$, who chose it (`"human"` or `"agent"`), and the raw reward events.

```json
{
  "record_type": "step",
  "tick": 120,
  "observation": {
    "player": {
      "abs_x": 2104.25,
      "abs_y": 312.00,
      "vel_x": 0.28,
      "vel_y": -0.41,
      "frac_tile_x": 0.25,
      "frac_tile_y": 0.00,
      "hitbox_width": 1.25,
      "hitbox_height": 2.625,
      "is_grounded": false,
      "is_on_platform": false,
      "jump_time_remaining": 0.12,
      "prev_jump_held": true,
      "extra_jumps_available": 1,
      "has_aerial_flight": false,
      "flight_time_fraction": 0.0,
      "max_flight_time": 0.0,
      "max_move_speed": 0.375,
      "move_acceleration": 0.015,
      "jump_capability": 6.27,
      "gravity_modifier": 1.0,
      "hp_fraction": 0.85,
      "max_hp": 200,
      "defense": 14,
      "damage_reduction": 0.0,
      "has_knockback_immunity": false,
      "immunity_time_remaining": 0.0,
      "healing_cooldown": 0.0,
      "potion_healing_amount": 50,
      "net_regen_rate": 1.5,
      "dot_dps": 0.0,
      "dot_time_remaining": 0.0,
      "is_immobilized": false,
      "is_pulled": false,
      "controls_reversed": false,
      "lava_immunity_time": 0.0,
      "raw_buff_ids": [87],
      "raw_buff_times": [2]
    },
    "combat": {
      "attack_damage": 18,
      "projectile_speed": 0.65,
      "effective_weapon_range": 45.0,
      "attack_cooldown": 0.12,
      "ready_to_attack": false,
      "selected_target_rel_x": 14.5,
      "selected_target_rel_y": -6.2,
      "has_valid_target": true,
      "line_of_sight_to_target": true
    },
    "encounter": {
      "boss_encounter_type": "eye-of-cthulhu",
      "time_since_fight_started": 2.0,
      "encounter_hp_fraction": 0.88,
      "has_encounter_hp": true
    },
    "environment": {
      "active_biome_flags": ["ZoneOverworldHeight"],
      "world_depth_layer": "surface",
      "is_daytime": false,
      "time_to_day_night_transition": 538.0
    },
    "entities": [
      {
        "entity_id": 0,
        "entity_category": "boss",
        "entity_subtype": "npc:4",
        "rel_x": 14.5,
        "rel_y": -6.2,
        "vel_x": -0.35,
        "vel_y": 0.18,
        "hp_fraction": 0.88,
        "hitbox_width": 6.25,
        "hitbox_height": 6.875,
        "damage": 15,
        "is_hostile": true,
        "is_damageable": true,
        "is_selected_target": true,
        "rotation": 2.74,
        "raw_ai": [0.0, 2.0, 35.0, 0.0]
      }
    ],
    "terrain_33x33": "222222222222222222222222222222222...111111111111"
  },
  "action_executed": 5,
  "action_source": "human",
  "reward_events": {
    "boss_damage_dealt": 36,
    "player_damage_taken": 0,
    "potion_used": false,
    "delta_time_sec": 0.05
  },
  "terminated": false,
  "truncated": false
}
```

- An entity only has the keys that apply to it (see the "Applies to" column in `OBSERVATION_SPACE.md`). A projectile has no `hp_fraction` or `is_damageable`.
- `terrain_33x33` is a flat ASCII string of 1,089 characters (33 × 33, row-major). Each character is a tile class ID from `1` to `6`, chosen by the priority rules in `OBSERVATION_SPACE.md`.
- `abs_x`, `abs_y`, `raw_buff_ids`, `raw_buff_times` and `raw_ai` are debug fields for replay checks and later feature experiments. They are not model inputs.

### Final line: `episode_summary`

Written once when the fight ends. The outcomes and how they map to `terminated` and `truncated` are in `COMBAT_CONTROLLER.md`.

```json
{
  "record_type": "episode_summary",
  "outcome": "victory",
  "total_steps": 2418,
  "duration_sec": 120.9,
  "total_damage_taken": 64,
  "potions_used": 1
}
```

## 4. Offline preprocessing (`.jsonl.gz` to `.npz`)

`scripts/preprocess_episodes.py` turns each raw fight into one `.npz` file, using the same normalization code as live inference.

1. **Fixed features (`fixed`).** Reads the fixed features in `features.json` order, normalizes them, and writes a `float32` vector of length $F$.
2. **Terrain (`terrain`).** Parses the 1,089-character string into a `(33, 33)` `uint8` array of class indices `0` to `5` (stored ID minus 1). It stays `uint8` on disk and is one-hot encoded to `(6, 33, 33)` on the fly in PyTorch, which uses 6× less memory.
3. **Entities (`entities`, `entity_present` and `entity_offsets`).**
   - Turns each entity into a `float32` row of length $D$, one column per entity feature. Number features are normalized. Category features (`entity_category`, `entity_subtype`, `individual_phase`, `attack_state`, `collision_shape`) are stored as class indices. Python computes `rotation_sin` and `rotation_cos` from `rotation`.
   - Writes a matching `bool` row in `entity_present`: true where the feature applies to that entity. Columns that don't apply hold `0` and are never turned into tokens.
   - Joins all entities from the fight into flat arrays of shape `(E, D)`, with no padding on disk.
   - Builds a CSR-style `entity_offsets` array of shape `(T + 1,)`. Step $t$'s entities are rows `offsets[t]` to `offsets[t + 1]`.
4. **Labels.** Stores `actions` (`int64`, `0` to `8`) and `is_human` (`bool`, true when `action_source == "human"`).
5. **Episode flags and events.** Keeps `terminated`, `truncated` and the raw reward events.

### `.npz` schema

For a fight of $T$ steps with $E$ entity instances in total:

| Key | Shape | Dtype | Description |
| --- | --- | --- | --- |
| `fixed` | `(T, F)` | `float32` | Normalized fixed features per step |
| `terrain` | `(T, 33, 33)` | `uint8` | Tile class indices `0` to `5` |
| `entities` | `(E, D)` | `float32` | Entity features (normalized numbers, class indices) |
| `entity_present` | `(E, D)` | `bool` | Which features apply to each entity |
| `entity_offsets` | `(T + 1,)` | `int32` | Where each step's entities start and end |
| `actions` | `(T,)` | `int64` | Movement action ID (`0` to `8`) |
| `is_human` | `(T,)` | `bool` | Keeps only human-controlled steps |
| `terminated` | `(T,)` | `bool` | Episode ended naturally |
| `truncated` | `(T,)` | `bool` | Episode was cut off |

## 5. Splitting, retrieval and batching (PyTorch)

### Episode-level splits (required)

At 20 Hz, neighboring frames are nearly identical, so splitting single frames at random would leak near-duplicates into validation. Split by fight instead.

- Split whole fight files into `train`, `val` and `test` lists in `data/splits/eye-of-cthulhu_v1.json` (for example 80%, 10% and 10% of fights).
- Inside the training `DataLoader`, shuffle single `(s_t, a_t)` frames freely across all training fights (`shuffle=True`).
- Never mix fights with different `schema_version`, `combat_controller_version`, `mod_version` or `world_id` values in one run. The preprocessor rejects any fight that doesn't match the run's values.

### Human-only filtering (Phases 1 and 2)

When building the PyTorch `Dataset` index:

- Go through the `.npz` files in the active split.
- Keep only the `(episode_idx, step_idx)` pairs where `is_human[step_idx]` is true.
- In Phase 2 this drops agent-controlled frames, so the model learns only from the human corrections.

### Single sample (`__getitem__`)

For a global index that points to `(ep, t)`:

```python
fixed_t   = ep["fixed"][t]                                      # (F,) float32
terrain_t = ep["terrain"][t]                                    # (33, 33) uint8 -> one-hot (6, 33, 33)
start, end = ep["entity_offsets"][t], ep["entity_offsets"][t+1]
ents_t    = ep["entities"][start:end]                           # (N_t, D) float32 (N_t may be 0)
present_t = ep["entity_present"][start:end]                     # (N_t, D) bool
action_t  = ep["actions"][t]                                    # scalar int64 in [0, 8]
```

### Batching (`collate_fn`)

`collate_fn` turns entities into tokens. For each entity, every column marked present becomes one token, with the `feature_id` and token type from the token table.

The entity count and the token count per entity both vary, so `collate_fn` pads entities to `N_max = max(1, max_i(N_i))` and tokens to `K_max`, the most tokens of any entity in the minibatch of size $B$:

| Batched tensor | Shape | Dtype | Notes |
| --- | --- | --- | --- |
| `fixed` | `(B, F)` | `float32` | Stacked directly |
| `terrain` | `(B, 6, 33, 33)` | `float32` | One-hot encoded from `uint8` |
| `feature_ids` | `(B, N_max, K_max)` | `int64` | Feature ID of each token |
| `token_values` | `(B, N_max, K_max)` | `float32` | The value of a number token. `0` for category tokens |
| `token_classes` | `(B, N_max, K_max)` | `int64` | The class index of a category token. `0` for number tokens |
| `feat_mask` | `(B, N_max, K_max)` | `float32` | `1.0` for real tokens, `0.0` for padding |
| `entity_mask` | `(B, N_max)` | `float32` | `1.0` for real entities, `0.0` for padding |
| `actions` | `(B,)` | `int64` | Movement label (`0` to `8`) for `nn.CrossEntropyLoss()` |

Because tokens are built here, changing the token layout means editing `collate_fn` and the token table, without rebuilding the `.npz` files.

## 6. Checks before training

Before training on a new batch of fights, run these checks on the `.npz` caches:

- **No NaNs or Infs.** Assert that `fixed` and `entities` are finite.
- **Action balance.** Print the count and share of each of the 9 actions. A missing action means a broken keybind. Idle, Left and Right will dominate, so track accuracy per action, and weight the loss by class if rare actions are ignored.
- **Zero-entity frames.** Check that `collate_fn` and the encoder handle `N_t == 0` without NaN gradients.
- **Scale check.** Count how often each normalized feature hits the `[-5, 5]` clip. Frequent clipping means its scale in `features.json` is wrong.
- **Replay.** Reset with the logged `rng_seed`, replay `action_executed` at 20 Hz, and confirm the trajectory matches the log. If boss AI turns out to draw from randomness other than `Main.rand`, limit this check to the player alone in an empty arena.

## 7. Recording with several people

Several people record on their own machines, then pool their fights.

### Same setup for everyone

- **One world file.** Everyone uses the same `terrabot_v1_seed001_classic.wld` and `.twld`, copied from one person, not regenerated. `world_id` in `episode_meta` confirms it.
- **No world saves while recording.** Killing a boss changes the world, and killing the Wall of Flesh turns it to Hardmode, which carves Hallow and evil stripes that can cut through the arenas. In recording mode the mod turns off world saving, so every session starts from the clean world.
- **Arena checked every episode.** Small changes outside the arenas (broken blocks, leaves) don't matter. A damaged arena does, and the boss button refuses to start until it passes the audit.
- **One mod build.** Everyone installs the same build. `mod_version` confirms it.
- **Screen size doesn't matter.** The combat controller checks a fixed-size box around the player instead of the real screen, so a bigger monitor or a different zoom doesn't change what it targets (see `COMBAT_CONTROLLER.md`).

### Pooling the recordings

Raw data stays out of git (`data/` is in `.gitignore`). The pooled `data/recordings/` lives in one shared folder, and fights get into it only through the intake script:

```sh
python3 scripts/ingest_recordings.py <folder with someone's recordings>
```

For each `.jsonl.gz` file it:

1. Rejects a file whose `episode_id` is already in the pool.
2. Flags a file that has no `episode_summary` and any leftover `.partial` file.
3. Flags a `world_id`, `mod_version`, `schema_version` or `combat_controller_version` that doesn't match the current setup, and any `arena_check` other than `passed`.
4. Copies accepted files into `data/recordings/<boss>/`.
5. Prints the number of fights per boss and per player.
