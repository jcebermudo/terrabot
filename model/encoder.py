"""Turns one observation from the mod into the fixed-size arrays the network reads.

An observation is nested JSON of varying size: a few sections of numbers, any number of entities (the boss, its
parts, projectiles) and a 33 x 33 grid of tiles around the player. A network needs fixed-size arrays of numbers,
so this file turns one into the other.

What is here
    has_bad_value          NaN or infinity in a field the model reads (recordings and AI play both check this)
    ObservationEncoder     one observation -> player/fight numbers, an entity table and a terrain grid
    mirror_observation     the same moment flipped left to right, to double the training data
"""
from __future__ import annotations

import math
from typing import Any, Iterable

import numpy as np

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
