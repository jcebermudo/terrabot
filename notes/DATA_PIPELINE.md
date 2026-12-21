# Dataset and data pipeline

How fights are recorded, stored and batched for Phase 1 (behavioral cloning) and Phase 2 (corrective takeover). Phase 3 (PPO) collects its own fights online and does not train on these recordings.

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
└── processed_v1/                    # Rebuildable .npz caches, same folders and file names
    └── eye-of-cthulhu/
        └── eye-of-cthulhu_jc_20261219T143205Z_7f3a.npz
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

1. **Capture $s_t$ in `ModSystem.PostUpdateEverything` at the end of the update before tick $t$.** In each update the game runs the player hooks first, then raises its tick counter, then updates the NPCs and runs `PostUpdateNPCs` (where the boss tracker runs) and `PostUpdateEverything`. So at this point the player, the NPCs and the decoded boss states all have their final values for the update, and the next `SetControls` sees the same counter value. The mod captures when `Main.GameUpdateCount % 3 == 0`. (A player `PostUpdate` would be too early: the NPCs haven't moved yet.) Don't read stats inside `SetControls`: values like `maxRunSpeed`, `wingTimeMax`, `lifeRegen` and `statDefense` are rebuilt every tick, and reading them there can catch them half reset.
2. **Pick the target during the same capture,** before the observation is written, so the target fields in $s_t$ are fresh.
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
- **Location.** The mod writes to `<recording path>/<boss>/` and creates the folder if it's missing. The recording path is a mod config setting, so each person can point it at `data/recordings/` in their clone of the repo. `player_id` is a mod config setting too: a short handle, not a real name.
- **While recording.** The mod writes `episode_meta` on line 1, then one `step` line per decision, flushing periodically, to `<episode_id>.jsonl.gz.partial`.
- **When the fight ends.** The mod writes `episode_summary`, closes the file, and renames it to `<episode_id>.jsonl.gz`. A finished name means a complete recording. A `.partial` file left behind means the game crashed mid-fight.

## 3. Raw format (`.jsonl.gz`)

Each line is one compact JSON object. The `"record_type"` field says which kind. Keys match the feature names in `OBSERVATION_SPACE.md`.

### Line 1: `episode_meta`

Written once when the episode starts. `mod_version` is the mod's version from `build.txt`. Bump it whenever the combat controller or the recorded features change, since it is the only record of which code played. `world_id` is the world's unique ID (`Main.ActiveWorldFileData.UniqueId`), which stays the same across saves, unlike a hash of the `.wld` file. `arena_id` is the saved arena the player stood in when the fight started, or `null` if none. `auto_combat` says whether auto-combat was on, because a fight where the human aimed is different data. Screen size and zoom are logged for checking, since the combat controller is meant to ignore them (see `COMBAT_CONTROLLER.md`). `ai_play` says whether AI play was on when the fight started. When it was, `policy_checkpoint` (the model file's name), `policy_sha256` (the first 16 hex digits of the file's SHA-256, since a retrain overwrites the same name) and `policy_temperature` (Move Randomness) say which model played (`TAKEOVER_NOTES.md`). Recordings from before these fields stay valid.

```json
{
  "record_type": "episode_meta",
  "schema_version": "v1.0",
  "episode_id": "eye-of-cthulhu_jc_20261219T143205Z_7f3a",
  "boss": "eye-of-cthulhu",
  "player_id": "jc",
  "mod_version": "0.4",
  "world_id": "5c2e8f0a-41d3-4b7e-9a61-2f8d0c3e7b19",
  "screen_width": 1920,
  "screen_height": 1080,
  "zoom": 1.0,
  "difficulty": "classic",
  "arena_id": "A",
  "world_seed": "terrabot_v1_seed001",
  "decision_cadence_ticks": 3,
  "auto_combat": true,
  "loadout_id": "eye-of-cthulhu"
}
```

### Lines 2 to $T+1$: `step`

One line per decision: the observation $s_t$ in raw units, the executed action $a_t \in \{0..8\}$, and who chose it (`"human"` or `"agent"`).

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
      "knockback": 2.0,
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
  "auto_combat": true,
  "terminated": false,
  "truncated": false
}
```

- An entity only has the keys that apply to it (see the "Applies to" column in `OBSERVATION_SPACE.md`). A projectile has no `hp_fraction` or `is_damageable`.
- `terrain_33x33` is a flat ASCII string of 1,089 characters (33 × 33, row-major). Each character is a tile class ID from `1` to `6`, chosen by the priority rules in `OBSERVATION_SPACE.md`.
- There are no reward events. Imitation learning doesn't use them. Damage dealt and taken can be rebuilt from the change in `encounter_hp_fraction` and `hp_fraction` between steps, and a potion use from Potion Sickness appearing in `raw_buff_ids`.
- `action_from_tick` appears only on `agent` steps (AI play): the tick of the observation the policy's move answered. The reply arrives after the step starts, so it is usually an earlier step's `tick`; the move itself is locked in for the step's 3 ticks like a human's. `-1` means the idle fallback (no reply yet, or Python stopped). Phase 2 uses it to pair each agent move with the state it was chosen from.
- `agent_action` appears only on `human` steps taken over from AI play (Phase 2): the move the policy wanted on that step, `0` to `8`. It is left out when the policy had no answer yet. Training doesn't use it.
- `auto_combat` is whether auto-combat was on for this step. The meta line's `auto_combat` is the setting when the fight started; training doesn't learn from steps recorded after it was switched, since they are different data.
- `abs_x`, `abs_y`, `raw_buff_ids`, `raw_buff_times` and `raw_ai` are debug fields for checking recordings and for later feature experiments. They are not model inputs.

### Final line: `episode_summary`

Written once when the fight ends. The outcomes and how they map to `terminated` and `truncated` are in `COMBAT_CONTROLLER.md`. `player_died` is true when the player died, including a `victory` where the player died on the same tick the boss did.

```json
{
  "record_type": "episode_summary",
  "outcome": "victory",
  "total_steps": 2418,
  "duration_sec": 120.9,
  "player_died": false,
  "weapons_used": ["GoldBow"],
  "timing_errors": 0
}
```

`weapons_used` lists every damaging item used in the fight, by internal item name (the same in every game language; recordings made before this used the English display name, such as `Gold Bow`), so a fight won with the loadout's backup Zenith can be filtered out. `train_behavioral_cloning.py` skips those fights unless given `--keep-zenith`. `timing_errors` counts steps that weren't exactly 3 ticks after the one before. A clean fight has 0.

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
5. **Episode flags.** Keeps `terminated` and `truncated`.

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

## 5. Loading data for training (PyTorch)

### Splitting fights into train, validation and test

The model learns by copying the recorded moves. A score measured on the same fights it trained on only shows how well it memorized them. To see whether it can dodge in fights it hasn't seen, some fights are held back:

| Split | Share | Used for |
| --- | --- | --- |
| `train` | 80% | The only fights the model learns from. |
| `val` | 20% | Measured during training to see whether the model is improving on unseen fights or only memorizing, to pick settings, and to decide when to stop. |

There is no separate test split. With a few dozen fights, a 10% test split held 0 to 3 fights and nothing read it, so those fights now go to `val`. Bring one back once there are enough fights for a final score that is not tuned to the validation fights.

Split whole fights, never single frames. Frames are only 1/20 of a second apart, so neighboring frames are nearly identical. If one fight had frames in both `train` and `val`, the model would be measured on near-copies of frames it trained on, and its score would look better than it is.

Each fight's split is decided by its `episode_id`, so there is no list file to keep:

```python
h = int(hashlib.sha256(episode_id.encode()).hexdigest(), 16) % 10
split = "train" if h < 8 else "val"
```

- The same fight always lands in the same split, for everyone and on every machine. Scores from different runs and different people are measured on the same fights.
- New fights get a split automatically, and old fights never move.
- During training, frames from all `train` fights are shuffled together (`shuffle=True` in the `DataLoader`). That's safe because each fight is in only one split.
- A training run uses only fights with the same `schema_version`, `mod_version`, `world_id` and `auto_combat`. The preprocessor rejects any fight that doesn't match.

### Keeping only human frames (Phases 1 and 2)

In these phases the model learns by copying what a human did, so it trains only on frames where the human chose the action. When building the list of training frames (the `Dataset` index):

- Go through the `.npz` files of the fights in the split being loaded.
- Keep each `(episode_idx, step_idx)` pair where `is_human[step_idx]` is true.
- In Phase 1 every frame is human. In Phase 2 this drops the frames where the agent was in control, so only the human corrections are kept.

### Reading one frame (`__getitem__`)

`__getitem__` is the function PyTorch calls to fetch one training example. Given a fight `ep` and a step `t`, it reads:

```python
fixed_t   = ep["fixed"][t]                                      # (F,) float32
terrain_t = ep["terrain"][t]                                    # (33, 33) uint8 -> one-hot (6, 33, 33)
start, end = ep["entity_offsets"][t], ep["entity_offsets"][t+1]
ents_t    = ep["entities"][start:end]                           # (N_t, D) float32 (N_t may be 0)
present_t = ep["entity_present"][start:end]                     # (N_t, D) bool
action_t  = ep["actions"][t]                                    # scalar int64 in [0, 8]
```

Step `t`'s entities are the rows from `entity_offsets[t]` up to `entity_offsets[t+1]`. When the two numbers are equal, the frame has no entities.

### Building a batch (`collate_fn`)

PyTorch trains on a batch of $B$ frames at once, stacked into rectangular tensors. `collate_fn` is the function that combines single frames into a batch. Fixed features and terrain stack directly, because every frame has the same size. Entities need three extra steps, because frames have different numbers of entities and entities have different numbers of tokens:

1. **Turn entities into tokens.** Each feature marked present in `entity_present` becomes one token, with its `feature_id` and type (number or category) from the token table.
2. **Pad to one size.** Each frame gets empty entity slots up to `N_max`, the most entities of any frame in the batch (at least 1). Each entity gets empty token slots up to `K_max`, the most tokens of any entity in the batch.
3. **Mark what's real.** Two masks mark real slots with `1.0` and padding with `0.0`, so the encoder ignores the padding.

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

The token layout is decided by `collate_fn` and the token table, so changing it doesn't require rebuilding the `.npz` files.

## 6. Checks before training

Run these on the `.npz` files before training on a new batch of fights:

- **No broken numbers.** Every value in `fixed` and `entities` must be a real number, not NaN ("not a number") or infinity. A single NaN spreads through the math and breaks training.
- **Action balance.** Count how often each of the 9 actions appears. An action that never appears means a broken keybind. Idle, Left and Right will be the most common, so track accuracy for each action separately. If the model ignores rare actions, give them more weight in the loss.
- **Frames with no entities.** Check that a frame with zero entities goes through `collate_fn` and the encoder without producing NaN gradients.
- **Scales.** Count how often each normalized feature gets clipped at -5 or 5. A feature that is clipped often has a scale in `features.json` that is too small.

## 7. Recording with several people

Everyone records on their own computer, and the fights are then pooled in one place.

### Same setup for everyone

Recordings from different people can only be mixed if everyone's game is set up the same way.

- **Same world.** Everyone uses the same `terrabot_v1_seed001_classic.wld` and `.twld`, copied from one person, not regenerated. `world_id` in `episode_meta` proves it.
- **Same mod build.** Everyone installs the same build. `mod_version` proves it.
- **World saving off while recording.** Killing a boss changes the world. Killing the Wall of Flesh turns it to Hardmode, which carves Hallow and evil stripes that can cut through the arenas. With saving off, every session starts from the clean world.
- **Arena checked before each fight.** The boss button runs the arena audit and won't start if the arena is damaged. Changes outside the arenas, like broken blocks or leaves, don't matter.
- **Screen size doesn't matter.** The combat controller looks at a fixed-size box around the player instead of the real screen, so a bigger monitor or a different zoom doesn't change what it targets (see `COMBAT_CONTROLLER.md`).

### Pooling the recordings

Recordings stay out of git (`data/` is in `.gitignore`). The pooled `data/recordings/` lives in one shared folder, and fights only get in through the intake script:

```sh
python3 scripts/ingest_recordings.py <folder with someone's recordings>
```

For each `.jsonl.gz` file, the script:

1. Rejects it if its `episode_id` is already in the pool.
2. Flags it if it has no `episode_summary`, and flags any leftover `.partial` file.
3. Flags it if its `world_id`, `mod_version` or `schema_version` doesn't match the current setup.
4. Copies accepted files into `data/recordings/<boss>/`.

When it's done, it prints how many fights there are per boss and per player.
