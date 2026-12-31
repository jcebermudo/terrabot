"""Turns one observation from the mod into the arrays the network reads.

An observation is nested JSON of varying size: a few sections of numbers, any number of entities (the boss, its
parts, projectiles) and a 33 x 33 grid of tiles around the player. A network needs arrays of numbers, so this file
turns one into the other.

What is here
    PLAYER_NUMBERS, ENTITY_NUMBERS, ENTITY_LABELS   everything the network reads, besides the terrain
    ObservationEncoder     one observation -> the player's numbers, an entity table and a terrain grid;
                           flip() turns that into the same moment flipped left to right, to double the training data
"""
from __future__ import annotations

import math
from typing import Any, Iterable

import numpy as np

from .common import is_number

# ---- What the network reads ------------------------------------------------

# Each number: name -> (scales, wave lengths), in the number's own unit (tiles, tiles per tick, seconds).
# The encoder hands the numbers over as the game gives them. The network (NumberReader in policy.py) reads each one
#     at every scale s         asinh(x / s): sharp up to about s, and rough far above it
#     at every wave length w   sin and cos of 2 pi x / w: equally sharp everywhere
# So 3 and 5 tiles away look different, and 100 and 200 too. The scales are set by hand and fit all 11 bosses.
PLAYER_NUMBERS = {
    "frac_tile_x": ((0.5,), (1,)),
    "frac_tile_y": ((0.5,), (1,)),
    "vel_x": ((0.05, 0.4), (0.12, 0.25, 0.5, 1)),
    "vel_y": ((0.05, 0.4), (0.12, 0.25, 0.5, 1, 2)),
    "is_grounded": ((1,), ()),
    "is_on_platform": ((1,), ()),
    "jump_time_remaining": ((0.05, 0.25), (0.1, 0.25, 0.5)),
    "flight_time_fraction": ((0.1, 1), (0.12, 0.25, 0.5, 1, 2)),
    "gravity_modifier": ((1,), ()),
    "immunity_time_remaining": ((0.1, 0.67), (0.2, 0.7, 1.4)),
    "prev_jump_held": ((1,), ()),
    "max_move_speed": ((0.5,), ()),
    # How the player's gear moves. It is different for every boss.
    "extra_jumps_available": ((1,), ()),
    "max_flight_time": ((1,), ()),
    "move_acceleration": ((0.005,), ()),
    "jump_capability": ((5,), ()),
}
# A number that an entity doesn't have is 0 (a projectile has no hp_fraction). Its entity_subtype tells the network so.
ENTITY_NUMBERS = {
    "rel_x": ((2, 10, 50), (3, 6, 12, 24, 48, 96, 192)),
    "rel_y": ((2, 10, 50), (3, 6, 12, 24, 48, 96, 192)),
    "vel_x": ((0.05, 0.3, 1.5), (0.25, 0.5, 1, 2, 4)),
    "vel_y": ((0.05, 0.3, 1.5), (0.25, 0.5, 1, 2, 4)),
    "hitbox_width": ((2,), ()),
    "hitbox_height": ((2,), ()),
    "damage": ((50,), ()),
    "rotation_sin": ((1,), ()),
    "rotation_cos": ((1,), ()),
    "attack_state_timer": ((0.1, 0.5, 2), (0.2, 0.4, 0.8, 1.6, 3.2, 6.4, 12.8, 25.6, 51.2, 102.4)),
    "remaining_lifetime": ((0.5, 5), (0.5, 1, 2, 4, 8, 16)),
    "hp_fraction": ((0.5,), ()),
    "is_damageable": ((1,), ()),
    "is_hostile": ((1,), ()),
    "is_selected_target": ((1,), ()),
    "beam_length": ((50,), ()),
    "beam_thickness": ((1,), ()),
}
# Entity text fields, with the size of each one's embedding row. Each label gets an ID (0 = unknown) and the network
# looks up a learned row of that many numbers for it. The last two tell a boss winding up a dash from one hovering.
ENTITY_LABELS = {"entity_subtype": 16, "attack_state": 16, "individual_phase": 8}

# Projectiles farther away than this many tiles are left out: they can't reach the player in the next few seconds.
# Enemies and beams always count, because they come back or reach that far.
PROJECTILE_REACH = 130

# The numbers that point left or right, and the value each one flips around: a flipped velocity is -v, and a flipped
# position inside a tile (0 to 1) is 1 - x. A new horizontal number must be added here too.
# rotation_sin: turning a sprite's angle r into -r is exact for sprites drawn pointing up or down (most bosses and
# projectiles: Plantera, Eye of Cthulhu, velocity.ToRotation() + pi/2). ponytail: sprites drawn pointing right need
# pi - r instead; that needs a per-type table if it turns out to matter.
FLIPS_AROUND = {"frac_tile_x": 0.5, "vel_x": 0.0, "rel_x": 0.0, "rotation_sin": 0.0}

TERRAIN_SIZE = 33         # the terrain window is 33 x 33 tiles around the player
TERRAIN_CLASSES = 6       # tile classes '1'..'6' in the recording, 0..5 once encoded


# ---- The encoder -----------------------------------------------------------

class ObservationEncoder:
    """Turns one observation from the mod into the arrays the network reads.

    An observation looks like this (trimmed):
        {"player": {"vel_x": 0.2, "is_grounded": true, ...},
         "entities": [{"entity_category": "boss", "attack_state": "p1_dash_windup", "rel_x": -12.0, ...}, ...],
         "terrain_33x33": "1112223..."}   # 1,089 tile classes, row by row

    encode(observation) returns, for E entities:
        "player"     float32 [16]      PLAYER_NUMBERS, as the game gives them
        "entities"   float32 [E, 17]   ENTITY_NUMBERS of each entity
        "<label>"    int16   [E]       per entity, one label ID for each of the ENTITY_LABELS (0 = unknown)
        "terrain"    uint8   [1089]    tile classes 0..5, row by row
    Training keeps millions of these in memory, so the types are small. policy.batch_samples widens them.

    How an encoder is made
        ObservationEncoder.fit(observations)   learn which labels exist from training data
        encoder.labels                         what the checkpoint saves: {"attack_state": [labels], ...}
        ObservationEncoder(labels)             rebuild the same encoder for play
    """

    def __init__(self, labels: dict[str, list[str]]):
        self.labels = labels
        self.label_ids = {key: {label: i + 1 for i, label in enumerate(labels[key])} for key in ENTITY_LABELS}

    @classmethod
    def fit(cls, observations: Iterable[dict[str, Any]]) -> ObservationEncoder:
        """Reads the observations once, one by one, so they can come straight from disk. A label that they don't have
        stays unknown (ID 0, a row of zeros) rather than get an untrained row."""
        found = {key: set() for key in ENTITY_LABELS}
        for observation in observations:
            for entity in observation.get("entities", []):
                for key, labels in found.items():
                    if isinstance(entity.get(key), str):
                        labels.add(entity[key])
        return cls({key: sorted(labels) for key, labels in found.items()})

    def encode(self, observation: dict[str, Any]) -> dict[str, np.ndarray]:
        """One observation -> the arrays described in the class docstring."""
        terrain = observation.get("terrain_33x33", "")
        if len(terrain) != TERRAIN_SIZE * TERRAIN_SIZE or set(terrain) - set("123456"):
            raise ValueError("observation has invalid terrain_33x33")
        entities = [with_angle_parts(entity) for entity in observation.get("entities", []) if within_reach(entity)]
        rows = [read_numbers(entity, ENTITY_NUMBERS) for entity in entities]
        return {
            "player": np.array(read_numbers(observation.get("player", {}), PLAYER_NUMBERS), dtype=np.float32),
            "entities": np.array(rows, dtype=np.float32).reshape(len(rows), len(ENTITY_NUMBERS)),  # 2D even without entities
            **{key: np.array([ids.get(entity.get(key), 0) for entity in entities], dtype=np.int16)
               for key, ids in self.label_ids.items()},
            "terrain": np.frombuffer(terrain.encode("ascii"), dtype=np.uint8) - ord("1"),  # '1'..'6' -> 0..5
        }

    def flip(self, encoded: dict[str, np.ndarray]) -> dict[str, np.ndarray]:
        """The same moment flipped left to right, about the player's tile. Terraria plays the same both ways, so a
        flipped fight is a valid fight, and training on them doubles the data and cancels any left/right habit."""
        return {**encoded, "player": flip_numbers(encoded["player"], PLAYER_NUMBERS),
                "entities": flip_numbers(encoded["entities"], ENTITY_NUMBERS),
                "terrain": encoded["terrain"].reshape(TERRAIN_SIZE, TERRAIN_SIZE)[:, ::-1].ravel()}


# ---- Its parts -------------------------------------------------------------

def within_reach(entity: dict[str, Any]) -> bool:
    return entity.get("entity_category") != "projectile" or math.hypot(*read_numbers(entity, ("rel_x", "rel_y"))) <= PROJECTILE_REACH


def read_numbers(source: dict[str, Any], names: Iterable[str]) -> list[float]:
    """The named numbers in order. One that is missing, or that the game broke (the text "NaN"), is 0."""
    return [float(source[name]) if is_number(source.get(name)) else 0.0 for name in names]


def flip_numbers(values: np.ndarray, names: Iterable[str]) -> np.ndarray:
    values = values.copy()
    for column, name in enumerate(names):
        if name in FLIPS_AROUND:
            values[..., column] = 2 * FLIPS_AROUND[name] - values[..., column]
    return values


def with_angle_parts(entity: dict[str, Any]) -> dict[str, Any]:
    """Adds rotation_sin and rotation_cos (notes/OBSERVATION_SPACE.md). A raw angle wraps: 3.1 and -3.1 rad face
    almost the same way, and a spinning entity's angle grows without bound, so the network reads sine and cosine
    instead."""
    angle = entity.get("rotation")
    if type(angle) not in (int, float) or not math.isfinite(angle):
        return entity
    return {**entity, "rotation_sin": math.sin(angle), "rotation_cos": math.cos(angle)}
