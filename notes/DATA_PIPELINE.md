# Dataset and data pipeline (v1.0)

This note defines the data pipeline for the supervised phases (Phase 1 behavioral cloning and Phase 2 corrective human takeover). It also keeps all the raw event data that Phase 3 PPO and offline analysis need.

## 1. Two-stage storage

Raw recordings stay permanent and human-readable, separate from any model-specific tensor layout.

1. **Raw per-fight recordings (`.jsonl.gz`).** The C# side streams them line by line with `System.Text.Json` and `GZipStream`. There is one self-contained file per boss fight, and files are never overwritten.
2. **Preprocessed training caches (`.npz`).** Python builds these offline from the `.jsonl.gz` files into dense NumPy arrays, with CSR-style ragged entity offsets for fast PyTorch loading. They can be regenerated whenever normalization, features or the entity encoder format change.

### Directory layout

```text
data/
├── raw/                             # Immutable C# recordings (1 file per fight)
│   └── eye_of_cthulhu/
│       ├── eoc_001.jsonl.gz
│       ├── eoc_002.jsonl.gz
│       └── ...
├── processed_v1/                    # Regeneratable NumPy caches (1 file per fight)
│   └── eye_of_cthulhu/
│       ├── eoc_001.npz
│       ├── eoc_002.npz
│       └── ...
└── splits/                          # Episode-level train/val/test manifests
    └── eoc_v1_split.json
```

### Disk footprint

For a fight of about 2 minutes (about 2,400 steps at 20 Hz):

- Raw `.jsonl.gz`: about 400 to 600 KB.
- Processed `.npz`: about 4 to 5 MB.
- 100 full fights: about 50 MB raw and about 450 MB processed, which fits in RAM.

## 2. Recording rules (C# / tModLoader)

The recorder runs inside `ModPlayer.SetControls()` and must hold three invariants. Each one prevents a subtle imitation-learning bug.

1. **Strict causal alignment ($s_t \rightarrow a_t \rightarrow s_{t+1}$).**
   - Capture the observation $s_t$ before movement physics runs on decision tick $t$.
   - Then capture the movement action $a_t$ and apply it for ticks $t$, $t+1$ and $t+2$.
   - Never read player velocity or position after movement runs for step $t$. If you do, the effect of $a_t$ leaks into $s_t$.
2. **20 Hz input parity.**
   - Terraria runs at 60 ticks per second and Terrabot acts at 20 Hz (one decision per 3 ticks).
   - In human demos, sample the movement keys once every 3 ticks and snap them to one of the 9 actions (`0` to `8`). Apply that snapped action for all 3 ticks. This makes human play and agent play physically identical.
3. **Crash-safe streaming.**
   - Open the `.jsonl.gz` writer when the episode starts.
   - Write `episode_meta` on line 1, then one `step` line every 3 ticks, flushing periodically.
   - Write `episode_summary` when the episode ends.

## 3. Raw format (`.jsonl.gz`)

Each line is one compact JSON object. The `"record_type"` field says which kind.

### Line 1: `episode_meta`

Written once at episode reset.

```json
{
  "record_type": "episode_meta",
  "schema_version": "v1.0",
  "episode_id": "eoc_001",
  "boss": "eye_of_cthulhu",
  "difficulty": "classic",
  "arena_id": "A",
  "world_seed": "terrabot_v1_seed001",
  "decision_cadence_ticks": 3,
  "combat_controller_version": "v1.0",
  "loadout_id": "pre_eoc_v1"
}
```

### Lines 2 to $T+1$: `step`

Written once per 3-tick decision window (20 Hz). Each line holds the full observation $s_t$, the executed action $a_t \in \{0..8\}$, who produced the action (`"human"` or `"agent"`), and the raw unweighted reward events.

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
      "hitbox_w": 2.0,
      "hitbox_h": 3.0,
      "is_grounded": false,
      "is_on_platform": false,
      "is_jump_ascending": true,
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
      "line_of_sight": true
    },
    "encounter": {
      "boss_type": "eye_of_cthulhu",
      "time_since_start": 2.0,
      "encounter_hp_fraction": 0.88,
      "has_encounter_hp": true
    },
    "environment": {
      "biomes": ["surface"],
      "depth_layer": "surface",
      "is_daytime": false,
      "time_to_transition": 538.0
    },
    "entities": [
      {
        "entity_id": 0,
        "category": "boss",
        "subtype": "npc:4",
        "rel_x": 14.5,
        "rel_y": -6.2,
        "vel_x": -0.35,
        "vel_y": 0.18,
        "hp_fraction": 0.88,
        "hitbox_w": 6.875,
        "hitbox_h": 6.875,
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

- **`terrain_33x33`** is a flat ASCII string of 1,089 characters (33 × 33, row-major). Each character is a tile class ID from `1` to `6`, resolved by highest danger priority: Lava, then Damaging Solid, Solid, Platform, Non-Damaging Liquid, Empty.
- **Debug and future fields.** `abs_x`, `abs_y`, `raw_buff_ids`, `raw_buff_times` and `raw_ai` are logged for replay checks and later feature work. They are not part of the normalized V1 model input.

### Final line: `episode_summary`

Written once when the fight ends (`victory`, `player_death`, `boss_despawn` or `timeout`).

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

A standalone Python script, `scripts/preprocess_episodes.py`, turns each raw fight into one dense `.npz` cache.

1. **Fixed features (`fixed`).** Extracts and normalizes the player, survivability and buff, combat, encounter and environment fields into a `float32` vector of length $F$.
2. **Terrain (`terrain`).** Parses the 1,089-character string into a `(33, 33)` `uint8` array of class indices `0` to `5` (stored ID minus 1). It stays `uint8` on disk (1 byte per tile) and is one-hot encoded to `(6, 33, 33)` on the fly in PyTorch, which saves 6× memory.
3. **Entities (`entities` and `entity_offsets`).**
   - Turns each entity into a normalized `float32` vector of length $D$. It includes `sin(rotation)`, `cos(rotation)`, the category one-hot, the subtype ID and applicability masks such as `has_hp`. The masks say which features apply to each entity, and `collate_fn` uses them to build tokens (section 5).
   - Joins all entities from the whole fight into one flat array of shape `(total_entities, D)`, with no padding on disk.
   - Builds a CSR-style `entity_offsets` array of shape `(T + 1,)`. Step $t$'s entities are `entities[offsets[t] : offsets[t + 1]]`.
4. **Labels.** Stores `actions` (`int64`, values `0` to `8`) and `is_human` (`bool`, true when `action_source == "human"`).
5. **Metadata and events.** Keeps `terminated`, `truncated` and the raw event arrays for offline evaluation or reward tuning.

### `.npz` schema

For a fight of $T$ steps with $E$ entity instances in total:

| Key | Shape | Dtype | Description |
| --- | --- | --- | --- |
| `fixed` | `(T, F)` | `float32` | Normalized fixed feature vector per step |
| `terrain` | `(T, 33, 33)` | `uint8` | Player-centered tile class indices `0` to `5` |
| `entities` | `(E, D)` | `float32` | Packed entity feature vectors for the whole episode |
| `entity_offsets` | `(T + 1,)` | `int32` | Start and end slice indices into `entities` for each step $t$ |
| `actions` | `(T,)` | `int64` | Movement action ID (`0` to `8`) |
| `is_human` | `(T,)` | `bool` | Mask for keeping only human-controlled steps |
| `terminated` | `(T,)` | `bool` | Natural episode end |
| `truncated` | `(T,)` | `bool` | Timeout or external cutoff |

## 5. Splitting, retrieval and batching (PyTorch)

### Episode-level splits (required)

At 20 Hz, frames $t$ and $t+1$ are nearly identical. Never split individual frames at random between train and validation, because near-duplicates would leak across the split.

- Split whole fight files into `train`, `val` and `test` lists in `data/splits/eoc_v1_split.json` (for example 80%, 10% and 10% of fights).
- Inside the training `DataLoader`, shuffle individual `(s_t, a_t)` frames freely across all training episodes (`shuffle=True`).

### Human-only filtering (Phases 1 and 2)

When building the PyTorch `Dataset` index:

- Go through the `.npz` files in the active split.
- Keep only the `(episode_idx, step_idx)` pairs where `is_human[step_idx] == True`.
- In Phase 2 this drops agent-controlled frames, so the model imitates only the human corrections.

### Single sample (`__getitem__`)

For a global index that points to `(ep, t)`:

```python
fixed_t   = ep["fixed"][t]                                      # (F,) float32
terrain_t = ep["terrain"][t]                                    # (33, 33) uint8 -> one-hot (6, 33, 33)
start, end = ep["entity_offsets"][t], ep["entity_offsets"][t+1]
ents_t    = ep["entities"][start:end]                           # (N_t, D) float32 (N_t may be 0)
action_t  = ep["actions"][t]                                    # scalar int64 in [0, 8]
```

### Batching (`collate_fn`)

The `.npz` stores each entity as a fixed vector of length $D$, plus applicability masks. The model wants tokens, so `collate_fn` converts them. A fixed table maps each column of $D$ to a `feature_id`. For every entity, the function keeps only the features that apply (the applicability masks decide) and turns each into a `(feature_id, value)` token.

`N_t` and the token count per entity both change, so `collate_fn` pads entities to `N_max = max(1, max_i(N_i))` and tokens to `K_max`, the largest token count of any entity in the minibatch of size $B$:

| Batched tensor | Shape | Dtype | Notes |
| --- | --- | --- | --- |
| `fixed` | `(B, F)` | `float32` | Stacked directly |
| `terrain` | `(B, 6, 33, 33)` | `float32` | One-hot encoded from `uint8` |
| `feature_ids` | `(B, N_max, K_max)` | `int64` | Feature ID of each token, from the column-to-ID table |
| `feature_values` | `(B, N_max, K_max)` | `float32` | Normalized value of each token |
| `feat_mask` | `(B, N_max, K_max)` | `float32` | `1.0` for real tokens, `0.0` for padding. Applied after $\phi_{\text{in}}$, before the inner sum |
| `entity_mask` | `(B, N_max)` | `float32` | `1.0` for real entities, `0.0` for padding. Applied after $\phi_{\text{out}}$, before the outer sum |
| `actions` | `(B,)` | `int64` | Movement label (`0` to `8`) for `nn.CrossEntropyLoss()` |

Because the token conversion happens in `collate_fn`, the `.npz` format does not depend on the encoder. Changing the token layout only means changing `collate_fn` and the column-to-ID table, not re-preprocessing the recordings.

## 6. Checks before training

Before launching behavioral cloning on a new batch of fights, run these checks on the `.npz` caches:

- **No NaNs or Infs.** Assert that all `fixed` and `entities` arrays are finite.
- **Action distribution.** Print the count and percentage for each of the 9 actions to catch dead or broken keybinds.
- **Zero-entity frames.** Check that `collate_fn` and the nested DeepSets encoder handle `N_t == 0` without NaN gradients.
- **Causal replay.** Replay `action_executed` at 20 Hz from the same seed and confirm it reproduces the expected trajectory.
