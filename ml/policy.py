"""Terrabot's movement policy: everything training and AI play share.

The idea
    The network looks at one moment of a boss fight (an observation) and scores the 9 moves the player can make.
    An observation is nested JSON of varying size: a few sections of numbers, any number of entities (the boss,
    its parts, projectiles) and a 33 x 33 grid of tiles around the player. A network needs fixed-size arrays of
    numbers, so most of this file is about turning one into the other.

What is here, in the order a step goes through it
    1. read_recordings, read_episode   load the mod's .jsonl.gz fight files and reject broken ones
    2. ObservationEncoder              turn one observation into player/fight numbers, an entity table and a terrain grid
       mirror_observation              the same moment flipped left to right, to double the training data
    3. TerrabotPolicy                  one branch per array, merged, then the actor scores the 9 moves
    4. batch_samples, predict_action   stack encoded steps into tensors and ask the network for a move

What the policy controls
    Only movement. Aiming, shooting and healing stay in the mod's own controller. The network also has a critic
    (value head) for later PPO fine-tuning; behavioral cloning trains only the actor.
"""
from __future__ import annotations

import gzip
import json
import math
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Iterable

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

# The 9 moves the policy chooses between. The index is the action ID the mod sends and receives.
ACTION_LABELS = (
    "Idle", "Left", "Right", "Jump", "Left + Jump", "Right + Jump",
    "Drop", "Left + Drop", "Right + Drop",
)
# Action ID -> the same action facing the other way: Left <-> Right, Left + Jump <-> Right + Jump, ...
MIRROR_ACTION = (0, 2, 1, 3, 5, 4, 6, 8, 7)

# A fight is rejected when more steps than this are off the decision cadence, or have NaN or infinite values:
# 5 steps, or 2% of its steps if more.
MAX_TIMING_SLIPS = 5
MAX_TIMING_SLIP_SHARE = 0.02
BAD_NUMBERS = {"NaN", "Infinity", "-Infinity"}  # how the mod writes NaN and infinity (EpisodeFile.cs)

SCALAR_SECTIONS = ("player", "combat", "encounter", "environment")

# Text fields in the four sections, and how they become flags:
#   single: one label at a time  -> one flag per known label, plus an "<unknown>" flag
#   multi:  a list of labels     -> one flag per known label, 1 for each label in the list
FIXED_CATEGORIES = {
    "encounter.boss_encounter_type": "single",
    "environment.world_depth_layer": "single",
    "environment.active_biome_flags": "multi",
}
# Labels every encoder knows even if the training data never shows them.
FIXED_VOCABULARIES = {
    "encounter.boss_encounter_type": (
        "eye-of-cthulhu", "eater-of-worlds", "skeletron", "wall-of-flesh", "the-destroyer",
        "the-twins", "skeletron-prime", "plantera", "golem", "lunatic-cultist", "moon-lord", "none",
    ),
    "environment.world_depth_layer": ("space", "surface", "underground", "cavern", "underworld"),
    "environment.active_biome_flags": (
        "ZoneCorrupt", "ZoneJungle", "ZoneLihzhardTemple", "ZoneUnderworldHeight", "ZoneOverworldHeight",
    ),
}

# Entity text fields the network reads, with the size of each one's embedding row. Each label gets an ID
# (0 = unknown) and the network looks up a learned row of that many numbers for it. individual_phase and
# attack_state let the policy tell a boss winding up a dash from one hovering.
ENTITY_CATEGORIES = {
    "entity_category": 8,
    "entity_subtype": 16,
    "collision_shape": 4,
    "individual_phase": 8,
    "attack_state": 8,
}

# Recorded only for checking recordings. notes/DATA_PIPELINE.md says they are not model inputs.
DEBUG_FIELDS = {"abs_x", "abs_y", "raw_buff_ids", "raw_buff_times", "raw_ai", "entity_id", "name"}
# Fight clocks. With few fights they let the policy memorize "at second 43, go left" instead of reacting
# to the boss, and the day/night countdown is the same clock shifted.
CLOCK_FIELDS = {"time_since_fight_started", "time_to_day_night_transition"}
SKIPPED_FIELDS = DEBUG_FIELDS | CLOCK_FIELDS

# The player's own motion. Mostly it shows what the last move was, so the policy can score well by repeating it
# (the "copycat" shortcut) and then never starts moving from a standstill. Training hides these on some steps.
SELF_MOTION_FIELDS = ("player.vel_x", "player.vel_y", "player.prev_jump_held", "player.jump_time_remaining")

TERRAIN_SIZE = 33         # the terrain window is 33 x 33 tiles around the player
TERRAIN_CLASSES = 6       # tile classes '1'..'6' in the recording, 0..5 once encoded
CLIP = 10.0               # scaled numbers are clipped to ±CLIP


@dataclass
class Episode:
    """One recorded fight: one .jsonl.gz file with an episode_meta line, the step lines (observation + the action
    taken, notes/DATA_PIPELINE.md §3), then an episode_summary line."""
    path: Path
    metadata: dict[str, Any]
    steps: list[dict[str, Any]]
    summary: dict[str, Any]
    bad_value_steps: int = 0      # steps dropped for NaN or infinite values


def read_recordings(root: Path) -> tuple[list[Episode], list[tuple[Path, str]]]:
    """Load every .jsonl.gz under root. Returns (good fights, [(path, reason) for each rejected file])."""
    episodes, errors = [], []
    for path in sorted(root.rglob("*.jsonl.gz")) if root.exists() else []:
        try:
            episodes.append(read_episode(path))
        except Exception as error:
            errors.append((path, str(error)))
    return episodes, errors


def read_episode(path: Path) -> Episode:
    """Read one fight file and check it is complete and consistent. Raises ValueError otherwise,
    because a partial or broken file must never become training data."""
    with gzip.open(path, "rt", encoding="utf-8") as stream:
        rows = [json.loads(line) for line in stream if line.strip()]
    meta, steps, summary = split_rows(rows)
    check_metadata(meta, steps, summary)

    # How many bad steps a fight may have before it is rejected.
    limit = max(MAX_TIMING_SLIPS, len(steps) * MAX_TIMING_SLIP_SHARE)
    check_steps(steps, meta.get("decision_cadence_ticks"), limit)
    check_ending(steps[-1], summary)

    # The encoder would quietly read NaN and infinity as 0 or "field missing", so drop those steps;
    # reject a fight full of them.
    clean = [step for step in steps if not has_bad_value(step["observation"])]
    bad = len(steps) - len(clean)
    if bad > limit or len(clean) < 2:
        raise ValueError(f"{bad} steps have NaN or infinite values")
    return Episode(path, meta, clean, summary, bad)


def split_rows(rows: list[dict[str, Any]]) -> tuple[dict, list[dict], dict]:
    """A fight file's lines -> (metadata, steps, summary), checking each line is where it should be."""
    if len(rows) < 3 or rows[0].get("record_type") != "episode_meta" or rows[-1].get("record_type") != "episode_summary":
        raise ValueError("expected episode_meta, one or more steps, and episode_summary")
    if any(row.get("record_type") != "step" for row in rows[1:-1]):
        raise ValueError("unexpected record type between metadata and summary")
    return rows[0], rows[1:-1], rows[-1]


def check_metadata(meta: dict[str, Any], steps: list[dict[str, Any]], summary: dict[str, Any]) -> None:
    """The file format is the one this code reads, and the fight says which boss it was and how long it ran."""
    if meta.get("schema_version") != "v1.0":
        raise ValueError(f"unsupported schema_version: {meta.get('schema_version')!r}")
    if not isinstance(meta.get("boss"), str) or not isinstance(meta.get("episode_id"), str):
        raise ValueError("metadata is missing boss or episode_id")
    if summary.get("total_steps") != len(steps):
        raise ValueError("summary total_steps does not match the number of step rows")


def check_steps(steps: list[dict[str, Any]], cadence: Any, limit: float) -> None:
    """Every step has a valid action, an observation and a tick later than the step before, and only the last step
    ends the fight. A few gaps off the decision cadence are fine (the recorder keeps going after a lag spike): each
    step is still a real (state, action) pair. Only a fight with more than `limit` slips is rejected, since its
    timing can't be trusted."""
    previous_tick, slips = None, 0
    for index, step in enumerate(steps, 1):
        action = step.get("action_executed")
        if type(action) is not int or not 0 <= action < len(ACTION_LABELS):
            raise ValueError(f"step {index} has an invalid action_executed")
        if not isinstance(step.get("observation"), dict):
            raise ValueError(f"step {index} has no observation object")
        if type(step.get("tick")) is not int:
            raise ValueError(f"step {index} has no integer tick")
        if previous_tick is not None:
            if step["tick"] <= previous_tick:
                raise ValueError(f"step ticks are not increasing at step {index}")
            slips += type(cadence) is int and step["tick"] - previous_tick != cadence
        if index < len(steps) and (step.get("terminated") or step.get("truncated")):
            raise ValueError(f"step {index} ends before the episode summary")
        previous_tick = step["tick"]
    if slips > limit:
        raise ValueError(f"{slips} steps don't follow decision_cadence_ticks={cadence}; timing is unreliable")


def check_ending(final_step: dict[str, Any], summary: dict[str, Any]) -> None:
    """A win or a death terminates the fight; anything else (a timeout, leaving the arena) truncates it."""
    should_terminate = summary.get("outcome") in ("victory", "player_death")
    if bool(final_step.get("terminated")) != should_terminate or bool(final_step.get("truncated")) == should_terminate:
        raise ValueError("final step termination flags do not match the episode outcome")


def has_bad_value(value: Any) -> bool:
    """True if a NaN or infinite number appears in a field the model reads (as the mod's strings or as floats).
    SKIPPED_FIELDS are ignored: a NaN there must not block a step the model can use."""
    if isinstance(value, dict):
        return any(has_bad_value(item) for key, item in value.items() if key not in SKIPPED_FIELDS)
    if isinstance(value, list):
        return any(has_bad_value(item) for item in value)
    if isinstance(value, float):
        return not np.isfinite(value)
    return isinstance(value, str) and value in BAD_NUMBERS


class ObservationEncoder:
    """Turns one observation from the mod into the fixed-size arrays the network reads.

    An observation looks like this (trimmed):
        {"player": {"hp_fraction": 0.8, "vel_x": 1.2, ...}, "combat": {...}, "encounter": {...}, "environment": {...},
         "entities": [{"entity_category": "boss", "attack_state": "p1_dash_windup", "rel_x": -12.0, ...}, ...],
         "terrain_33x33": "1112223..."}   # 1,089 tile classes, row by row

    encode(observation) returns, for E entities and K numeric entity fields:
        "fixed"           float32 [F]       every number from the four sections, then 0/1 flags for their text fields
        "entity_numeric"  float32 [E, 2K]   per entity: K scaled numbers, then K flags (1 = field was present)
        "<category>"      int64   [E]       per entity, one label ID for each ENTITY_CATEGORIES field (0 = unknown)
        "terrain"         uint8   [1089]    tile classes 0..5, row by row
    Numbers are scaled to "how many standard deviations from the training average", clipped to ±CLIP.

    How an encoder is made
        ObservationEncoder.fit(observations)   learn the layout and the scales from training data
        encoder.to_state()                     save them as a plain dict in the checkpoint
        ObservationEncoder(state)              rebuild the same encoder for play
    """

    def __init__(self, state: dict[str, Any]):
        # The layout: which fields and labels exist.
        self.numeric_paths = [tuple(path) for path in state["numeric_paths"]]  # [("player", "hp_fraction"), ...]
        self.category_values = state["category_values"]                        # {"encounter.boss_...": [labels]}
        self.entity_numeric_keys = state["entity_numeric_keys"]                # ["hp_fraction", "rel_x", ...]
        self.entity_category_values = state["entity_category_values"]          # {"attack_state": [labels], ...}
        # The scales: the training mean and std of every number. Only missing while fit() is measuring them.
        self.fixed_mean = np.asarray(state.get("fixed_mean", []), dtype=np.float32)
        self.fixed_std = np.asarray(state.get("fixed_std", []), dtype=np.float32)
        self.entity_mean = np.asarray(state.get("entity_mean", []), dtype=np.float32)
        self.entity_std = np.asarray(state.get("entity_std", []), dtype=np.float32)
        # Label -> ID for each entity text field. Sorted labels get IDs 1, 2, 3, ...; 0 means unknown.
        self.entity_label_ids = {key: {label: i + 1 for i, label in enumerate(labels)}
                                 for key, labels in self.entity_category_values.items()}
        # A readable name for every slot of the fixed vector, in order.
        self.fixed_names = [".".join(path) for path in self.numeric_paths]
        for path, labels in self.category_values.items():
            self.fixed_names += [f"{path}={label}" for label in labels]
            if FIXED_CATEGORIES[path] == "single":
                self.fixed_names.append(f"{path}=<unknown>")

    @classmethod
    def fit(cls, observations: Iterable[dict[str, Any]],
            scale_observations: Iterable[dict[str, Any]] | None = None) -> ObservationEncoder:
        """Learn the layout from `observations` and the scales from `scale_observations` (default: the same).
        scale_observations is read once, so it can be a generator."""
        observations = list(observations)
        if not observations:
            raise ValueError("no observations to fit the feature schema")
        layout = cls(find_layout(observations))
        scales = measure_scales(layout, observations if scale_observations is None else scale_observations)
        return cls({**layout.to_state(), **scales})

    def to_state(self) -> dict[str, Any]:
        """Everything needed to rebuild this encoder, as plain lists and dicts for the checkpoint."""
        return {
            "numeric_paths": [list(path) for path in self.numeric_paths],
            "category_values": self.category_values,
            "entity_numeric_keys": self.entity_numeric_keys,
            "entity_category_values": self.entity_category_values,
            "fixed_mean": self.fixed_mean.tolist(), "fixed_std": self.fixed_std.tolist(),
            "entity_mean": self.entity_mean.tolist(), "entity_std": self.entity_std.tolist(),
        }

    def encode(self, observation: dict[str, Any]) -> dict[str, np.ndarray]:
        """One observation -> the arrays described in the class docstring."""
        fixed = np.clip((self.fixed_raw(observation) - self.fixed_mean) / self.fixed_std, -CLIP, CLIP)
        return {
            "fixed": fixed,
            **self.encode_entities(observation.get("entities", [])),
            "terrain": encode_terrain(observation.get("terrain_33x33", "")),
        }

    def fixed_raw(self, observation: dict[str, Any]) -> np.ndarray:
        """The fixed vector before scaling: every numeric field in numeric_paths (missing -> 0), then the flags of
        each text field in category_values."""
        values = []
        for section, key in self.numeric_paths:
            value = observation.get(section, {}).get(key, 0.0)
            values.append(float(value) if is_number(value) else 0.0)
        for path, labels in self.category_values.items():
            section, key = path.split(".", 1)
            value = observation.get(section, {}).get(key)
            if FIXED_CATEGORIES[path] == "multi":
                active = {str(item) for item in value} if isinstance(value, list) else set()
                values += [float(label in active) for label in labels]
            else:
                values += [float(value == label) for label in labels]
                values.append(float(value not in labels))  # the "<unknown>" flag
        return np.asarray(values, dtype=np.float32)

    def entity_rows_raw(self, entities: list[dict[str, Any]]) -> np.ndarray:
        """[E, K] numeric entity fields before scaling, with NaN where an entity doesn't have the field
        (a projectile has no hp_fraction)."""
        return np.array([[float(entity[key]) if is_number(entity.get(key)) else np.nan
                          for key in self.entity_numeric_keys]
                         for entity in map(with_angle_parts, entities)], dtype=np.float32)

    def encode_entities(self, entities: list[dict[str, Any]]) -> dict[str, np.ndarray]:
        """Entities -> "entity_numeric" [E, 2K] and one label-ID array [E] per entity text field."""
        numbers = np.zeros((len(entities), len(self.entity_numeric_keys)), dtype=np.float32)
        present = np.zeros_like(numbers)
        if len(entities) and len(self.entity_numeric_keys):
            raw = self.entity_rows_raw(entities)
            present = (~np.isnan(raw)).astype(np.float32)
            numbers = np.clip((np.nan_to_num(raw) - self.entity_mean) / self.entity_std, -CLIP, CLIP) * present

        label_ids = {key: np.zeros(len(entities), dtype=np.int64) for key in self.entity_label_ids}
        for i, entity in enumerate(entities):
            for key, ids in self.entity_label_ids.items():
                label_ids[key][i] = ids.get(str(entity.get(key, "")), 0)
        return {"entity_numeric": np.concatenate([numbers, present], axis=-1), **label_ids}


def find_layout(observations: list[dict[str, Any]]) -> dict[str, Any]:
    """Every numeric field and every text label that appears in the observations, sorted, as encoder state.
    Entity labels come only from the data: a label never seen in training must stay unknown (ID 0, the zero row)
    rather than get an untrained row."""
    numeric_paths = set()
    category_values = {path: set(FIXED_VOCABULARIES[path]) for path in FIXED_CATEGORIES}
    entity_numeric_keys = set()
    entity_category_values = {key: set() for key in ENTITY_CATEGORIES}
    for obs in observations:
        for section in SCALAR_SECTIONS:
            for key, value in obs.get(section, {}).items():
                path = f"{section}.{key}"
                if key in SKIPPED_FIELDS:
                    continue
                if path in FIXED_CATEGORIES and isinstance(value, (str, list)):
                    category_values[path].update(map(str, value if isinstance(value, list) else [value]))
                elif is_number(value):
                    numeric_paths.add((section, key))
        for entity in obs.get("entities", []):
            for key, value in with_angle_parts(entity).items():
                if key in SKIPPED_FIELDS or key == "rotation":  # the network reads rotation_sin/cos instead
                    continue
                if key in ENTITY_CATEGORIES and isinstance(value, str):
                    entity_category_values[key].add(value)
                elif is_number(value):
                    entity_numeric_keys.add(key)
    return {
        "numeric_paths": [list(path) for path in sorted(numeric_paths)],
        "category_values": {path: sorted(labels) for path, labels in category_values.items()},
        "entity_numeric_keys": sorted(entity_numeric_keys),
        "entity_category_values": {key: sorted(labels) for key, labels in entity_category_values.items()},
    }


def measure_scales(layout: ObservationEncoder, observations: Iterable[dict[str, Any]]) -> dict[str, list[float]]:
    """The mean and std of every fixed number and every entity number, measured on the unscaled inputs."""
    fixed_rows, entity_rows = [], []
    for obs in observations:
        fixed_rows.append(layout.fixed_raw(obs))
        if obs.get("entities") and layout.entity_numeric_keys:
            entity_rows.append(layout.entity_rows_raw(obs["entities"]))
    if not fixed_rows:
        raise ValueError("no training observations to fit feature scales")

    fixed_mean, fixed_std = column_scales(np.stack(fixed_rows))
    if entity_rows:
        entity_mean, entity_std = column_scales(np.concatenate(entity_rows), missing_is_nan=True)
    else:
        entity_mean, entity_std = [0.0] * len(layout.entity_numeric_keys), [1.0] * len(layout.entity_numeric_keys)
    return {"fixed_mean": fixed_mean, "fixed_std": fixed_std, "entity_mean": entity_mean, "entity_std": entity_std}


def column_scales(rows: np.ndarray, missing_is_nan: bool = False) -> tuple[list[float], list[float]]:
    """Mean and std of each column, summed in float64 so a constant column's mean is exact.

    A column that never varied in training gets std = infinity, so it always encodes as 0. The network never
    learned what a change in it means, and dividing a play-time change by a ~0 std would slam it to ±CLIP.

    missing_is_nan: NaN marks a missing value (an entity without that field), left out of that column's mean and
    std, as encode() leaves it out with the present flags. Counting it as 0 would skew sparse fields: a beam_length
    present on 1% of entities would get a mean near 0 and every real beam would clip to +CLIP."""
    rows = rows.astype(np.float64)
    present = ~np.isnan(rows) if missing_is_nan else np.ones(rows.shape, dtype=bool)
    count = present.sum(axis=0)
    mean = np.where(present, rows, 0.0).sum(axis=0) / np.maximum(count, 1)
    std = np.sqrt((np.where(present, rows - mean, 0.0) ** 2).sum(axis=0) / np.maximum(count, 1))
    return mean.tolist(), np.where((std < 1e-4) | (count == 0), np.inf, std).tolist()


def is_number(value: Any) -> bool:
    """True for JSON numbers and booleans (booleans become 0.0 / 1.0)."""
    return isinstance(value, (int, float))


def with_angle_parts(entity: dict[str, Any]) -> dict[str, Any]:
    """Adds rotation_sin and rotation_cos (notes/OBSERVATION_SPACE.md). A raw angle wraps: 3.1 and -3.1 rad face
    almost the same way, and a spinning entity's angle grows without bound, so the network reads sine and cosine
    instead. The raw rotation stays in the dict for checkpoints made before this change."""
    angle = entity.get("rotation")
    if type(angle) not in (int, float) or not math.isfinite(angle):
        return entity
    return {**entity, "rotation_sin": math.sin(angle), "rotation_cos": math.cos(angle)}


def encode_terrain(terrain: str) -> np.ndarray:
    """The recorder's 1,089-character string of tile classes '1'..'6' -> uint8 array of 0..5.
    uint8 because every training step keeps its terrain in memory; TerrainEncoder widens it later."""
    if len(terrain) != TERRAIN_SIZE * TERRAIN_SIZE or set(terrain) - set("123456"):
        raise ValueError("observation has invalid terrain_33x33")
    return np.frombuffer(terrain.encode("ascii"), dtype=np.uint8) - ord("1")


def mirror_observation(observation: dict[str, Any]) -> dict[str, Any]:
    """The same moment flipped left to right, about the player's tile. Terraria plays the same both ways, so a
    mirrored fight is a valid fight, and adding them doubles the data and cancels any left/right habit.
    Every horizontal field the recorder writes is flipped here; a new one added to the mod must be added too."""
    flipped = {**observation}
    player = flipped["player"] = {**observation.get("player", {})}
    if "vel_x" in player:
        player["vel_x"] = -player["vel_x"]
    if "frac_tile_x" in player:
        player["frac_tile_x"] = 1.0 - player["frac_tile_x"]
    combat = flipped["combat"] = {**observation.get("combat", {})}
    if "selected_target_rel_x" in combat:
        combat["selected_target_rel_x"] = -combat["selected_target_rel_x"]

    flipped["entities"] = []
    for entity in observation.get("entities", []):
        entity = {**entity}
        for key in ("rel_x", "vel_x", "rotation"):
            if is_number(entity.get(key)):
                # rotation: -r is exact for sprites drawn pointing up or down (most bosses and projectiles: Plantera,
                # Eye of Cthulhu, velocity.ToRotation() + pi/2). ponytail: sprites drawn pointing right need
                # pi - r instead; that needs a per-type table if it turns out to matter.
                entity[key] = -entity[key]
        flipped["entities"].append(entity)

    terrain = observation.get("terrain_33x33", "")
    if len(terrain) == TERRAIN_SIZE * TERRAIN_SIZE:  # reverse each row; an invalid string is left for encode to reject
        flipped["terrain_33x33"] = "".join(terrain[i:i + TERRAIN_SIZE][::-1]
                                           for i in range(0, len(terrain), TERRAIN_SIZE))
    return flipped


class TerrabotPolicy(nn.Module):
    """The whole network:

        fixed     [B, F]       -> self.fixed     (Linear)          -> [B, 128] -+
        entities  [B, E, ...]  -> self.entities  (DeepSetEncoder)  -> [B, 128] -+
                                                   + entity count  -> [B, 1]   -+-> concat [B, 353]
        terrain   [B, 1089]    -> self.terrain   (TerrainEncoder)  -> [B, 96]  -+         |
                                                                               self.fusion -> [B, 256]
                                                                   self.actor  -> [B, 9]  move scores (logits)
                                                                   self.critic -> [B]     value, for PPO later

    B = batch size, E = most entities in any step of the batch. Attribute names are the keys of the saved weights,
    so renaming them breaks old checkpoints."""

    def __init__(self, fixed_dim: int, entity_numeric_dim: int, category_sizes: dict[str, int], actions: int = 9):
        super().__init__()
        # Creation order sets the random starting weights for a given seed, so keep it as is.
        self.entities = DeepSetEncoder(entity_numeric_dim, category_sizes)
        self.terrain = TerrainEncoder()
        self.fixed = nn.Sequential(nn.Linear(fixed_dim, 128), nn.LayerNorm(128), nn.SiLU())
        self.fusion = nn.Sequential(nn.Linear(128 + 128 + 1 + 96, 256), nn.LayerNorm(256), nn.SiLU())
        self.actor = nn.Sequential(nn.Linear(256, 128), nn.SiLU(), nn.Linear(128, actions))
        self.critic = nn.Sequential(nn.Linear(256, 128), nn.SiLU(), nn.Linear(128, 1))

    def forward(self, fixed: torch.Tensor, entity_numeric: torch.Tensor, entity_mask: torch.Tensor,
                categories: dict[str, torch.Tensor], terrain: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor]:
        """Returns (move scores [B, 9], value [B]). The arguments are what batch_samples builds."""
        entity_summary, entity_count = self.entities(entity_numeric, entity_mask, categories)
        hidden = self.fusion(torch.cat([self.fixed(fixed), entity_summary, entity_count, self.terrain(terrain)], dim=-1))
        return self.actor(hidden), self.critic(hidden).squeeze(-1)


class DeepSetEncoder(nn.Module):
    """Reads any number of entities, in any order.

    The same small network reads each entity on its own, then the results are added up. Adding makes the output
    size fixed (128) whether there is 1 entity or 40, and makes the order of the list irrelevant."""

    def __init__(self, numeric_dim: int, category_sizes: dict[str, int], output_dim: int = 128):
        super().__init__()
        # One embedding table per entity text field: row i = the learned numbers for label ID i.
        # Row 0 (unknown) is padding: it stays all zeros and is never trained.
        self.embeddings = nn.ModuleDict({key: nn.Embedding(category_sizes[key], row_size, padding_idx=0)
                                         for key, row_size in ENTITY_CATEGORIES.items()})
        input_dim = numeric_dim + sum(ENTITY_CATEGORIES.values())
        self.entity_mlp = nn.Sequential(
            nn.Linear(input_dim, output_dim), nn.LayerNorm(output_dim), nn.SiLU(),
            nn.Linear(output_dim, output_dim), nn.SiLU(),
        )
        self.pool_norm = nn.LayerNorm(output_dim)

    def forward(self, numeric: torch.Tensor, mask: torch.Tensor,
                categories: dict[str, torch.Tensor]) -> tuple[torch.Tensor, torch.Tensor]:
        # numeric [B, E, 2K]; mask [B, E] (1 = real entity, 0 = padding); categories[key] [B, E] label IDs.
        pieces = [numeric] + [table(categories[key]) for key, table in self.embeddings.items()]
        per_entity = self.entity_mlp(torch.cat(pieces, dim=-1)) * mask.unsqueeze(-1)  # [B, E, 128], padding zeroed
        pooled = self.pool_norm(per_entity.sum(dim=1))                                # [B, 128]
        count = torch.log1p(mask.sum(dim=1, keepdim=True))  # [B, 1]: how many entities, which the sum hides
        return pooled, count


class TerrainEncoder(nn.Module):
    """A small convolutional network over the 33x33 tile grid around the player.
    3x3 filters pick up local shapes such as a wall beside the player or a platform above."""

    def __init__(self, output_dim: int = 96):
        super().__init__()
        self.conv = nn.Sequential(
            nn.Conv2d(TERRAIN_CLASSES, 32, 3, padding=1), nn.SiLU(), nn.MaxPool2d(2),  # [B, 32, 16, 16]
            nn.Conv2d(32, 64, 3, padding=1), nn.SiLU(), nn.MaxPool2d(2),               # [B, 64, 8, 8]
            nn.Conv2d(64, 64, 3, padding=1), nn.SiLU(), nn.AdaptiveAvgPool2d((4, 4)),  # [B, 64, 4, 4]
            nn.Flatten(), nn.Linear(64 * 4 * 4, output_dim), nn.LayerNorm(output_dim), nn.SiLU(),  # [B, 96]
        )

    def forward(self, terrain: torch.Tensor) -> torch.Tensor:
        # [B, 1089] tile classes -> [B, 33, 33] grid -> [B, 6, 33, 33], one 0/1 channel per tile class.
        grid = terrain.long().view(-1, TERRAIN_SIZE, TERRAIN_SIZE)
        return self.conv(F.one_hot(grid, num_classes=TERRAIN_CLASSES).permute(0, 3, 1, 2).float())


def batch_samples(samples: list[dict[str, Any]], device: torch.device) -> tuple[dict[str, torch.Tensor], torch.Tensor]:
    """Stack encoded steps into the tensors TerrabotPolicy.forward takes, plus their action labels.

    Steps have different numbers of entities, so every step is padded to the batch's largest count;
    entity_mask marks which rows are real (1) and which are padding (0)."""
    max_entities = max(1, max(len(sample["entity_numeric"]) for sample in samples))
    numeric = np.zeros((len(samples), max_entities, samples[0]["entity_numeric"].shape[-1]), dtype=np.float32)
    mask = np.zeros((len(samples), max_entities), dtype=np.float32)
    categories = {key: np.zeros((len(samples), max_entities), dtype=np.int64) for key in ENTITY_CATEGORIES}
    for i, sample in enumerate(samples):
        n = len(sample["entity_numeric"])
        numeric[i, :n] = sample["entity_numeric"]
        mask[i, :n] = 1.0
        for key in categories:
            categories[key][i, :n] = sample[key]

    tensor = lambda array: torch.as_tensor(array, device=device)
    inputs = {
        "fixed": tensor(np.stack([sample["fixed"] for sample in samples])),
        "entity_numeric": tensor(numeric),
        "entity_mask": tensor(mask),
        "categories": {key: tensor(ids) for key, ids in categories.items()},
        "terrain": tensor(np.stack([sample["terrain"] for sample in samples])),
    }
    return inputs, torch.as_tensor([sample["action"] for sample in samples], dtype=torch.long, device=device)


def predict_action(model: TerrabotPolicy, encoder: ObservationEncoder, observation: dict[str, Any],
                   device: torch.device | str = "cpu") -> tuple[int, np.ndarray]:
    """Pick a move for one observation. Returns (action ID, the 9 move probabilities)."""
    device = torch.device(device)
    sample = {**encoder.encode(observation), "action": 0}  # batch_samples expects a label; it is ignored here
    inputs, _ = batch_samples([sample], device)
    model.to(device).eval()
    with torch.no_grad():
        scores, _ = model(**inputs)
    probabilities = scores.softmax(dim=-1)[0].cpu().numpy()
    return int(probabilities.argmax()), probabilities
